using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using System.Collections.Concurrent;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 设备运行时管理器：按项目树设备节点惰性创建/同步 DeviceRuntime，配置变更自动重载。
/// 订阅 AppState.EntityChanged 自动同步（对齐 WPF 全局单例 ConsoleModel：配置一变所有设备快照立即刷新，
/// 不依赖某个控制台页面电路是否在线）。
/// </summary>
public class DeviceRuntimeManager : IAsyncDisposable
{
    #region 字段与事件
    private readonly ConcurrentDictionary<string, DeviceRuntime> _runtimes = new();
    private readonly LoggerBuffer _logger;
    private readonly LocalizationService _localization = new();
    private readonly object _syncLock = new();
    private Task _pendingSync = Task.CompletedTask;
    /// <summary>当前排队同步共用的停采信号。全停后下一轮使用新令牌，不影响后续启动。</summary>
    private CancellationTokenSource _syncStopping = new();
    private readonly AppStateService _appState;
    /// <summary>上次通知所见的 UA 服务引用，用实例变化区分重启与普通配置、忙碌状态刷新。</summary>
    private Snet.Opc.ua.service.OpcUaServiceOperate? _observedUaService;
    /// <summary>同步锁内进入终态，采样回调无需取得配置同步锁即可停止刷新。</summary>
    private volatile bool _disposed;
    private Task? _disposeTask;

    /// <summary>设备集合发生新增或移除时触发。</summary>
    public event Action? RuntimesChanged;
    /// <summary>单个设备运行状态变化时触发。</summary>
    public event Action<DeviceRuntime>? RuntimeStateChanged;

    /// <summary>仅保护设备成员快照及显示状态，不跨越设备调用、异步等待或页面通知。</summary>
    private readonly Lock _displayLock = new();
    /// <summary>并发字典的 Values 每次都会复制所有成员。成员不变时，各电路复用同一份只读集合。</summary>
    private ICollection<DeviceRuntime>? _runtimeSnapshot;
    /// <summary>只比较实时显示的四项。名称、版本、地址数及软启标志仍由配置同步完成事件统一更新。</summary>
    private readonly Dictionary<DeviceRuntime, (bool Running, string Status, string Updated, int Seconds)> _displayStates = [];

    /// <summary>所有控制台页面共享一次状态比较。设备墙只关心是否需要刷新，不为每台设备重复读取采样结果。</summary>
    internal event Action? ConsoleStateChanged;

    /// <summary>创建设备运行时管理器并订阅全局配置变化。</summary>
    /// <param name="logger">应用内日志缓冲区。</param>
    /// <param name="appState">项目配置和服务端状态。</param>
    public DeviceRuntimeManager(LoggerBuffer logger, AppStateService appState)
    {
        _logger = logger;
        _appState = appState;
        // 感知更新：插件/地址/项目修改后立即同步设备快照（SN、层级、地址集）
        appState.EntityChanged += OnEntityChanged;
        // OPC UA 服务端启停后立即让正在采集的设备注入/重新注入（数据不变的设备不会再产生数据批次）
        appState.ServerStateChanged += OnServerStateChanged;
    }

    /// <summary>获取当前设备运行时的线程安全快照视图。</summary>
    public IEnumerable<DeviceRuntime> Runtimes
    {
        get { lock (_displayLock) return _runtimeSnapshot ??= _runtimes.Values; }
    }
    /// <summary>获取当前设备运行时数量。</summary>
    public int Count => _runtimes.Count;

    #endregion

    #region 控制台刷新
    /// <summary>保留原有逐设备通知。高频采样可能重复推送相同的秒数和状态，此时无需唤醒页面。</summary>
    /// <param name="runtime">产生通知的采集实例，已移除的实例不能重建显示记录。</param>
    private void OnRuntimeStateChanged(DeviceRuntime runtime)
    {
        RuntimeStateChanged.Publish(runtime);
        if (!_disposed && UpdateDisplayState(runtime)) ConsoleStateChanged.Publish();
    }

    /// <summary>复用宿主的一秒采样。即使驱动静默，运行时长仍随实际计时器推进，同一批设备只通知一次。</summary>
    internal void SampleDevices()
    {
        if (_disposed || ConsoleStateChanged is null) return;
        bool changed = false;
        foreach (var runtime in Runtimes)
            if (runtime.IsRun) changed |= UpdateDisplayState(runtime);
        if (changed && !_disposed) ConsoleStateChanged.Publish();
    }

    /// <summary>串行比较采样和设备回调所见的值，防止迟到通知覆盖新状态。锁内只读显示值，不调用页面或驱动。</summary>
    /// <param name="runtime">配置同步登记的设备实例。</param>
    /// <returns>该设备的显示内容与上次不同且仍属于当前控制台时返回真。</returns>
    private bool UpdateDisplayState(DeviceRuntime runtime)
    {
        lock (_displayLock)
        {
            if (!_displayStates.TryGetValue(runtime, out var previous)) return false;
            var current = (runtime.IsRun, runtime.CollectStatus, runtime.UpdateTime, runtime.CollectTimeSeconds);
            if (previous == current) return false;
            _displayStates[runtime] = current;
            return true;
        }
    }
    #endregion

    #region 同步与生命周期
    /// <summary>后台配置变更只需排队；无人等待时也要及时记录本轮同步失败。</summary>
    /// <param name="appState">本轮同步读取的项目配置。</param>
    public void SyncFromProjects(AppStateService appState) => _ = ObserveSyncAsync(appState);

    /// <summary>非等待式通知也必须观察任务结果，避免静默丢失最后一次同步错误。</summary>
    private async Task ObserveSyncAsync(AppStateService appState)
    {
        try { await SyncFromProjectsAsync(appState).ConfigureAwait(false); }
        catch (Exception ex) { _logger.Push($"[Error] 设备同步失败: {ex.Message}"); }
    }

    /// <summary>按提交顺序同步设备；宿主启动和手动刷新等待本轮完成后再显示数量。</summary>
    /// <param name="appState">本轮同步读取的项目配置。</param>
    /// <returns>本轮设备更新和失效设备释放均完成后结束的任务。</returns>
    public Task SyncFromProjectsAsync(AppStateService appState)
    {
        lock (_syncLock)
        {
            if (_disposed) return Task.CompletedTask;
            return _pendingSync = SynchronizeAfterAsync(_pendingSync, appState, _syncStopping.Token);
        }
    }

    /// <summary>等待前一次同步完成后应用最新项目快照，确保配置重载和释放按顺序执行。</summary>
    private async Task SynchronizeAfterAsync(
        Task previous,
        AppStateService appState,
        CancellationToken stopping)
    {
        // 不在创建任务的短同步锁内执行设备初始化或外部回调。
        // 独立于调用页面的渲染上下文。上一轮失败已由其调用方处理，不阻断后续修复配置。
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);

        // 排队任务开始时再读取最新树，避免并发提交将已经删除的设备重新加入。
        List<IProjectTreeViewModel> devices;
        HashSet<string> duplicatePaths;
        lock (appState.ProjectTreeLock)
        {
            devices = appState.ProjectDict.GetAllDeviceNodes();
            duplicatePaths = ProjectHandlerCore.GetDuplicateDevicePaths(devices);
        }
        // 每轮只读一次插件清单，文件读取与反序列化均在项目树锁之外完成。
        IReadOnlyDictionary<string, string>? versions = null;
        var valid = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            if (device.DaqDetails is null)
                continue;

            valid.Add(device.DaqDetails.Guid);
            if (!_runtimes.TryGetValue(device.DaqDetails.Guid, out var runtime))
            {
                runtime = new DeviceRuntime(device, () => appState.UaService, _logger.PushDevice,
                    OnRuntimeStateChanged, _localization, appState.ProjectTreeLock);
                lock (_displayLock)
                {
                    _displayStates.Add(runtime, (runtime.IsRun, runtime.CollectStatus, runtime.UpdateTime, runtime.CollectTimeSeconds));
                    _runtimes[device.DaqDetails.Guid] = runtime;
                    _runtimeSnapshot = null;
                }
            }
            versions ??= LoadPluginVersions();
            await ApplySettingsAsync(runtime, device, duplicatePaths, versions, stopping).ConfigureAwait(false);
        }

        foreach (var guid in _runtimes.Keys.Where(guid => !valid.Contains(guid)))
        {
            DeviceRuntime? runtime;
            lock (_displayLock)
            {
                if (!_runtimes.TryRemove(guid, out runtime)) continue;
                _displayStates.Remove(runtime);
                _runtimeSnapshot = null;
            }
            await runtime.DisposeAsync().ConfigureAwait(false);
        }
        RuntimesChanged.Publish();
    }

    /// <summary>应用设备配置及全局路径冲突状态；单设备失败时继续同步其他设备。</summary>
    private async Task ApplySettingsAsync(DeviceRuntime runtime, IProjectTreeViewModel device,
        IReadOnlySet<string> duplicatePaths, IReadOnlyDictionary<string, string> versions, CancellationToken stopping)
    {
        try { await runtime.RefreshSettingsAsync(device, duplicatePaths, versions, stopping).ConfigureAwait(false); }
        catch (Exception ex) { _logger.Push($"[Error] 设备配置更新失败 {runtime.DeviceName}: {ex.Message}"); }
    }

    /// <summary>按唯一标识查找设备运行时。</summary>
    /// <param name="guid">设备采集插件配置的唯一标识。</param>
    /// <returns>找到的运行时；不存在时返回 <see langword="null"/>。</returns>
    public DeviceRuntime? Get(string guid) => _runtimes.TryGetValue(guid, out var rt) ? rt : null;

    /// <summary>
    /// 停止使用指定插件的运行设备并返回列表（插件更新/移除前调用，恢复采集用）。
    /// 对齐 WPF UploadPluginAsync / PrivateRemovalPlugin 的停设备语义：
    /// 设备插件类型是插件类名（如 SiemensOperate），插件包名是目录名（如 Snet.Siemens），
    /// 二者不一致，必须经 PluginList 的 Name → 包目录名 映射关联（等价 WPF libPath == DaqPluginPath 判定）。
    /// MQ 插件按本机的地址转发绑定匹配，仅暂停使用目标插件包的设备。
    /// </summary>
    /// <param name="type">插件类型</param>
    /// <param name="packageName">插件包名（lib/{type}/{包名} 目录名，如 Snet.Siemens）</param>
    public async Task<List<DeviceRuntime>> StopDevicesUsingPluginAsync(Snet.Model.@enum.PluginType type, string packageName)
    {
        var stopped = new List<DeviceRuntime>();
        if (string.IsNullOrWhiteSpace(packageName)) return stopped;
        var names = PluginCatalog.Load(forUpdate: true).Where(plugin => plugin.Type == type
            && !string.IsNullOrWhiteSpace(plugin.PluginDetails?.Path)
            && Path.GetFileName(Path.TrimEndingDirectorySeparator(plugin.PluginDetails!.Path))
                .Equals(packageName, StringComparison.OrdinalIgnoreCase))
            .Select(plugin => plugin.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(packageName);
        foreach (var runtime in Runtimes)
        {
            if (!runtime.UsesPlugin(type, names)) continue;
            var wasRunning = runtime.IsRun;
            // 即使采集已停止，也关闭可能独立打开的 WebApi/驱动；仅恢复原来运行的设备。
            await runtime.StopAsync();
            if (wasRunning) stopped.Add(runtime);
        }
        return stopped;
    }

    /// <summary>按两端共用的采集插件类型及版本规则建立索引，每轮项目同步仅加载清单一次。</summary>
    internal static IReadOnlyDictionary<string, string> LoadPluginVersions()
        => PluginHandlerCore.CreateDaqVersionIndex(PluginCatalog.Load());

    /// <summary>等待配置同步完成并依次停止全部设备。</summary>
    public async Task StopAllAsync()
    {
        Task pendingSync;
        CancellationTokenSource? stopping = null;
        lock (_syncLock)
        {
            pendingSync = _pendingSync;
            if (!_disposed && !pendingSync.IsCompleted)
            {
                stopping = _syncStopping;
                _syncStopping = new();
            }
        }
        // 只取消已经入队的热切换等待。插件释放仍由原设备操作门串行执行。
        try
        {
            if (stopping is not null) await stopping.CancelAsync().ConfigureAwait(false);
            await pendingSync.ConfigureAwait(false);
        }
        finally { stopping?.Dispose(); }

        foreach (var rt in _runtimes.Values)
            await rt.StopAsync().ConfigureAwait(false);
    }

    /// <summary>响应全局配置变化；使用可退订的命名回调，避免管理器释放后重新创建设备。</summary>
    private void OnEntityChanged(AppStateService.ChangeKind kind)
    {
        if (kind != AppStateService.ChangeKind.PluginStatus) SyncFromProjects(_appState);
    }

    /// <summary>只在新的 UA 实例发布后触发设备注入，避免每次 MQTT 操作或编辑配置扫描所有设备。</summary>
    private void OnServerStateChanged()
    {
        var current = _appState.UaService;
        if (ReferenceEquals(Interlocked.Exchange(ref _observedUaService, current), current) || current is null) return;
        foreach (var runtime in _runtimes.Values) runtime.TriggerUaForwarding();
    }

    /// <summary>进入不可恢复的释放状态，退订配置事件；重复调用等待同一清理任务。</summary>
    public ValueTask DisposeAsync()
    {
        lock (_syncLock)
        {
            _disposed = true;
            _appState.EntityChanged -= OnEntityChanged;
            _appState.ServerStateChanged -= OnServerStateChanged;
            return new ValueTask(_disposeTask ??= DisposeCoreAsync(_pendingSync));
        }
    }

    /// <summary>等待已排队的配置同步结束后释放所有设备；单个设备失败仍继续清理其他设备。</summary>
    /// <param name="pending">进入终态之前最后一次配置同步任务。</param>
    private async Task DisposeCoreAsync(Task pending)
    {
        await Task.Yield();
        try
        {
            await _syncStopping.CancelAsync().ConfigureAwait(false);
            await pending.ConfigureAwait(false);
        }
        catch (Exception ex) { _logger.Push($"[Error] 设备同步停止失败: {ex.Message}"); }
        finally { _syncStopping.Dispose(); }
        foreach (var runtime in _runtimes.Values)
        {
            try { await runtime.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.Push($"[Error] 设备释放失败 {runtime.DeviceName}: {ex.Message}"); }
        }
        lock (_displayLock)
        {
            _runtimes.Clear();
            _displayStates.Clear();
            _runtimeSnapshot = null;
        }
        RuntimesChanged.Publish();
    }

    #endregion
}
