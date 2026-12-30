using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.tray;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace Snet.Iot.Daq.viewModel;

/// <summary>
/// 控制台和托盘共享的单个内置服务状态。由控制台在界面线程更新，生命周期内复用同一对象。
/// 只保存界面需要的端口、时间和错误词条，不持有服务实例、用户凭据或编辑器中的未提交配置。
/// </summary>
public sealed class ConsoleServiceState : BindNotify
{
    /// <summary>最后一次成功读取或保存的端口。运行期间允许它与实际监听端口不同。</summary>
    private int? _configuredPort;

    /// <summary>仅保留已识别的本地化资源键，切换语言后可直接重新读取错误说明。</summary>
    private string? _errorKey;

    /// <summary>创建尚未加载配置的服务状态，日志标识与托盘筛选条件保持一致。</summary>
    /// <param name="mqtt">为真表示 MQTT，否则表示 OPC UA。</param>
    internal ConsoleServiceState(bool mqtt)
    {
        Name = mqtt ? "MQTT" : "OPC UA";
        Id = mqtt ? "service:mqtt" : "service:ua";
    }

    /// <summary>协议名称，与界面语言无关。</summary>
    public string Name { get; }

    /// <summary>日志来源标识，区分两个端口相同或同时发生错误的服务。</summary>
    public string Id { get; }

    /// <summary>启动成功为 true，生命周期操作失败为 false，未启动或主动停止为 null。</summary>
    public bool? Running { get; private set; }

    /// <summary>正在加载、编辑、启动或停止。忙碌期间拒绝再次操作同一个服务。</summary>
    public bool IsBusy { get; private set; }

    /// <summary>运行时显示本次启动使用的端口，其他状态显示已保存端口，配置不可读时为空。</summary>
    public int? Port { get; private set; }

    /// <summary>运行中保存了不同端口时提示下次启动生效，改回当前端口或停止后自动清除。</summary>
    public int? PendingPort => Running == true && _configuredPort != Port ? _configuredPort : null;

    /// <summary>运行状态最近一次实际改变的本地时间。编辑、取消和重复失败均不重置该时间。</summary>
    public DateTime? ChangedAt { get; private set; }

    /// <summary>上次生命周期操作失败的简短说明。客户端认证和设备转发异常仅进入服务日志。</summary>
    public string? Error => _errorKey == null ? null : App.Translate(_errorKey);

    /// <summary>托盘、快捷面板和详情使用同一个操作判定，忙碌时仅展示进度。</summary>
    internal TrayAction ToggleAction => Running == true ? TrayAction.StopService : TrayAction.StartService;

    /// <summary>当前操作的图标。失败重试与常规启动使用不同符号。</summary>
    public Symbol ActionIcon => IsBusy ? Symbol.Clock20 : Running switch
    {
        true => Symbol.Stop20,
        false => Symbol.ArrowClockwise20,
        null => Symbol.Play20
    };

    /// <summary>紧凑按钮和托盘菜单使用的短文案。</summary>
    public string ActionText => App.Translate(IsBusy ? "正在处理" : Running switch
    {
        true => "停止", false => "重试", null => "启动"
    });

    /// <summary>详情区使用完整动作名称。</summary>
    public string DetailActionText => App.Translate(IsBusy ? "正在处理" : Running switch
    {
        true => "停止服务", false => "重试启动", null => "启动服务"
    });

    /// <summary>保留主动停止和操作失败的区别，避免将关闭失败错误显示为启动失败。</summary>
    public string StatusText => App.Translate(Running switch
    {
        true => "已启动",
        false => _errorKey == "服务端停止失败" ? "停止失败" : "启动失败",
        null => "已停止"
    });

    /// <summary>端口冲突只引用实际失败时的端口，编辑下一次配置不会改写历史原因。</summary>
    private int? _failedPort;

    /// <summary>详情中的故障描述。只在驱动明确返回端口冲突时展示该端口。</summary>
    public string? FailureText => _errorKey == "监听端口已被占用" && _failedPort is int port
        ? string.Format(App.Translate("端口 {0} 已被占用"), port) : Error;

    /// <summary>根据最近一次失败和保存的配置给出下一步提示。</summary>
    public string FailureHint => _errorKey == "监听端口已被占用"
        ? Port != _failedPort && Port.HasValue ? string.Format(App.Translate("端口 {0} 将在下次启动时生效。"), Port)
            : App.Translate("请更换端口，或释放该端口后重试。")
        : App.Translate("请检查服务配置和运行日志后重试。");

    /// <summary>已启动时始终展示真实监听端口，未配置时不虚构默认值。</summary>
    public string PortText => Port?.ToString() ?? (HasConfiguration ? "—" : App.Translate("未配置"));

    /// <summary>显示已保存但尚未用于运行实例的端口。</summary>
    public string? PendingHint => PendingPort.HasValue
        ? string.Format(App.Translate("端口 {0} 将在下次启动时生效。"), PendingPort) : null;

    /// <summary>更新操作文案及图标，与正在执行的命令同步。</summary>
    private void NotifyAction()
    {
        OnPropertyChanged(nameof(ActionIcon));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(DetailActionText));
    }

    /// <summary>切换语言或启停操作结束时重读派生的显示值，不重新加载配置文件。</summary>
    internal void RefreshLabels()
    {
        NotifyAction();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FailureText));
        OnPropertyChanged(nameof(FailureHint));
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(PendingHint));
    }

    /// <summary>是否已有配置文件。文件损坏时仍为真，避免误以为可以直接覆盖原件。</summary>
    public bool HasConfiguration { get; private set; }

    /// <summary>
    /// 将驱动返回的明确故障映射为可展示的资源键。未知错误使用对应协议的通用提示，
    /// 不回显可能包含路径、证书、连接串或用户凭据的异常消息。
    /// </summary>
    /// <param name="message">内部驱动返回的启动错误，仅用于识别已知原因。</param>
    internal string StartError(string? message)
    {
        bool Contains(string text) => message?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        if (Contains("AddressAlreadyInUse") || Contains("address already in use") ||
            Contains("only one usage of each socket address") || Contains("通常每个套接字地址") || Contains("端口已被占用"))
            return "监听端口已被占用";
        if (Contains("AddressNotAvailable") || Contains("cannot assign requested address") ||
            Contains("在其上下文中，该请求的地址无效") || Contains("以一种访问权限不允许的方式访问套接字"))
            return "无法绑定监听地址或端口";
        if (Contains("服务端应用证书") || Contains("BadCertificate") || Contains("certificate is invalid"))
            return "服务证书异常";
        if (Contains("端口必须在") || Contains("用户名认证模式必须显式配置"))
            return Name == "MQTT" ? "MQTT 配置无效" : "OPC UA 配置无效";
        return Name == "MQTT" ? "MQTT 服务启动失败" : "OPC UA 服务启动失败";
    }

    /// <summary>在进入异步操作前占用本服务；对话框挂起时，重复点击不会触发第二次操作。</summary>
    internal bool TryBegin()
    {
        if (IsBusy) return false;
        IsBusy = true;
        OnPropertyChanged(nameof(IsBusy));
        NotifyAction();
        return true;
    }

    /// <summary>由操作的 finally 调用，取消和异常返回也必须恢复交互。</summary>
    internal void End()
    {
        IsBusy = false;
        OnPropertyChanged(nameof(IsBusy));
        NotifyAction();
    }

    /// <summary>同步持久化结果。先完成所有字段更新再发出通知，保证订阅者读取到一致的端口信息。</summary>
    /// <param name="exists">配置文件是否存在。</param>
    /// <param name="port">已解析的服务端口，配置不存在或解析失败时为空。</param>
    internal void SetConfiguration(bool exists, int? port)
    {
        var previous = (HasConfiguration, Port, PendingPort);
        HasConfiguration = exists;
        _configuredPort = exists ? port : null;
        if (Running != true) Port = _configuredPort;
        if (previous == (HasConfiguration, Port, PendingPort)) return;
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(PendingHint));
        OnPropertyChanged(nameof(FailureHint));
        if (previous.HasConfiguration != HasConfiguration) OnPropertyChanged(nameof(HasConfiguration));
        if (previous.Port != Port) OnPropertyChanged(nameof(Port));
        if (previous.PendingPort != PendingPort) OnPropertyChanged(nameof(PendingPort));
    }

    /// <summary>发布启停结果。只在更换状态时记录时间，失败重试可单独更新原因。</summary>
    /// <param name="running">启动成功、失败或已停止。</param>
    /// <param name="errorKey">失败时使用的安全资源键，不接受原始驱动消息或配置文本。</param>
    internal void SetRunning(bool? running, string? errorKey = null)
    {
        var previous = (Running, Port, PendingPort, _errorKey, _failedPort);
        _failedPort = running == false ? _configuredPort : null;
        Running = running;
        _errorKey = running == false ? errorKey : null;
        if (previous.Running != Running)
        {
            ChangedAt = DateTime.Now;
            Port = _configuredPort;
            OnPropertyChanged(nameof(Running));
            OnPropertyChanged(nameof(ChangedAt));
        }
        if (previous.Port != Port) OnPropertyChanged(nameof(Port));
        if (previous.PendingPort != PendingPort) OnPropertyChanged(nameof(PendingPort));
        if (previous._errorKey != _errorKey) OnPropertyChanged(nameof(Error));
        if (previous != (Running, Port, PendingPort, _errorKey, _failedPort)) RefreshLabels();
    }
}
