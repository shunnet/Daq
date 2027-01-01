using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.data;
using Snet.Model.@event;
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
    /// <summary>只保留最近五秒内的键，动态日志包含时间戳时也有固定容量上限。</summary>
    private const int FailLogThrottleMilliseconds = 5000;
    private const int MaxThrottleEntries = 2048;
    /// <summary>状态推送节流窗口：数据事件高频时避免每条样本都触发整页重渲染（对齐 WPF 状态翻转才通知 + 1s 轮询运行时间）</summary>
    private static readonly TimeSpan StatePushThrottle = TimeSpan.FromMilliseconds(500);
    /// <summary>停止设备时等待 OPC UA 注册/取消注册完成的上限；服务端正在启动或停止时这些操作要排队等生命周期门。</summary>
    private static readonly TimeSpan UaStopTimeout = TimeSpan.FromSeconds(15);



    #endregion

    #region 字段
    /// <summary>同一把锁保护日志去重集合和按时间排序的过期队列，不在锁内通知页面。</summary>
    private readonly Lock _throttleLock = new();
    private readonly HashSet<string> _recentLogs = new(StringComparer.Ordinal);
    private readonly Queue<(string Key, long Tick)> _logExpiry = new();
    private DateTime _lastStatePush = DateTime.MinValue;
    /// <summary>上一次显示的驱动采样秒数，仅当前消费任务写入。</summary>
    private long _lastUpdateSecond = -1;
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
    internal GraphSource GraphSource() => new(_graph, IsRun, _mqHandlers, CollectTimeSeconds);

    /// <summary>与 WPF 共用的单设备配置同步器，项目树读锁只用于同步读取及提交内存快照。</summary>
    private readonly DeviceSettingsSync _settings;
    /// <summary>复用消息转发结果回调，避免高频采样持续创建相同委托。</summary>
    private readonly Func<PluginConfigModel, string, OperateResult, CancellationToken, Task> _reportForward;
    private readonly Action<string, DateTime?> _pushLog;
    private readonly Action<DeviceRuntime> _pushState;
    private readonly Func<OpcUaServiceOperate?> _uaService;
    private readonly LocalizationService _localization;
    private readonly object _projectTreeLock;

    private DqaHandler? _daqHandler;
    private Channel<EventDataResult>? _dataChannel;
    /// <summary>保留各代实际注册的委托，旧驱动在重启后返回相同 Guid 的迟到事件也能识别。</summary>
    private EventHandlerAsync<EventDataResult>? _dataListener;
    private EventHandlerAsync<EventInfoResult>? _infoListener;
    private readonly ConcurrentDictionary<string, MqHandler> _mqHandlers = new();
    private readonly RuntimeSecondsRecorderHandler _runtime = new();
    /// <summary>串行核对订阅代次和提交状态；不得在此锁内等待插件、通道或页面回调。</summary>
    private readonly Lock _sessionGate = new();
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

    /// <summary>只由当前消费任务访问，停止后随处理器一并清理。</summary>
    private readonly BytesModelCache _bytesModels = new();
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
        : this(deviceNode, uaService, (message, _) => pushLog(message), pushState, localization, projectTreeLock)
    {
    }

    /// <summary>Web 宿主额外传递驱动时间，消费排队时仍展示实际事件时间。</summary>
    internal DeviceRuntime(IProjectTreeViewModel deviceNode, Func<OpcUaServiceOperate?> uaService,
        Action<string, DateTime?> pushLog, Action<DeviceRuntime> pushState, LocalizationService localization, object projectTreeLock)
    {
        _projectTreeLock = projectTreeLock;
        _reportForward = ReportForwardAsync;
        lock (_projectTreeLock)
        {
            _daqConfig = DeviceSettings.Snapshot(deviceNode.DaqDetails!);
            _deviceNode = deviceNode;
            _addressDatas = DeviceSettings.Snapshot(ProjectHandlerCore.ToAddressMqDictionary(deviceNode.Details ?? new()));
            _settings = new DeviceSettingsSync(_collectGate, projectTreeLock, deviceNode, _addressDatas);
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

    /// <summary>提交已与项目树隔离的配置，转发更新仅刷新目标和地址索引，保留采集状态及样本时间。</summary>
    /// <param name="node">本次同步对应的项目节点。</param>
    /// <param name="change">配置对当前设备的实际影响。</param>
    /// <param name="addresses">本次提交的全部点位和目标。</param>
    /// <param name="blocked">是否因完整路径冲突暂停转发。</param>
    /// <returns>批次结束后摘下的旧目标，退出项目树锁后再等待清理。</returns>
    private List<MqHandler>? PublishSettings(IProjectTreeViewModel node, DeviceChangeKind change,
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses, bool blocked)
    {
        List<MqHandler>? retired = null;
        var index = new ConcurrentDictionary<string, IAddressModel>(StringComparer.Ordinal);
        foreach (var address in addresses.Keys)
            index[address.Address] = address;
        if (change == DeviceChangeKind.Acquisition)
        {
            _daqConfig = DeviceSettings.Snapshot(node.DaqDetails);
            SetCollectionStatus("未采集");
            UpdateTime = "-";
            _lastUpdateSecond = -1;
            _graph = new CommunicationGraph(node.Name, _daqConfig, addresses, blocked);
            _forwardingPath = node.GetHierarchyNames();
            _hierarchyPath = string.Join(" > ", _forwardingPath);
            _mqSnPrefix = MqHandler.CreateDeviceSnPrefix(_forwardingPath);
            _forwardingBlocked = blocked;
        }
        else
        {
            _graph.UpdateTargets(addresses);
            retired = MqHandler.DetachRetired(_mqHandlers, addresses);
        }
        Volatile.Write(ref _addressDatas, addresses);
        Volatile.Write(ref _addressIndex, index);
        return retired;
    }

    /// <summary>配置变更与启停共用同一把门，旧任务退出后才替换索引和配置。</summary>
    /// <param name="deviceNode">已保存的项目设备节点。</param>
    /// <param name="duplicatePaths">项目树中无法唯一识别设备的 SN 前缀集合。</param>
    public Task ApplySettingsAsync(IProjectTreeViewModel deviceNode, IReadOnlySet<string> duplicatePaths)
        => ApplySettingsAsync(deviceNode, duplicatePaths, DeviceRuntimeManager.LoadPluginVersions());

    /// <summary>批量同步复用同一个插件版本索引，设备锁只保护采集生命周期和内存快照。</summary>
    internal Task ApplySettingsAsync(IProjectTreeViewModel deviceNode, IReadOnlySet<string> duplicatePaths,
        IReadOnlyDictionary<string, string> versions) => RefreshSettingsAsync(deviceNode, duplicatePaths, versions, default);

    /// <summary>批量同步时额外观察管理器停止信号，让在途转发可随宿主退出，避免退出和配置刷新相互等待。</summary>
    internal async Task RefreshSettingsAsync(IProjectTreeViewModel deviceNode, IReadOnlySet<string> duplicatePaths,
        IReadOnlyDictionary<string, string> versions, CancellationToken stopping)
    {
        await _collectGate.WaitAsync();
        try
        {
            if (_disposed) return;
            var first = !_settings.Initialized;
            var reportConflict = false;
            var softStart = false;
            List<MqHandler>? retired = null;
            var restart = await _settings.ApplyAsync(deviceNode, duplicatePaths, () => _disposed, () => IsRun, StopInternalAsync,
                (change, addresses, blocked) =>
                {
                    if (change != DeviceChangeKind.None)
                        retired = PublishSettings(deviceNode, change, addresses, blocked);
                    reportConflict = change == DeviceChangeKind.Acquisition && blocked;
                    softStart = deviceNode.IsSoftStart;
                    _deviceNode = deviceNode;
                    DeviceName = deviceNode.Name;
                    DeviceVersion = versions.GetValueOrDefault(DeviceType, "-");
                    AddressCount = ProjectHandlerCore.CountAddressNodes(deviceNode.Details);
                }, stopping);
            if (restart is null) return;
            if (retired is not null)
            {
                foreach (var old in retired)
                {
                    try { await old.DisposeAsync(); }
                    catch (Exception ex) { WriteLog($"[{DeviceName}] MQ 释放异常: {ex.GetType().Name}", false); }
                }
            }
            if (reportConflict)
                WriteLog(string.Format(T("设备路径重复，已暂停此设备的 MQ 和 OPC UA 转发：{0}"), DeviceHierarchy), false);
            if (!stopping.IsCancellationRequested && (restart.Value || (first && softStart)))
            {
                // 运行中更换配置相当于重启。普通同步及手动停采后再启动仍沿用累计时间。
                if (restart.Value) _runtime.Reset();
                await CollectInternalAsync();
            }
            _pushState(this);
        }
        finally { _collectGate.Release(); }
    }

    #endregion

    #region 采集控制
    /// <summary>启动采集（先启动通道和消费者，再订阅地址并计时）。
    /// 通道与事件订阅仅在首次启动时创建一次，避免重复订阅叠加；SemaphoreSlim 防双击并发重复订阅。</summary>
    public async Task CollectAsync()
    {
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
                SetCollectionStatus("启动失败");
                _pushState(this);
                WriteLog(string.Format(T("[{0}] 启动采集失败: {1}"), DeviceName, T("设备下没有可采集的地址")), false);
                return;
            }
            _failedBytesModels.Clear();

            if (_daqHandler is null)
            {
                // 对齐 WPF CollectAsync：InstanceAsync 单例（CoreUnify 静态容器，同配置复用）
                _daqHandler = await DqaHandler.InstanceAsync(_daqConfig);
                _dataChannel = Channel.CreateBounded<EventDataResult>(ChannelCapacity);
                var session = new CancellationTokenSource();
                lock (_sessionGate) _cts = session;
                _dataListener = (sender, value) => OnDataEvent(session, sender, value);
                _infoListener = (sender, value) => OnInfoEvent(session, sender, value);
                _daqHandler.OnDataEventAsync += _dataListener;
                _daqHandler.OnInfoEventAsync += _infoListener;
                // 消费循环整体脱离电路同步上下文（Task.Run 入口 + 内部 await 沿用线程池）：
                // 插件失败风暴/阻塞调用不会占住 Blazor 电路线程，停止按钮始终可响应
                var token = session.Token;
                _consumeTask = Task.Run(() => ConsumeAsync(token));
            }
            var result = await _daqHandler.SubscribeAsync(_daqConfig.Guid, _addressDatas.Keys.ToList(), _daqConfig.AutoPack);
            if (!result.Status)
            {
                // 先让旧回调退出，随后写入最终状态；避免清理期间的普通信息覆盖启动失败。
                await ReleaseHandlerInternalAsync();
                SetCollectionStatus("启动失败");
                _pushState(this);
                WriteLog(string.Format(T("[{0}] 启动采集失败: {1}"), DeviceName, result.Message), false, result.Time);
                return;
            }

            IsRun = true;
            _runtime.Start();
            RefreshCollectionStatus(force: true);
            // 日志显示实际订阅数，包含未配置转发的地址。
            WriteLog(string.Format(T("[{0}] 启动采集成功，地址数 {1}"), DeviceName, _addressDatas.Count));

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
                    WriteLog(string.Format(T("[{0}] WebApi 启动{1}: {2}") + "{3}", DeviceName, waResult.Status ? T("成功") : T("失败"), waResult.Message, tip), waResult.Status, waResult.Time);
                }
                catch (Exception ex)
                {
                    WriteLog(string.Format(T("[{0}] WebApi 启动异常: {1}"), DeviceName, ex.Message), false);
                }
            }
        }
        catch (Exception ex)
        {
            await ReleaseHandlerInternalAsync();
            IsRun = false;
            _runtime.Stop();
            SetCollectionStatus("启动失败");
            _pushState(this);
            WriteLog(string.Format(T("[{0}] 启动采集异常: {1}"), DeviceName, ex.Message), false);
        }

    }

    #endregion

    #region 停止与资源释放
    /// <summary>释放采集 handler 及相关资源（无锁版，须在 _collectGate 持有内调用）。
    /// 插件实例缓存创建时的参数快照（IP/端口等），配置变更或采集失败后必须置空，下次采集用最新配置重建</summary>
    private async Task ReleaseHandlerInternalAsync(bool consumersStopped = false)
    {
        // 只有启动失败、独立清理时尚未退订，正常停止路径不重复注销。
        if (!consumersStopped)
        {
            await StopConsumersAsync();
            await UnregisterUaAsync();
        }
        if (_daqHandler is not null)
        {
            try { await _daqHandler.DisposeAsync(); }
            catch (Exception ex)
            {
                WriteLog(string.Format(T("[{0}] 退订异常: {1}"), DeviceName, ex.Message), false);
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
            catch (Exception ex) { WriteLog($"[{DeviceName}] MQ 释放异常: {ex.Message}", false); }
        }
        _mqHandlers.Clear();
        _graph.Reset();
        lock (_throttleLock)
        {
            _recentLogs.Clear();
            _logExpiry.Clear();
        }
        if (_bytesHandler is not null)
        {
            try { await _bytesHandler.DisposeAsync(); }
            catch (Exception ex) { WriteLog($"[{DeviceName}] 字节处理器释放异常: {ex.Message}", false); }
            _bytesHandler = null;
        }
        _bytesModels.Clear();
        _failedBytesModels.Clear();
    }

    /// <summary>先撤销本代回调的写权限，再取消消费。旧回调即使在重启后才执行，也无法污染新一代的图谱和状态。</summary>
    private async Task StopConsumersAsync()
    {
        CancellationTokenSource? stopped;
        lock (_sessionGate)
        {
            stopped = _cts;
            _cts = null;
        }
        stopped?.Cancel();
        _dataChannel?.Writer.TryComplete();
        if (_daqHandler is not null && _infoListener is not null)
            _daqHandler.OnInfoEventAsync -= _infoListener;
        _infoListener = null;
        // 旧消费任务完全退出后才允许释放 handler 或创建下一代通道。
        await (_consumeTask ?? Task.CompletedTask);
        _consumeTask = null;
        _dataListener = null;
        stopped?.Dispose();
    }

    /// <summary>带锁释放采集 handler（供配置变更时未运行设备清理旧实例，对齐 WPF 改配置后重新采集语义）</summary>
    public async Task ResetHandlerAsync()
    {
        await _collectGate.WaitAsync();
        try
        {
            if (IsRun) await StopInternalAsync();
            else await ReleaseHandlerInternalAsync();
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
        try { if (!_disposed) await StopInternalAsync(); }
        finally { _collectGate.Release(); }
    }

    private async Task StopInternalAsync()
    {
        try
        {
            // 立即停止计时并取消本轮消费。UA 注销可能等待服务生命周期门，等待期间不应继续转发。
            bool wasRunning = IsRun;
            IsRun = false;
            _runtime.Stop();
            await StopConsumersAsync();
            await UnregisterUaAsync();

            if (_daqHandler is not null)
            {
                try
                {
                    if (wasRunning)
                        await _daqHandler.UnSubscribeAsync(_daqConfig.Guid, _addressDatas.Keys.ToList());
                }
                catch (Exception ex)
                {
                    WriteLog(string.Format(T("[{0}] 退订异常: {1}"), DeviceName, ex.Message), false);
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
                        WriteLog(string.Format(T("[{0}] WebApi 关闭异常: {1}"), DeviceName, ex.Message), false);
                    }
                }
            }
            await ReleaseHandlerInternalAsync(consumersStopped: true);

            SetCollectionStatus("未采集");
            _pushState(this);
            WriteLog(string.Format(T("[{0}] 停止采集"), DeviceName));
        }
        finally
        {
            IsRun = false;
            _runtime.Stop();
        }
    }

    /// <summary>重试：重置计时后停止并重新启动，终态不再处理页面的过期命令。</summary>
    public async Task RetryAsync()
    {
        await _collectGate.WaitAsync();
        try
        {
            if (_disposed) return;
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

    /// <summary>返回当前设备对应的项目节点，提交软启命令时须校验仍属于当前项目树。</summary>
    internal IProjectTreeViewModel ProjectNode
    {
        get { lock (_projectTreeLock) return _deviceNode; }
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
            WriteLog(string.Format(T("[{0}] {1}"), DeviceName, status.Message), time: status.Time);
            return status;
        }
        var result = await handler.WAOnAsync(_daqConfig.Guid, _daqConfig.WebApi);
        var tip = !result.Status && _daqConfig.WebApi.Port > 0 && _daqConfig.WebApi.Port < 1024
            ? T("（端口小于 1024 需管理员权限运行或 netsh URLACL 授权）")
            : "";
        WriteLog(string.Format(T("[{0}] WebApi 启动{1}: {2}") + "{3}", DeviceName, result.Status ? T("成功") : T("失败"), result.Message, tip), result.Status, result.Time);
        return result;
    }

    /// <summary>停止当前采集实例的 WebApi，不额外发起连接。</summary>
    public Task<OperateResult> WebApiStopAsync() => RunWebApiOperationAsync(WebApiStopCoreAsync);

    /// <summary>操作门内执行 WebApi Stop，禁止与采集启停、配置替换并发。</summary>
    private async Task<OperateResult> WebApiStopCoreAsync()
    {
        var handler = _daqHandler;
        if (handler is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 采集未启动，无法操作 WebApi"), DeviceName));
        if (_daqConfig.WebApi is null)
            return OperateResult.CreateFailureResult(string.Format(T("[{0}] 未设置 WebApi 参数"), DeviceName));
        // WAStatusAsync 会尝试打开采集连接；停止命令必须只作用于现有实例。
        var result = await handler.WAOffAsync(_daqConfig.Guid);
        WriteLog(string.Format(T("[{0}] WebApi 停止{1}: {2}"), DeviceName, result.Status ? T("成功") : T("失败"), result.Message), result.Status, result.Time);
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
        catch (Exception ex)
        {
            // WebApi 操作失败只反馈本次请求，采集及页面电路继续运行。
            return OperateResult.CreateFailureResult(ex.Message);
        }
        finally { _collectGate.Release(); }
    }

    #endregion

    #region 数据事件与消费
    /// <summary>数据事件入队（一次订阅，避免重复叠加；带取消令牌防停止时挂起）</summary>
    private async Task OnDataEvent(CancellationTokenSource cts, object? sender, EventDataResult e)
    {
        ChannelWriter<EventDataResult> writer;
        CancellationToken token;
        lock (_sessionGate)
        {
            if (cts != _cts || _disposed || _dataChannel is null || sender is string id && id != _daqConfig.Guid) return;
            writer = _dataChannel.Writer;
            token = cts.Token;
            if (e.Status) _graph.RecordBatch();
        }
        try
        {
            await writer.WriteAsync(e, token);
        }
        catch (Exception ex) when (cts.IsCancellationRequested &&
            ex is OperationCanceledException or ObjectDisposedException or ChannelClosedException)
        {
            // 已捕获的回调与停止并发时，取消、通道关闭、令牌源释放均为正常退出。
        }
        catch (Exception ex)
        {
            WriteLog(string.Format(T("[{0}] 数据入队异常: {1}"), DeviceName, ex.Message), false);
        }
    }

    /// <summary>只允许当前订阅的驱动更新连接状态。日志与页面通知均在退出状态锁后发送。</summary>
    private Task OnInfoEvent(CancellationTokenSource session, object? sender, EventInfoResult e)
    {
        lock (_sessionGate)
        {
            if (session != _cts || _disposed || sender is string id && id != _daqConfig.Guid) return Task.CompletedTask;
            _graph.RecordInfo(e);
        }
        RefreshCollectionStatus(session: session);
        if (!string.IsNullOrWhiteSpace(e.Message))
            WriteThrottled(e.Message, (e.Status ? "info:" : "error:") + e.Message, e.Status, e.Time);
        return Task.CompletedTask;
    }

    /// <summary>逐批处理本次订阅的数据。停止时放弃队列剩余事件，单批故障不影响接收下一批。</summary>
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
                // ReadAllAsync 可能在取消后继续返回已经入队的事件，禁止旧批次继续推进状态。
                if (token.IsCancellationRequested) return;
                try
                {
                    // 记录驱动实际采集时刻；失败批次也更新，同一秒只格式化一次。
                    long second = e.Time.Ticks / TimeSpan.TicksPerSecond;
                    if (second != _lastUpdateSecond)
                    {
                        _lastUpdateSecond = second;
                        UpdateTime = e.Time.ToString("yyyy-MM-dd HH:mm:ss");
                    }
                    // 失败数据事件上报信息栏（对齐 WPF DataSyncChannelDataEventAsync 的 ResultMsgAsync 分支）
                    if (!e.Status)
                    {
                        _graph.RecordFailure();
                        RefreshCollectionStatus();
                        if (!string.IsNullOrWhiteSpace(e.Message))
                            WriteThrottled(e.Message, "e:" + e.Message, false, e.Time);
                        continue;
                    }
                    // 数据批次前做一次廉价检查：UA 服务换了新实例、或上次注册失败已过退避期时，在后台重新注入
                    TriggerUaForwarding();

                    // 支持字典与列表两种数据形态（列表为多批次解包结果），对齐 WPF DataSyncChannelDataEventAsync
                    // 驱动一次回调可能返回多张表，全部处理完才允许切换转发配置。
                    await _settings.BeginBatchAsync(token);
                    try
                    {
                        switch (e.ResultData)
                        {
                            case ConcurrentDictionary<string, AddressValue> dict:
                                await ProcessKeysAsync(dict, token);
                                break;
                            case List<ConcurrentDictionary<string, AddressValue>> list:
                                foreach (var d in list)
                                {
                                    if (token.IsCancellationRequested) return;
                                    await ProcessKeysAsync(d, token);
                                }
                                break;
                            default:
                                // 插件声明成功却未返回支持的数据形态，不能沿用上一批的正常质量。
                                _graph.RecordFailure();
                                break;
                        }
                    }
                    finally { _settings.EndBatch(); }
                    if (token.IsCancellationRequested) return;
                    // 状态变化立即推送；正常批次合并状态通知与定时刷新，避免同一批重复推送。
                    var now = DateTime.UtcNow;
                    bool periodic = now - _lastStatePush >= StatePushThrottle;
                    if (periodic) _lastStatePush = now;
                    RefreshCollectionStatus(force: periodic);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // 单次驱动数据或注册回调异常不能结束消费循环，否则后续好点无法恢复且有界队列会写满。
                    _graph.RecordFailure();
                    RefreshCollectionStatus();
                    ThrottledLog(string.Format(T("[{0}] 数据通道异常: {1}"), DeviceName, ex.Message), "batch:failure");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 停止采集的正常路径
        }
        catch (Exception ex)
        {
            WriteLog(string.Format(T("[{0}] 数据通道异常: {1}"), DeviceName, ex.Message), false);
        }
        finally
        {
            // H1 修复：消费循环退出（取消或异常）时自动退订事件，避免事件链永久挂起/泄漏
            if (_dataListener is not null) handler.OnDataEventAsync -= _dataListener;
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
            if (token.IsCancellationRequested) return;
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

                var bm = _bytesModels.Resolve(addressValue);
                // 参数存在但解析失败：该地址配置了字节解析但无法获得模型，提示后丢弃，避免每周期刷屏
                if (bm is not { Count: > 0 } && addressValue.AddressExtendParam != null)
                {
                    _graph.RecordPoint(kv.Key, false);
                    if (_failedBytesModels.TryAdd(addressValue.AddressName, 0))
                        ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {T("扩展参数不正确")}", "bm:" + addressValue.AddressName);
                    continue;
                }

                // 无字节模型，直接转发
                if (bm == null)
                {
                    if (!_forwardingBlocked)
                        await ForwardAsync(addressModel, addressValue, pluginConfigs, token);
                    continue;
                }

                // 字节转换与转发（组包批次 / 手动设置扩展参数的地址均按模型解包，不区分值是否字节数组）
                await TransformAndForwardAsync(addressValue, bm, addressModel, pluginConfigs, token);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    break;
                ThrottledLog(string.Format(T("地址 {0} 处理异常: {1}"), kv.Key, ex.Message), kv.Key);
            }
        }
    }

    /// <summary>字节转换并转发到 MQ（原样移植 WPF ConsoleDeviceModel.TransformAndForwardAsync）</summary>
    private async Task TransformAndForwardAsync(AddressValue addressValue, List<BytesModel> bm, IAddressModel addressModel,
        List<PluginConfigModel> pluginConfigs, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        OperateResult result;
        try
        {
            var bytes = addressValue.ResultValue?.GetSource<byte[]>();
            if (bytes is null)
            {
                _graph.RecordUnpacked(addressValue, bm, null);
                ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {T("扩展参数不正确")}", "t:" + addressValue.AddressName);
                return;
            }
            _bytesHandler ??= await BytesHandler.InstanceAsync(DeviceName);
            if (token.IsCancellationRequested) return;
            result = await _bytesHandler.TransformAsync(bytes, addressValue.Time, bm, isStringReverseByteWord: _daqConfig.AutoPack?.IsStringReverseByteWord ?? false);
        }
        catch
        {
            _graph.RecordUnpacked(addressValue, bm, null);
            throw;
        }
        if (token.IsCancellationRequested) return;
        var res = _graph.RecordUnpacked(addressValue, bm, result);
        if (!result.Status || res is null)
        {
            ThrottledLog($"{DeviceHierarchy}, {addressValue.AddressName} - {string.Format(T("解包失败：{0}"), result.Message)}", "t:" + addressValue.AddressName);
            if (res is null) return;
        }

        if (_forwardingBlocked) return;
        var packed = addressValue.AddressExtendParam is List<BytesModel>;
        foreach (var item in res)
        {
            if (token.IsCancellationRequested) return;
            if (item.Value?.Quality != QualityType.Normal) continue;
            // 自动组包每个子项独立查找来源，缺失时跳过。手动解包始终沿用来源地址的身份和转发绑定，
            // 防止子项名称与另一个点位相同而写入错误主题。
            var sourceModel = addressModel;
            var sourcePlugins = pluginConfigs;
            if (packed && (!Volatile.Read(ref _addressIndex).TryGetValue(item.Key, out sourceModel)
                || !_addressDatas.TryGetValue(sourceModel, out sourcePlugins))) continue;

            await MqHandler.ForwardAsync(_mqHandlers, sourcePlugins, sourceModel, item.Value, _mqSnPrefix,
                _reportForward, token, item.Key);
        }
    }

    /// <summary>
    /// 直采点和解包子项复用同一条转发路径。单次发送由插件负责完成，停采后不再启动下一条发送。
    /// 设备独占连接，按配置 Guid 缓存，其他设备的启停不影响当前通道。
    /// </summary>
    private ValueTask ForwardAsync(IAddressModel address, AddressValue value, List<PluginConfigModel> plugins,
        CancellationToken token) => MqHandler.ForwardAsync(_mqHandlers, plugins, address, value, _mqSnPrefix, _reportForward, token);

    /// <summary>转发结果只影响目标状态，沿用原有的按目标和地址节流的错误日志，停采后不再追加提示。</summary>
    private Task ReportForwardAsync(PluginConfigModel plugin, string address, OperateResult result, CancellationToken token)
    {
        if (!result.Status && !token.IsCancellationRequested)
            WriteThrottled(string.Format(T("MQ 转发失败 {0}: {1}"), address, result.Message),
                $"mq:{plugin.Guid}:{address}", false, result.Time, "Mq");
        return Task.CompletedTask;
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
            if (result.Status) WriteLog($"[{DeviceName}] {result.Message}", time: result.Time);
            else WriteThrottled(result.Message ?? string.Empty, "ua:register", false, result.Time);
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
            try { await _uaTask.WaitAsync(UaStopTimeout); }
            finally
            {
                // 注册超时后也要释放旧代的占位，防止迟到的注册把已停止的设备重新挂回服务端。
                var result = await UaForwarding.UnregisterAsync(service, plugin.Guid, daq).WaitAsync(UaStopTimeout);
                if (result is { Status: true }) WriteLog($"[{DeviceName}] {result.Message}", time: result.Time);
            }
        }
        catch (Exception ex)
        {
            ThrottledLog($"OPC UA 取消注册异常: {ex.Message}", "ua:unregister");
        }
    }

    #endregion

    #region 日志节流
    /// <summary>显式写入级别，避免名为 Error、Info 等的设备被误作级别前缀。</summary>
    private void WriteLog(string message, bool success = true, DateTime? time = null) =>
        _pushLog((success ? "[Info] " : "[Error] ") + message, time);

    /// <summary>失败日志节流：同一键 5 秒内只记一次，避免高频失败刷爆日志缓冲</summary>
    private void ThrottledLog(string message, string key) => WriteThrottled(message, key, false);

    /// <summary>由采集或转发结果指定消息级别，命中节流时不再拼接显示字符串。</summary>
    private void WriteThrottled(string message, string key, bool success, DateTime? time = null, string source = "Daq")
    {
        lock (_throttleLock)
        {
            // 使用单调时钟淘汰过期项；每项至多入队和出队一次，不逐条遍历整张表。
            long now = Environment.TickCount64;
            while (_logExpiry.TryPeek(out var oldest) && now - oldest.Tick >= FailLogThrottleMilliseconds)
                _recentLogs.Remove(_logExpiry.Dequeue().Key);
            if (!_recentLogs.Add(key)) return;
            if (_logExpiry.Count >= MaxThrottleEntries)
                _recentLogs.Remove(_logExpiry.Dequeue().Key);
            _logExpiry.Enqueue((key, now));
        }
        WriteLog($"[ {source} ] [{DeviceName}] {message}", success, time);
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

    /// <summary>同步设置采集状态与指示灯。配置切换、启动失败和采样更新均先更新快照，再由调用方统一通知。</summary>
    /// <param name="status">未本地化的状态标识，供各个电路按自身语言显示。</param>
    private void SetCollectionStatus(string status)
    {
        CollectStatus = status;
        LedGreen = status == "正常";
        LedRed = status is "异常" or "重连中" or "启动失败";
    }

    /// <summary>按整批点位与插件状态刷新采集灯。MQ 结果由转发设备独立显示。</summary>
    /// <param name="force">首次启动即使状态相同，也需推送启停按钮的变化。</param>
    /// <param name="session">信息回调所属的订阅，消费任务已由启停流程等待退出，无需另传。</param>
    private void RefreshCollectionStatus(bool force = false, CancellationTokenSource? session = null)
    {
        TimeSpan? recovery;
        lock (_sessionGate)
        {
            if (_disposed || session != null && session != _cts) return;
            var status = _graph.ObserveStatus(out recovery);
            if (!force && CollectStatus == status && recovery is null) return;
            SetCollectionStatus(status);
        }
        _pushState(this);
        if (recovery is TimeSpan elapsed)
            WriteLog(CommunicationGraph.RecoveryMessage(DeviceHierarchy, T("已恢复，耗时"), elapsed));
    }
    #endregion
}
