using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.Core.services;
using Snet.Iot.Daq.Web.Services;

namespace Snet.Iot.Daq.Web.Components.Shared;

/// <summary>
/// 控制台的内置服务入口。每个浏览器只保存自己的导航、编辑和焦点，服务状态由宿主统一发布。
/// </summary>
public partial class ConsoleServices
{
    /// <summary>由控制台决定管理入口的可见性。执行前另行校验当前登录会话。</summary>
    [Parameter] public bool IsAdmin { get; set; }

    /// <summary>跟随当前电路重新验证的登录信息。</summary>
    [CascadingParameter] private Task<AuthenticationState> AuthState { get; set; } = null!;

    // 列表与抽屉共用宿主对象。最近事件只在展开详情时读取，不订阅设备的高频日志。
    private BuiltInServiceState[] _servers = [];
    private BuiltInServiceState? _selected;
    private TrayLogEntry[] _events = [];
    private long _version = -1;
    private bool _open;
    private ElementReference _panel;
    private string? _focusId;
    private bool _focusPanel;
    private bool _disposed;

    // 仅在确认窗口打开期间保留编辑副本及读取时的版本，防止多个浏览器互相覆盖。
    private BuiltInServiceState? _target;
    private object? _settings;
    private string? _original;
    // 停止确认只对用户看到的这一次启动有效，防止其他浏览器重启后旧弹窗误停新服务。
    private DateTime? _startedAt;
    private bool _start;
    private bool _showLogs;
    private bool _working;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>订阅进程内服务变更，状态变化只更新本组件。</summary>
    protected override void OnInitialized()
    {
        base.OnInitialized();
        _servers = [Host.MqttServer, Host.UaServer];
        AppState.ServerStateChanged += OnChanged;
        Menus.Register(CloseFromMenu);
    }

    /// <summary>监听端口仅表示运行实例，停止或失败时展示配置文件中的端口。</summary>
    private static string PortLabel(BuiltInServiceState state) => state.Running == true ? "监听端口" : "配置端口";

    /// <summary>状态色和操作色使用不同的样式规则，避免将停止动作误标成安全色。</summary>
    private static string Tone(BuiltInServiceState state) => state.Running switch { true => "online", false => "failed", _ => "idle" };

    /// <summary>其他会话与后台任务也能操作服务，统一调度回当前电路重新读取。</summary>
    private void OnChanged() => _ = InvokeAsync(() =>
    {
        if (_disposed) return;
        ReadEvents();
        StateHasChanged();
    });

    /// <summary>打开入口前先收起设备菜单。确认期间由弹窗独占操作。</summary>
    private void Toggle()
    {
        if (_open) { Close(); return; }
        Menus.CloseAllOthers(CloseFromMenu);
        _focusPanel = false;
        _open = true;
    }

    /// <summary>切换协议时丢弃旧来源的事件版本；仅第一次进入抽屉时订阅已有监控节拍。</summary>
    private void Select(BuiltInServiceState state)
    {
        if (_selected == null)
        {
            _focusPanel = true;
            Sampler.Sample += OnSample;
        }
        _selected = state;
        _version = -1;
        ReadEvents();
    }

    /// <summary>服务状态即时推送，频繁的驱动消息按监控节拍合并。</summary>
    private void OnSample(MonitorSampler.MonitorSample sample) => _ = InvokeAsync(() =>
    {
        if (!_disposed && ReadEvents()) StateHasChanged();
    });

    /// <summary>没有新记录时不创建新快照，不重绘抽屉。</summary>
    private bool ReadEvents()
    {
        if (_selected == null || !Host.ServiceNotices.Logs.TryReadRecentService(_selected.Id, ref _version, out var entries)) return false;
        _events = entries;
        return true;
    }

    /// <summary>离开详情后立即停止读取事件。</summary>
    private void Back()
    {
        Sampler.Sample -= OnSample;
        _selected = null;
        _events = [];
        _focusPanel = true;
    }

    /// <summary>其他菜单发起的关闭不经过本组件的事件回调，需要显式刷新。</summary>
    private void CloseFromMenu()
    {
        if (!_open) return;
        Close();
        StateHasChanged();
    }

    /// <summary>关闭列表或抽屉，保留导航外的服务运行状态。</summary>
    private void Close()
    {
        if (!_open || _target != null) return;
        Back();
        _open = false;
    }

    /// <summary>Esc 从详情退回列表，再次按下退出。弹窗有各自独立的按键范围。</summary>
    private void OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key != "Escape" || _target != null) return;
        if (_selected != null) Back();
        else Close();
    }

    /// <summary>复用弹窗键盘循环和焦点归还逻辑，列表与详情共用同一容器。</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (_open && _focusId == null)
            {
                _focusId = Guid.NewGuid().ToString("N");
                await JS.InvokeVoidAsync("snet.modalFocus.open", _panel, _focusId);
            }
            else if (!_open) await ReleaseFocusAsync();
            else if (_focusPanel)
            {
                _focusPanel = false;
                await _panel.FocusAsync(preventScroll: true);
            }
        }
        catch (JSDisconnectedException) { }
    }

    /// <summary>打开新会话前清空旧标识，避免延迟注销影响重新打开的列表。</summary>
    private async ValueTask ReleaseFocusAsync()
    {
        if (_focusId is not { } id) return;
        _focusId = null;
        try { await JS.InvokeVoidAsync("snet.modalFocus.close", id); }
        catch (JSDisconnectedException) { }
    }

    /// <summary>读取参数、查看原始日志和确认写入时都检查会话，拒绝已停用或角色变化的账号。</summary>
    private async Task<bool> CanManageAsync()
    {
        var user = (await AuthState).User;
        if (IsAdmin && user.IsInRole(AuthService.RoleAdmin) && await Auth.IsSessionValidAsync(user)) return !_disposed;
        if (!_disposed) Toast.Error(T("当前登录已失效，请重新登录。"));
        return false;
    }

    /// <summary>启动和重试都先编辑参数，只有显式确认才能停止正在运行的服务。</summary>
    private Task RequestCommand(BuiltInServiceState state) => state.Running == true
        ? OpenAsync(state, start: false, stop: true) : OpenAsync(state, start: true);

    /// <summary>打开配置、启动、停止或日志窗口。加载期间不能叠加第二个请求。</summary>
    private async Task OpenAsync(BuiltInServiceState state, bool start, bool stop = false, bool logs = false)
    {
        if (_working || _target != null || !_open) return;
        // 加载编辑器时仅阻止重入，保持触发按钮可聚焦，关闭弹窗时可准确恢复焦点。
        _working = true;
        _startedAt = state.ChangedAt;
        try
        {
            if (!await CanManageAsync()) return;
            if (!stop && !logs)
            {
                var result = await Host.ReadServerSettingsAsync(state == Host.MqttServer, _lifetime.Token, start);
                if (_disposed || !_open) return;
                if (result.Settings == null)
                {
                    Toast.Error(T(result.Error ?? "服务配置读取失败"));
                    if (start && state.Running == false) Select(state);
                    return;
                }
                _settings = result.Settings;
                _original = result.Original;
            }
            if (!_open) return;
            _target = state;
            _start = start;
            _showLogs = logs;
        }
        catch (OperationCanceledException) when (_disposed) { }
        finally { _working = false; }
    }

    /// <summary>操作目标来自打开窗口时的实例，不按新状态反转用户已确认的操作。</summary>
    private async Task SubmitAsync()
    {
        if (_working || _showLogs || _target is not { } state) return;
        _working = true;
        try
        {
            if (!await CanManageAsync()) { ResetDialog(); return; }
            bool mqtt = state == Host.MqttServer;
            string action = _settings == null ? "停止服务" : _start ? "启动服务" : "修改服务配置";
            await OperateInfoAsync($"{state.Name} {action}");
            if (_disposed) return;
            var result = _settings == null
                ? await Host.StopServerAsync(mqtt ? "mqtt" : "ua", _lifetime.Token, _startedAt)
                : await Host.SaveServerSettingsAsync(mqtt, _settings, _original, _start, _lifetime.Token);
            if (_disposed) return;

            Toast.Show(T(result.Message), result.Ok ? "success" : "error");
            if (!result.Ok && result.Message is "参数校验失败" or "服务配置保存失败") return;
            ResetDialog();
            if (!result.Ok && state.Running == false) Select(state);
        }
        catch (OperationCanceledException) when (_disposed) { }
        finally { _working = false; }
    }

    /// <summary>用户取消只写服务事件，不写入编辑过的参数。</summary>
    private void Cancel()
    {
        if (_working || _target == null) return;
        Host.ServiceNotices.RecordService(_target.Id, _target.Name, "已取消操作");
        ResetDialog();
    }

    /// <summary>释放当前确认窗口的编辑副本，刷新详情中的最近事件。</summary>
    private void ResetDialog()
    {
        _target = null;
        _settings = null;
        _original = null;
        _showLogs = false;
        ReadEvents();
    }

    /// <summary>页面导航时解除所有宿主订阅，取消尚未提交的请求。</summary>
    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppState.ServerStateChanged -= OnChanged;
        Sampler.Sample -= OnSample;
        Menus.Unregister(CloseFromMenu);
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.Dispose();
    }

    /// <summary>实现异步释放时 Blazor 仅调用此入口，需同时释放基类的语言订阅。</summary>
    public async ValueTask DisposeAsync()
    {
        Dispose();
        await ReleaseFocusAsync();
    }
}
