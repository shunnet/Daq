using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.data;
using Snet.Opc.ua.service;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 采集运行时（薄移植 WPF ConsoleDeviceModel 的编排胶水）：
/// 只做「Channel + 调 Core API」，协议/设备操作/转发全部调用 DqaHandler/MqHandler/PluginHandlerCore。
/// </summary>
public class DeviceRuntime : IAsyncDisposable
{
    #region 常量与类型映射
    private const int ChannelCapacity = 1024;
    private static readonly TimeSpan FailLogThrottleWindow = TimeSpan.FromSeconds(5);
    /// <summary>状态推送节流窗口：数据事件高频时避免每条样本都触发整页重渲染（对齐 WPF 状态翻转才通知 + 1s 轮询运行时间）</summary>
    private static readonly TimeSpan StatePushThrottle = TimeSpan.FromMilliseconds(500);
    /// <summary>停止设备时等待 OPC UA 注册/取消注册完成的上限；服务端正在启动或停止时这些操作要排队等生命周期门。</summary>
    private static readonly TimeSpan UaStopTimeout = TimeSpan.FromSeconds(15);



    #endregion

    #region 字段
    private readonly ConcurrentDictionary<string, DateTime> _lastFailLog = new();
    private DateTime _lastStatePush = DateTime.MinValue;
    private PluginConfigModel _daqConfig;
    private IProjectTreeViewModel _deviceNode;
    private ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> _addressDatas;
    private string _hierarchyPath;
    /// <summary>当前配置中的项目和设备名称快照，由 UA 注册任务复用。</summary>
    private string[] _forwardingPath;
    /// <summary>当前设备的 MQ 消息 SN 前缀，配置更新时重新计算。</summary>
    private string _mqSnPrefix;
    /// <summary>路径与其他设备重合时停止转发，采集和 WebApi 仍由原逻辑管理。</summary>
    private bool _forwardingBlocked;
    /// <summary>仅在配置切换时替换整张图，保证打开的弹窗始终读取当前设备。</summary>
    private volatile CommunicationGraph _graph;

    /// <summary>按需取得当前设备的图谱快照，避免将驱动配置和采集值发送到界面。</summary>
    internal object GraphSnapshot() => _graph.Snapshot(IsRun, _mqHandlers, CollectTimeSeconds);

    private string _settingsSignature = "";
    private readonly Action<string> _pushLog;
    private readonly Action<DeviceRuntime> _pushState;
    private readonly Func<OpcUaServiceOperate?> _uaService;
    private readonly LocalizationService _localization;
    private readonly object _projectTreeLock;

    private DqaHandler? _daqHandler;
    private Channel<EventDataResult>? _dataChannel;
    private readonly ConcurrentDictionary<string, MqHandler> _mqHandlers = new();
    private readonly RuntimeSecondsRecorderHandler _runtime = new();
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private readonly object _disposalLock = new();
    private Task? _disposalTask;
    private Task? _consumeTask;
    private readonly SemaphoreSlim _collectGate = new(1, 1);
    /// <summary>OPC UA 后台注册任务的占位标志（0 空闲 / 1 进行中），保证同一设备同一时刻只有一个注册流程。</summary>
    private int _uaBusy;
    /// <summary>最近一次后台注册任务；停止设备时要等它结束，才能确定该对象是否已注册、需要取消注册。</summary>
    private Task _uaTask = Task.CompletedTask;
    /// <summary>运行时生命周期内的取消源，释放时取消尚未完成的后台注册（不持有计时器，无需额外释放）。</summary>
    private readonly CancellationTokenSource _uaLifetime = new();
    private ConcurrentDictionary<string, IAddressModel> _addressIndex = new();

    // 字节解包链（对齐 WPF ConsoleDeviceModel：GetBytesModels 缓存 + TransformAndForwardAsync）
    private readonly ConcurrentDictionary<string, (object Source, List<BytesModel> Models)> _bytesModels = new();
    private readonly ConcurrentDictionary<string, int> _failedBytesModels = new();
    private BytesHandler? _bytesHandler;

    #endregion

    #region 属性
    /// <summary>获取设备采集插件配置的唯一标识。</summary>
    public string Guid => _daqConfig.Guid;
    /// <summary>获取设备当前是否处于采集状态。</summary>
    public bool IsRun { get; private set; }
    /// <summary>获取项目树中显示的设备名称。</summary>
    public string DeviceName { get; private set; }
    /// <summary>获取设备采集插件的类型名称。</summary>
    public string DeviceType => _daqConfig.Name;
    /// <summary>底层插件包版本（热更新后由配置同步刷新，控制台设备卡展示）</summary>
    public string DeviceVersion { get; private set; } = "-";
    /// <summary>获取设备在项目树中的完整层级路径。</summary>
    public string DeviceHierarchy => _hierarchyPath;
    /// <summary>设备下全部点位（Address 节点）数量：添加/删除点位经 SyncFromProjects → RefreshSettings 感知更新。
    /// 采集订阅集包含全部地址；未绑定 MQ 的点位仍可采集并转发至 UA。</summary>
    public int AddressCount { get; private set; }
    /// <summary>获取面向界面显示的采集状态文本。</summary>
    public string CollectStatus { get; private set; } = "未采集";
    /// <summary>获取采集成功指示灯状态。</summary>
    public bool LedGreen { get; private set; }
    /// <summary>获取采集失败指示灯状态。</summary>
    public bool LedRed { get; private set; }
    /// <summary>获取最近一次接收数据的本地时间文本。</summary>
    public string UpdateTime { get; private set; } = "-";
    /// <summary>获取本次运行累计的采集秒数。</summary>
    public int CollectTimeSeconds => (int)_runtime.TotalSeconds;

    #endregion

    #region 构造与配置快照
    /// <summary>创建与一个项目设备节点对应的采集运行时。</summary>
    /// <param name="deviceNode">包含采集与转发配置的设备节点。</param>
    /// <param name="uaService">获取当前 OPC UA 服务实例的函数。</param>
    /// <param name="pushLog">向应用控制台推送日志的回调。</param>
    /// <param name="pushState">运行状态变化回调。</param>
    /// <param name="localization">状态文本本地化服务。</param>
    /// <param name="projectTreeLock">与项目树结构修改共用的同步对象。</param>
    public DeviceRuntime(IProjectTreeViewModel deviceNode, Func<OpcUaServiceOperate?> uaService, Action<string> pushLog, Action<DeviceRuntime> pushState, LocalizationService localization, object projectTreeLock)
    {
        _projectTreeLock = projectTreeLock;
        lock (_projectTreeLock)
        {
            _daqConfig = deviceNode.DaqDetails!;
            _deviceNode = deviceNode;
            _addressDatas = ProjectHandlerCore.ToAddressMqDictionary(deviceNode.Details ?? new());
            _graph = new CommunicationGraph(deviceNode.Name, _daqConfig, _addressDatas, false);
            foreach (var address in _addressDatas.Keys)
                _addressIndex[address.Address] = address;
            _forwardingPath = deviceNode.GetHierarchyNames();
            _hierarchyPath = string.Join(" > ", _forwardingPath);
            _mqSnPrefix = MqHandler.CreateDeviceSnPrefix(_forwardingPath);
            DeviceName = deviceNode.Name;
            AddressCount = ProjectHandlerCore.CountAddressNodes(deviceNode.Details);
        }
        _uaService = uaService;
        _pushLog = pushLog;
        _pushState = pushState;
        _localization = localization;
    }

    private string T(string key) => _localization.T(key);

    /// <summary>按插件类名快照判断设备关联，用于精确停止受热更新影响的采集或 MQ 转发设备。</summary>
    /// <param name="type">待变更的插件类型。</param>
    /// <param name="names">调用方拥有的只读类名集合，包含包内全部插件名。</param>
    /// <returns>本设备使用其中任一插件时返回 true。</returns>
    internal bool UsesPlugin(Snet.Model.@enum.PluginType type, IReadOnlySet<string> names)
    {
        if (type == Snet.Model.@enum.PluginType.Daq) return names.Contains(DeviceType);
        var addresses = Volatile.Read(ref _addressDatas);
        return addresses.Values.Any(plugins => plugins.Any(plugin => names.Contains(plugin.Name)));
    }

    /// <summary>
    /// 刷新配置快照（对齐 WPF 每次刷新重读设备配置）：参数/地址集/层级/名称同步到最新项目树。
    /// 返回是否发生实质变更（参数 JSON 或地址集变化），供调用方决定是否重订阅。
    /// </summary>
    /// <param name="deviceNode">已保存的项目设备节点。</param>
    /// <param name="forwardingBlocked">该路径是否由多台设备共用。</param>
    /// <returns>配置或转发冲突状态是否变更。</returns>
    private bool RefreshSettings(IProjectTreeViewModel deviceNode, bool forwardingBlocked)
    {
        lock (_projectTreeLock)
        {
            _daqConfig = deviceNode.DaqDetails!;
            _deviceNode = deviceNode;
            var newDict = ProjectHandlerCore.ToAddressMqDictionary(deviceNode.Details ?? new());
            var signature = DeviceSettings.CreateSignature(deviceNode, newDict);
            var changed = signature != _settingsSignature || forwardingBlocked != _forwardingBlocked;
            _settingsSignature = signature;
            if (changed)
            {
                _graph = new CommunicationGraph(deviceNode.Name, _daqConfig, newDict, forwardingBlocked);
                _addressDatas = newDict;
                var newIndex = new ConcurrentDictionary<string, IAddressModel>(StringComparer.Ordinal);
                foreach (var address in newDict.Keys)
                    newIndex[address.Address] = address;
                // 旧消费者已退出；无关刷新不替换运行中的映射与索引。
                Volatile.Write(ref _addressIndex, newIndex);
                _forwardingPath = deviceNode.GetHierarchyNames();
                _hierarchyPath = string.Join(" > ", _forwardingPath);
                _mqSnPrefix = MqHandler.CreateDeviceSnPrefix(_forwardingPath);
                _forwardingBlocked = forwardingBlocked;
            }
            DeviceName = deviceNode.Name;
            DeviceVersion = ResolvePluginVersion(DeviceType);
            AddressCount = ProjectHandlerCore.CountAddressNodes(deviceNode.Details);
            return changed;
        }
    }

    /// <summary>配置变更与启停共用同一把门，旧任务退出后才替换索引和配置。</summary>
    /// <param name="deviceNode">已保存的项目设备节点。</param>
    /// <param name="duplicatePaths">项目树中无法唯一识别设备的 SN 前缀集合。</param>
    public async Task ApplySettingsAsync(IProjectTreeViewModel deviceNode, IReadOnlySet<string> duplicatePaths)
    {
        await _collectGate.WaitAsync();
        try
        {
            if (_disposed) return;
            var first = string.IsNullOrEmpty(_settingsSignature);
            var restart = false;
            bool reportConflict = false;
            bool softStart;
            while (true)
            {
                bool stopBeforeRefresh;
                lock (_projectTreeLock)
                {
                    bool blocked = duplicatePaths.Contains(MqHandler.CreateDeviceSnPrefix(deviceNode.GetHierarchyNames()));
                    stopBeforeRefresh = IsRun && (blocked != _forwardingBlocked || DeviceSettings.CreateSignature(deviceNode,
                        ProjectHandlerCore.ToAddressMqDictionary(deviceNode.Details ?? new())) != _settingsSignature);
                    if (!stopBeforeRefresh)
                    {
                        reportConflict = RefreshSettings(deviceNode, blocked) && blocked;
                        softStart = deviceNode.IsSoftStart;
                        break;
                    }
                }
                await StopInternalAsync();
                restart = true;
            }
            if (reportConflict)
                _pushLog(string.Format(T("设备路径重复，已暂停此设备的 MQ 和 OPC UA 转发：{0}"), DeviceHierarchy));
            if (restart || (first && softStart)) await CollectInternalAsync();
            _pushState(this);
        }
        finally { _collectGate.Release(); }
    }

    /// <summary>按插件类名查 PluginList.json 的包版本（热更新后版本号变化，控制台一目了然）</summary>
    private static string ResolvePluginVersion(string pluginName)
    {
        try
        {
            if (!File.Exists(WebPaths.PluginListConfigPath)) return "-";
            var list = PluginHandlerCore.GetPluginUIConfig<System.Collections.ObjectModel.ObservableCollection<Snet.Iot.Daq.Core.data.PluginListModel>>(WebPaths.PluginListConfigPath);
            return list?.FirstOrDefault(p => p.Name == pluginName)?.Version ?? "-";
        }
        catch
        {
            return "-";
        }
    }

    #endregion

    #region 采集控制
    /// <summary>启动采集（对齐 WPF CollectAsync：订阅地址 → 起通道 → 计时）。
    /// 通道与事件订阅仅在首次启动时创建一次，避免重复订阅叠加；SemaphoreSlim 防双击并发重复订阅。</summary>
    public async Task CollectAsync()
    {
        if (IsRun) return;
        await _collectGate.WaitAsync();
        try { await CollectInternalAsync(); }
        finally { _collectGate.Release(); }
    }

    private async Task CollectInternalAsync()
    {
        if (_disposed) return;
        try
        {
            if (IsRun) return;
            // 所有地址均参与采集；只有真正没有地址时才拒绝启动。
            if (_addressDatas.IsEmpty)
            {
                CollectStatus = T("启动失败");
                LedGreen = false;
                LedRed = true;
                _pushState(this);
                _pushLog(string.Format(T("[{0}] 启动采集失败: {1}"), DeviceName, T("设备下没有可采集的地址")));
                return;
            }
            _failedBytesModels.Clear();

            if (_daqHandler is null)
            {
                // 对齐 WPF CollectAsync：InstanceAsync 单例（CoreUnify 静态容器，同配置复用）
                _daqHandler = await DqaHandler.InstanceAsync(_daqConfig);
                _dataChannel = Channel.CreateBounded<EventDataResult>(ChannelCapacity);
                _daqHandler.OnDataEventAsync += OnDataEvent;
                // 对齐 WPF CollectAsync：订阅信息事件（驱动错误/连接状态经此上报到信息栏，如 Socket 异常）
                _daqHandler.OnInfoEventAsync += OnInfoEvent;
                _cts = new CancellationTokenSource();
                // 消费循环整体脱离电路同步上下文（Task.Run 入口 + 内部 await 沿用线程池）：
                // 插件失败风暴/阻塞调用不会占住 Blazor 电路线程，停止按钮始终可响应
                var token = _cts.Token;
                _consumeTask = Task.Run(() => ConsumeAsync(token));
            }
            var result = await _daqHandler.SubscribeAsync(_daqConfig.Guid, _addressDatas.Keys.ToList(), _daqConfig.AutoPack);
            if (!result.Status)
            {
                // 异常详情只进日志（信息区），状态区保持通用文案
                CollectStatus = "启动失败";
                LedGreen = false;
                LedRed = true;
                _pushState(this);
                _pushLog(string.Format(T("[{0}] 启动采集失败: {1}"), DeviceName, result.Message));
                // 对齐 WPF CollectAsync：订阅集为空（地址未配置 MQ 传输设备）时追加友好提示，
                // 否则"组包结果为空"这类底层消息用户无法定位原因
                if (_addressDatas.Count == 0)
                    _pushLog(string.Format(T("[{0}] {1}"), DeviceName, T("请检查项目详情中传输设备是否正确设置给每个地址")));
                // 对齐 WPF 重采语义：失败即释放 handler（插件实例缓存创建时的参数快照），
                // 否则下次采集复用旧实例（如改端口后仍连旧端口）
                await ReleaseHandlerInternalAsync();
                return;
            }

            IsRun = true;
            _runtime.Start();
            RefreshCollectionStatus(force: true);
            // 日志显示实际订阅数（配了 MQ 的地址）；AddressCount 是全量点位，语义不同
            _pushLog(string.Format(T("[{0}] 启动采集成功，地址数 {1}"), DeviceName, _addressDatas.Count));

            // 采集启动后触发把本设备注入 OPC UA 服务端（不等待；服务端未运行时无操作，服务启动后由管理器再次触发）
            TriggerUaForwarding();

            if (_daqConfig.WebApi is not null)
            {
                try
                {
                    var waResult = await _daqHandler.WAOnAsync(_daqConfig.Guid, _daqConfig.WebApi);
                    // 对齐 WPF CollectAsync 的 WASatrtAsync 提示：无论成败都反馈
                    var tip = !waResult.Status && _daqConfig.WebApi.Port > 0 && _daqConfig.WebApi.Port < 1024
                        ? T("（端口小于 1024 需管理员权限运行或 netsh URLACL 授权）")
                        : "";
                    _pushLog(string.Format(T("[{0}] WebApi 启动{1}: {2}") + "{3}", DeviceName, waResult.Status ? T("成功") : T("失败"), waResult.Message, tip));
                }
                catch (Exception ex)
                {
                    _pushLog(string.Format(T("[{0}] WebApi 启动异常: {1}"), DeviceName, ex.Message));
                }
            }
        }
        catch (Exception ex)
        {
            await ReleaseHandlerInternalAsync();
            IsRun = false;
            _runtime.Stop();
            CollectStatus = "异常";
            LedGreen = false;
            LedRed = true;
            _pushState(this);
            _pushLog(string.Format(T("[{0}] 启动采集异常: {1}"), DeviceName, ex.Message));
        }

    }

    #endregion

    #region 停止与资源释放
    /// <summary>释放采集 handler 及相关资源（无锁版，须在 _collectGate 持有内调用）。
    /// 插件实例缓存创建时的参数快照（IP/端口等），配置变更或采集失败后必须置空，下次采集用最新配置重建</summary>
    private async Task ReleaseHandlerInternalAsync()
    {
        // 先取消 OPC UA 注册（服务端不会关闭设备），再取消订阅、释放设备
        await UnregisterUaAsync();
        await StopConsumersAsync();
        if (_daqHandler is not null)
        {
            _daqHandler.OnDataEventAsync -= OnDataEvent;
            _daqHandler.OnInfoEventAsync -= OnInfoEvent;
            try { await _daqHandler.DisposeAsync(); }
            catch (Exception ex)
            {
                _pushLog(string.Format(T("[{0}] 退订异常: {1}"), DeviceName, ex.Message));
            }
            _daqHandler = null;
        }
        if (_dataChannel is not null)
        {
            _dataChannel.Writer.TryComplete();
            // 对齐 WPF StopAsync：消费循环退出后清空队列滞留元素
            while (_dataChannel.Reader.TryRead(out _)) { }
        }
        _dataChannel = null;
        foreach (var mq in _mqHandlers.Values)
        {
            try { await mq.DisposeAsync(); }
            catch (Exception ex) { _pushLog($"[{DeviceName}] MQ 释放异常: {ex.Message}"); }
        }
        _mqHandlers.Clear();
        _graph.Reset();
        if (_bytesHandler is not null)
        {
            try { await _bytesHandler.DisposeAsync(); }
            catch (Exception ex) { _pushLog($"[{DeviceName}] 字节处理器释放异常: {ex.Message}"); }
            _bytesHandler = null;
        }
        _bytesModels.Clear();
        _failedBytesModels.Clear();
    }

    private async Task StopConsumersAsync()
    {
        _cts?.Cancel();
        _dataChannel?.Writer.TryComplete();
        if (_daqHandler is not null)
            _daqHandler.OnDataEventAsync -= OnDataEvent;
        // 旧消费任务完全退出后才允许释放 handler 或创建下一代通道。
        await (_consumeTask ?? Task.CompletedTask);
        _consumeTask = null;
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>带锁释放采集 handler（供配置变更时未运行设备清理旧实例，对齐 WPF 改配置后重新采集语义）</summary>
    public async Task ResetHandlerAsync()
    {
        await _collectGate.WaitAsync();
        try
        {
            await ReleaseHandlerInternalAsync();
        }
        finally
        {
            _collectGate.Release();
        }
    }

    /// <summary>停止采集（对齐 WPF StopAsync：取消 → 退订 → 释放）。与 CollectAsync 共用 _collectGate 串行，避免停止/启动交错产生僵尸运行态。
    /// 注意：只保留门内双检（门外早退会与启动流程竞态，可能漏停进行中的启动）</summary>
    public async Task StopAsync()
    {
        await _collectGate.WaitAsync();
        try { await StopInternalAsync(); }
        finally { _collectGate.Release(); }
    }

    private async Task StopInternalAsync()
    {
        try
        {
            // 先取消 OPC UA 注册（服务端不会关闭设备），再取消订阅、释放设备
            await UnregisterUaAsync();
            await StopConsumersAsync();
            _runtime.Stop();

            if (_daqHandler is not null)
            {
                try
                {
                    if (IsRun)
                        await _daqHandler.UnSubscribeAsync(_daqConfig.Guid, _addressDatas.Keys.ToList());
                }
                catch (Exception ex)
                {
                    _pushLog(string.Format(T("[{0}] 退订异常: {1}"), DeviceName, ex.Message));
                }
                // 对齐 WPF StopAsync：停止设备时同步关闭 WebApi
                if (_daqConfig.WebApi is not null)
                {
                    try
                    {
                        await _daqHandler.WAOffAsync(_daqConfig.Guid);
                    }
                    catch (Exception ex)
                    {
                        _pushLog(string.Format(T("[{0}] WebApi 关闭异常: {1}"), DeviceName, ex.Message));
                    }
                }
            }
            await ReleaseHandlerInternalAsync();

            IsRun = false;
            CollectStatus = "未采集";
            LedGreen = false;
            LedRed = false;
            _pushState(this);
            _pushLog(string.Format(T("[{0}] 停止采集"), DeviceName));
        }
        finally
        {
            IsRun = false;
            _runtime.Stop();
        }
    }

    /// <summary>重试：重置计时后停止并重新启动</summary>
    public async Task RetryAsync()
    {
        await _collectGate.WaitAsync();
        try
        {
            _runtime.Reset();
            await StopInternalAsync();
            await CollectInternalAsync();
        }
        finally { _collectGate.Release(); }
    }

    #endregion

    #region 软启采集
    /// <summary>随软启状态（对齐 WPF ConsoleDeviceModel.IsSoftStart：持久化于项目树，宿主启动/配置同步时自动恢复采集）</summary>
    public bool IsSoftStart
    {
        get { lock (_projectTreeLock) return _deviceNode.IsSoftStart; }
    }

    /// <summary>添加/取消软启采集（对齐 WPF OnSoftCollectAsync/OffSoftCollectAsync：改项目节点标志 + 成功提示，落盘由页面调 SaveProjectsAsync 等价 Project.SetAsync）</summary>
    public void SetSoftCollect(bool on)
    {
        lock (_projectTreeLock)
            _deviceNode.IsSoftStart = on;
        _pushLog(string.Format(T("[{0}] {1}"), DeviceName, on ? T("添加软启采集成功") : T("取消软启采集成功")));
    }

    #endregion

    #region WebApi 操作
    /// <summary>WebApi 启动（对齐 WPF WASatrtAsync：状态预检 → 未设置参数/未运行提示失败 → WAOnAsync）</summary>
    public Task<OperateResult> WebApiStartAsync() => RunWebApiOperationAsync(WebApiStartCoreAsync);

    /// <summary>操作门内执行 WebApi Start，禁止与采集启停、配置替换并发。</summary>
    private async Task<OperateResult> WebApiStartCoreAsync()
    {
        var handler = _daqHandler;
        if (handler is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 采集未启动，无法操作 WebApi"), DeviceName));
        if (_daqConfig.WebApi is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 未设置 WebApi 参数"), DeviceName));
        // 对齐 WPF WASatrtAsync：状态正常（WebApi 已在运行）→ 提示状态消息并返回，不重复启动；未运行才执行 WAOnAsync。
        // GetStatusAsync 在插件连接异常时可能直接抛异常，这里兜底转为失败消息（否则异常上抛到页面崩溃）
        OperateResult? status;
        try
        {
            status = await handler.WAStatusAsync(_daqConfig.Guid);
        }
        catch (Exception ex)
        {
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] WebApi 状态查询异常: {1}"), DeviceName, ex.Message));
        }
        if (status.Status)
        {
            _pushLog(string.Format(T("[{0}] {1}"), DeviceName, status.Message));
            return status;
        }
        var result = await handler.WAOnAsync(_daqConfig.Guid, _daqConfig.WebApi);
        var tip = !result.Status && _daqConfig.WebApi.Port > 0 && _daqConfig.WebApi.Port < 1024
            ? T("（端口小于 1024 需管理员权限运行或 netsh URLACL 授权）")
            : "";
        _pushLog(string.Format(T("[{0}] WebApi 启动{1}: {2}") + "{3}", DeviceName, result.Status ? T("成功") : T("失败"), result.Message, tip));
        return result;
    }

    /// <summary>WebApi 停止（对齐 WPF WAStopAsync：未设置参数/未运行提示返回，运行中才停止）</summary>
    public Task<OperateResult> WebApiStopAsync() => RunWebApiOperationAsync(WebApiStopCoreAsync);

    /// <summary>操作门内执行 WebApi Stop，禁止与采集启停、配置替换并发。</summary>
    private async Task<OperateResult> WebApiStopCoreAsync()
    {
        var handler = _daqHandler;
        if (handler is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 采集未启动，无法操作 WebApi"), DeviceName));
        if (_daqConfig.WebApi is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 未设置 WebApi 参数"), DeviceName));
        OperateResult? status;
        try
        {
            status = await handler.WAStatusAsync(_daqConfig.Guid);
        }
        catch (Exception ex)
        {
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] WebApi 状态查询异常: {1}"), DeviceName, ex.Message));
        }
        // 对齐 WPF WAStopAsync：WebApi 未运行 → 提示状态消息并返回，无需停止
        if (!status.Status)
        {
            _pushLog(string.Format(T("[{0}] {1}"), DeviceName, status.Message));
            return status;
        }
        var result = await handler.WAOffAsync(_daqConfig.Guid);
        _pushLog(string.Format(T("[{0}] WebApi 停止{1}: {2}"), DeviceName, result.Status ? T("成功") : T("失败"), result.Message));
        return result;
    }

    /// <summary>WebApi 请求示例（对齐 WPF WARequestExampleAsync：未设置参数提示返回，请求结果由页面展示）</summary>
    public Task<OperateResult> WebApiExampleAsync() => RunWebApiOperationAsync(WebApiExampleCoreAsync);

    /// <summary>操作门内执行 WebApi Example，禁止与采集启停、配置替换并发。</summary>
    private async Task<OperateResult> WebApiExampleCoreAsync()
    {
        var handler = _daqHandler;
        if (handler is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 采集未启动，无法操作 WebApi"), DeviceName));
        if (_daqConfig.WebApi is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 未设置 WebApi 参数"), DeviceName));
        return await handler.WARequestExampleAsync(_daqConfig.Guid);
    }

    /// <summary>串行化 WebApi 操作，等待后再次校验终态；停止和释放沿用相同设备操作门。</summary>
    /// <param name="operation">已取得操作门时执行的 WebApi 操作。</param>
    /// <returns>驱动操作结果；释放后的请求返回失败，不重建驱动。</returns>
    private async Task<OperateResult> RunWebApiOperationAsync(Func<Task<OperateResult>> operation)
    {
        await _collectGate.WaitAsync();
        try
        {
            if (_disposed) return OperateResult.CreateFailureResult(T("服务未启动"));
            return await operation();
        }
        finally { _collectGate.Release(); }
    }

    #endregion

    #region 数据事件与消费
    /// <summary>数据事件入队（一次订阅，避免重复叠加；带取消令牌防停止时挂起）</summary>
    private async Task OnDataEvent(object? sender, EventDataResult e)
    {
        var channel = _dataChannel;
        if (channel is null || sender is string id && id != _daqConfig.Guid) return;
        // BUG 修复：原用 _cts?.Token ?? default——StopAsync 先 Cancel/Dispose/_cts=null 再退订事件，
        // 窗口期回调拿到 default(不可取消) 令牌，通道已满且消费循环已退出时会永久阻塞事件回调。
        // 改为捕获本地令牌：已停止（null）直接丢弃事件，绝不阻塞。
        var cts = _cts;
        if (cts is null) return;
        try
        {
            if (e.Status) _graph.RecordBatch();
            await channel.Writer.WriteAsync(e, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 停止采集的正常路径
        }
        catch (Exception ex)
        {
            _pushLog(string.Format(T("[{0}] 数据入队异常: {1}"), DeviceName, ex.Message));
        }
    }

    /// <summary>信息事件（对齐 WPF DqaHandler_OnInfoEventAsync：驱动错误/连接状态经 ResultMsgAsync 显示到信息栏）</summary>
    private Task OnInfoEvent(object? sender, EventInfoResult e)
    {
        if (_disposed || sender is string id && id != _daqConfig.Guid) return Task.CompletedTask;
        _graph.RecordInfo(e);
        RefreshCollectionStatus();
        if (!string.IsNullOrWhiteSpace(e.Message))
            ThrottledLog(e.Message, "info:" + e.Message);
        return Task.CompletedTask;
    }

    private async Task ConsumeAsync(CancellationToken token)
    {
        // 局部捕获 handler 与 channel：重试（Stop→Collect）后旧循环退出时只退订自己代际的事件，
        // 不会误退订新 handler 的事件订阅
        var handler = _daqHandler!;
        var channel = _dataChannel!;
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(token))
            {
                // 失败数据事件上报信息栏（对齐 WPF DataSyncChannelDataEventAsync 的 ResultMsgAsync 分支）
                if (!e.Status)
                {
                    _graph.RecordFailure();
                    RefreshCollectionStatus();
                    if (!string.IsNullOrWhiteSpace(e.Message))
                        ThrottledLog(e.Message, "e:" + e.Message);
                    continue;
                }
                // 数据批次前做一次廉价检查：UA 服务换了新实例、或上次注册失败已过退避期时，在后台重新注入
                TriggerUaForwarding();

                // 支持字典与列表两种数据形态（列表为多批次解包结果），对齐 WPF DataSyncChannelDataEventAsync
                switch (e.ResultData)
                {
                    case ConcurrentDictionary<string, AddressValue> dict:
                        await ProcessKeysAsync(dict, token);
                        break;
                    case List<ConcurrentDictionary<string, AddressValue>> list:
                        foreach (var d in list)
                            await ProcessKeysAsync(d, token);
                        break;
                }
                RefreshCollectionStatus();
                // 对齐 WPF ContentStringFormat：yyyy-MM-dd HH:mm:ss
                UpdateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                // 状态推送节流：数据高频时 500ms 最多推一次（运行时间由控制台 1s 监控采样渲染兜底）
                var now = DateTime.UtcNow;
                if (now - _lastStatePush >= StatePushThrottle)
                {
                    _lastStatePush = now;
                    _pushState(this);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 停止采集的正常路径
        }
        catch (Exception ex)
        {
            _pushLog(string.Format(T("[{0}] 数据通道异常: {1}"), DeviceName, ex.Message));
        }
        finally
        {
            // H1 修复：消费循环退出（取消或异常）时自动退订事件，避免事件链永久挂起/泄漏
            handler.OnDataEventAsync -= OnDataEvent;
        }
    }

    #endregion

    #region 数据处理与转发
    /// <summary>处理一组地址值（原样移植 WPF ConsoleDeviceModel.ProcessKeysAsync）：
    /// 质量校验 → 字节解包（GetBytesModels）→ MQ 转发，单地址异常不影响整组消费。</summary>
    private async Task ProcessKeysAsync(ConcurrentDictionary<string, AddressValue> keys, CancellationToken token)
    {
        if (keys.Count == 0)
            return;

        foreach (var kv in keys)
        {
            try
            {
                //地址的值
                AddressValue addressValue = kv.Value;

                if (!_graph.RecordSample(kv.Key, addressValue))
                {
                    ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {kv.Value.Message}", "q:" + kv.Key);
                    continue;
                }

                if (!Volatile.Read(ref _addressIndex).TryGetValue(kv.Key, out var addressModel) ||
                    !_addressDatas.TryGetValue(addressModel, out var pluginConfigs))
                    continue;

                // 字节处理模型：缓存命中且参数来源未变才复用；组包移除(参数为空)时清除缓存
                List<BytesModel>? bm = GetBytesModels(addressValue);

                // 参数存在但解析失败：该地址配置了字节解析但无法获得模型，提示后丢弃，避免每周期刷屏
                if (bm == null && addressValue.AddressExtendParam != null)
                {
                    _graph.RecordPoint(kv.Key, false);
                    if (_failedBytesModels.TryAdd(addressValue.AddressName, 0))
                        ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {T("扩展参数不正确")}", "bm:" + addressValue.AddressName);
                    continue;
                }

                // 无字节模型，直接转发
                if (bm == null)
                {
                    if (_forwardingBlocked) continue;
                    if (_cts is null)
                        return;
                    foreach (var mqConfig in pluginConfigs)
                    {
                        // 由当前设备独占连接，并按配置 Guid 缓存；其他设备停止不影响本设备。
                        if (!_mqHandlers.TryGetValue(mqConfig.Guid, out var mq))
                        {
                            mq = MqHandler.CreateScoped(mqConfig);
                            _mqHandlers[mqConfig.Guid] = mq;
                        }
                        var result = await mq.ProduceAsync(mqConfig.Guid, addressModel, addressValue, _mqSnPrefix);
                        if (!result.Status)
                            ThrottledLog(string.Format(T("MQ 转发失败 {0}: {1}"), addressModel.Address, result.Message), addressModel.Address);
                    }
                    continue;
                }

                // 字节转换与转发（组包批次 / 手动设置扩展参数的地址均按模型解包，不区分值是否字节数组）
                await TransformAndForwardAsync(addressValue, bm, addressModel, pluginConfigs);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    break;
                ThrottledLog(string.Format(T("地址 {0} 处理异常: {1}"), kv.Key, ex.Message), kv.Key);
            }
        }
    }

    /// <summary>获取地址的字节处理模型（原样移植 WPF ConsoleDeviceModel.GetBytesModels）：
    /// 组包配置存在时：缓存命中且参数来源未变直接复用，来源变化(配置更新)时重新解析；
    /// 组包配置移除时：立即清除缓存（配置为权威信号）；数据不携带扩展参数直接直通。</summary>
    private List<BytesModel>? GetBytesModels(AddressValue addressValue)
    {
        object? param = addressValue.AddressExtendParam;

        // 组包配置已移除：清除缓存（配置为权威信号，不依赖数据是否仍携带参数）
        if (_daqConfig.AutoPack == null)
        {
            _bytesModels.TryRemove(addressValue.AddressName, out _);
            // 数据仍带参数：驱动尚未重新订阅，参数来自数据本身，照常解析过渡期数据（不再重建缓存）
            return param == null ? null : ParseBytesModels(param);
        }

        // 数据不携带扩展参数：这类地址本无缓存，或值非字节数组不会被解包使用，直接直通
        if (param == null)
            return null;

        // 缓存命中且参数来源未变，直接复用，避免每个采集周期重复反序列化与文件读取
        // BUG 修复：原用 cached.Source == param——Source 为 object 时装箱后是引用比较，
        // 插件每周期给新 string 实例会导致缓存永远失效（每周期重复解析）。改为值比较。
        if (_bytesModels.TryGetValue(addressValue.AddressName, out var cached) && Equals(cached.Source, param))
            return cached.Models;

        List<BytesModel>? models = ParseBytesModels(param);
        if (models != null)
            _bytesModels[addressValue.AddressName] = (param, models);
        return models;
    }

    /// <summary>解析扩展参数为字节处理模型（原样移植 WPF ConsoleDeviceModel.ParseBytesModels）：
    /// 支持组包模型集合、JSON 字符串、JSON 文件路径三种来源（手动设置与组包格式一致）</summary>
    private static List<BytesModel>? ParseBytesModels(object? param) => param switch
    {
        // 组包直接传入模型集合
        List<BytesModel> list => list,
        // 手动设置的扩展参数 json 字符串组包
        string str when str.IsJson() => str.ToJsonEntity<List<BytesModel>>(),
        // 扩展参数为 json 文件路径时读取解析
        string filePath when File.Exists(filePath) => FileHandler.FileToString(filePath).ToJsonEntity<List<BytesModel>>(),
        _ => null
    };

    /// <summary>字节转换并转发到 MQ（原样移植 WPF ConsoleDeviceModel.TransformAndForwardAsync）</summary>
    private async Task TransformAndForwardAsync(AddressValue addressValue, List<BytesModel> bm, IAddressModel addressModel, List<PluginConfigModel> pluginConfigs)
    {
        _bytesHandler ??= await BytesHandler.InstanceAsync(DeviceName);

        if (addressValue.ResultValue is null)
        {
            _graph.RecordSample(addressValue.AddressName, bm, false);
            ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {T("扩展参数不正确")}", "t:" + addressValue.AddressName);
            return;
        }

        OperateResult result = await _bytesHandler.TransformAsync(addressValue.ResultValue.GetSource<byte[]>(), addressValue.Time, bm, isStringReverseByteWord: _daqConfig.AutoPack?.IsStringReverseByteWord ?? false);
        if (!result.GetDetails(out ConcurrentDictionary<string, AddressValue>? res) || res is null)
        {
            _graph.RecordSample(addressValue.AddressName, bm, false);
            ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {string.Format(T("解包失败：{0}"), result.Message)}", "t:" + addressValue.AddressName);
            return;
        }

        foreach (var item in res)
        {
            _graph.RecordPoint(item.Key, item.Value.Quality == QualityType.Normal);
            // 路径冲突时仍需显示解包质量，但不得继续转发。
            if (_forwardingBlocked) continue;
            // 以原始地址名重新查索引与 MQ 配置，避免整批数据共用批次首地址的配置
            Volatile.Read(ref _addressIndex).TryGetValue(item.Key, out var sourceModel);
            _addressDatas.TryGetValue(sourceModel ?? addressModel, out var sourcePlugins);

            AddressModelCore newModel = new()
            {
                Address = item.Key,
                Describe = item.Value.AddressDescribe ?? string.Empty,
                EncodingType = item.Value.EncodingType,
                Guid = sourceModel?.Guid ?? addressModel.Guid,
                SimplifyValue = sourceModel?.SimplifyValue ?? addressModel.SimplifyValue,
                Length = item.Value.Length,
                Time = item.Value.Time,
                Topic = sourceModel?.Topic ?? addressModel.Topic,
                Type = item.Value.AddressDataType,
            };
            if (_cts is null)
                return;
            foreach (var mqConfig in sourcePlugins ?? pluginConfigs)
            {
                // 由当前设备独占连接，并按配置 Guid 缓存；其他设备停止不影响本设备。
                if (!_mqHandlers.TryGetValue(mqConfig.Guid, out var mq))
                {
                    mq = MqHandler.CreateScoped(mqConfig);
                    _mqHandlers[mqConfig.Guid] = mq;
                }
                var mqResult = await mq.ProduceAsync(mqConfig.Guid, newModel, item.Value, _mqSnPrefix);
                if (!mqResult.Status)
                    ThrottledLog(string.Format(T("MQ 转发失败 {0}: {1}"), item.Key, mqResult.Message), item.Key);
            }
        }
    }

    #endregion

    #region UA 转发（注入采集通道的 IDaq）
    /// <summary>
    /// 触发本设备注入 OPC UA 服务端（不等待）。
    /// 做法：把采集通道正在使用的 IDaq 对象直接交给 Snet.Opc 服务端借用，服务端自行建节点、采集，
    /// 并把 OPC 客户端的写入反写到设备；本类不再逐点创建节点或写值，也不额外建立连接。
    /// 触发时机：采集启动后、每个数据批次前（已注册时只是一次无分配的状态检查）、OPC UA 服务启停时（由管理器调用）。
    /// 注册要等服务端的生命周期门，启动/停止服务期间可能耗时数秒，所以放在后台任务里，不阻塞采集循环和启停门。
    /// </summary>
    public void TriggerUaForwarding()
    {
        var service = _uaService();
        var handler = _daqHandler;
        if (service is null || handler is null || !IsRun || _disposed || _forwardingBlocked) return;
        var plugin = _daqConfig;
        var daq = handler.GetOpenedDaq(plugin.Guid);
        if (daq is null) return;
        // 热路径：同一对象已注册、注册进行中、或失败退避中，都无需动作。
        if (UaForwarding.IsUpToDate(service, plugin.Guid, daq)) return;
        // 同一设备同一时刻只保留一个后台任务。
        if (Interlocked.CompareExchange(ref _uaBusy, 1, 0) != 0) return;
        // 快照：后台任务不读取之后可能被配置同步替换的字段。
        var addresses = _addressDatas.Keys.ToList();
        _uaTask = RegisterUaAsync(service, plugin, daq, addresses, _forwardingPath, plugin.AutoPack is not null);
    }

    /// <summary>后台执行一次注册并把结果写入日志；任何异常都在这里消化，结束时放开 <see cref="_uaBusy"/>。</summary>
    private async Task RegisterUaAsync(OpcUaServiceOperate service, PluginConfigModel plugin, IDaq daq,
        IReadOnlyCollection<IAddressModel> addresses, IReadOnlyList<string> devicePath, bool usePacker)
    {
        try
        {
            var result = await UaForwarding.EnsureRegisteredAsync(service, plugin, daq, () => addresses, usePacker, _uaLifetime.Token, devicePath);
            if (result is null) return;
            if (result.Status) _pushLog($"[{DeviceName}] {result.Message}");
            else ThrottledLog(result.Message ?? string.Empty, "ua:register");
        }
        catch (OperationCanceledException)
        {
            // 运行时正在释放，注册留待下次启动。
        }
        catch (Exception ex)
        {
            ThrottledLog($"OPC UA 注册异常: {ex.Message}", "ua:register");
        }
        finally
        {
            Volatile.Write(ref _uaBusy, 0);
        }
    }

    /// <summary>
    /// 设备停止或销毁前取消注册：先等进行中的后台注册结束，再通知服务端移除该设备（服务端不会关闭设备），
    /// 这样随后的取消订阅和释放不会撞上仍在使用设备的桥接。服务已停止时没有登记，直接返回；任何异常都在这里消化。
    /// </summary>
    private async Task UnregisterUaAsync()
    {
        var service = _uaService();
        var handler = _daqHandler;
        if (service is null || handler is null) return;
        var plugin = _daqConfig;
        var daq = handler.GetOpenedDaq(plugin.Guid);
        if (daq is null) return;
        try
        {
            await _uaTask.WaitAsync(UaStopTimeout);
            var result = await UaForwarding.UnregisterAsync(service, plugin.Guid, daq).WaitAsync(UaStopTimeout);
            if (result is { Status: true }) _pushLog($"[{DeviceName}] {result.Message}");
        }
        catch (Exception ex)
        {
            ThrottledLog($"OPC UA 取消注册异常: {ex.Message}", "ua:unregister");
        }
    }

    #endregion

    #region 日志节流
    /// <summary>失败日志节流：同一键 5 秒内只记一次，避免高频失败刷爆日志缓冲</summary>
    private void ThrottledLog(string message, string key)
    {
        var now = DateTime.UtcNow;
        if (_lastFailLog.TryGetValue(key, out var last) && now - last < FailLogThrottleWindow) return;
        _lastFailLog[key] = now;
        _pushLog($"[{DeviceName}] {message}");
    }

    /// <summary>停止采集并释放运行时拥有的通道、处理器和同步资源。</summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposalLock)
            return new ValueTask(_disposalTask ??= DisposeCoreAsync());
    }

    /// <summary>退出短同步锁后取得操作门，停止并释放当前代际；重复释放共用该任务。</summary>
    private async Task DisposeCoreAsync()
    {
        await Task.Yield();
        await _collectGate.WaitAsync();
        try
        {
            _disposed = true;
            _uaLifetime.Cancel();
            await StopInternalAsync();
        }
        finally { _collectGate.Release(); }
        GC.SuppressFinalize(this);
    }

    /// <summary>按整批点位与插件状态刷新采集灯。MQ 结果由转发设备独立显示。</summary>
    /// <param name="force">首次启动即使状态相同，也需推送启停按钮的变化。</param>
    private void RefreshCollectionStatus(bool force = false)
    {
        if (_disposed) return;
        var status = _graph.ObserveStatus(out var recovery);
        if (!force && CollectStatus == status && recovery is null) return;
        CollectStatus = status;
        LedGreen = status == "正常";
        LedRed = status is "异常" or "重连中" or "告警";
        _pushState(this);
        if (recovery is TimeSpan elapsed)
            _pushLog(CommunicationGraph.RecoveryMessage(DeviceHierarchy, T("已恢复，耗时"), elapsed));
    }
    #endregion
}
