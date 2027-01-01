using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.Core.services;
using Snet.Model.data;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using Snet.Utility;
using System.Security.Cryptography;
using System.Text;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// Daq 宿主服务：进程生命周期编排（对齐 WPF App.xaml.cs Init + ConsoleModel 的服务启动）。
/// 启动：加载配置 → 启动 UA/MQTT 服务端（先于插件加载，服务端不依赖插件程序集，避免插件加载耗时/失败阻塞）→ InitPlugin 加载插件程序集 → 同步设备；停止：逆序释放。
/// </summary>
public class DaqHostedService : BackgroundService
{
    /// <summary>宿主停止为终态，初始化与控制台按钮不得在清理后重新创建服务。</summary>
    private int _stopping;
    /// <summary>关联后台生命周期与各电路请求，宿主退出时一并取消等待或尚未发布的驱动。</summary>
    private CancellationToken _hostToken;
    /// <summary>全局服务操作门，串行化配置提交、启停、插件替换及退出清理。</summary>
    private readonly SemaphoreSlim _serverGate = new(1, 1);
    private readonly AppStateService _appState;
    private readonly DeviceRuntimeManager _runtimeManager;
    private readonly MonitorSampler _sampler;
    private readonly LoggerBuffer _loggerBuffer;
    private readonly ILogger<DaqHostedService> _logger;

    #region 字段与构造
    /// <summary>创建负责加载配置并管理采集服务生命周期的后台服务。</summary>
    /// <param name="appState">应用配置与运行状态。</param>
    /// <param name="runtimeManager">设备运行时管理器。</param>
    /// <param name="sampler">系统监控采样器。</param>
    /// <param name="loggerBuffer">应用内日志缓冲区。</param>
    /// <param name="logger">宿主日志记录器。</param>
    public DaqHostedService(
            AppStateService appState,
            DeviceRuntimeManager runtimeManager,
            MonitorSampler sampler,
            LoggerBuffer loggerBuffer,
            ILogger<DaqHostedService> logger)
    {
        _appState = appState;
        _runtimeManager = runtimeManager;
        _sampler = sampler;
        _loggerBuffer = loggerBuffer;
        _logger = logger;
        _sampler.Sample += OnServiceSample;
    }

    #endregion

    #region 生命周期
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _hostToken = stoppingToken;
        _logger.LogInformation("DaqHostedService 启动");
        try
        {
            await _appState.LoadAllAsync();
            stoppingToken.ThrowIfCancellationRequested();
            // 服务端先于插件加载初始化：UA/MQTT 服务端只依赖配置与地址数据（LoadAllAsync 已就绪），
            // 不依赖插件程序集。提前就位避免插件加载耗时/失败阻塞服务端；
            // 软启设备在 SyncFromProjects 后立即采集时服务端已可接收数据（对齐 WPF 服务端先行语义）
            await InitServerServicesAsync();
            stoppingToken.ThrowIfCancellationRequested();
            InitPlugins();
            stoppingToken.ThrowIfCancellationRequested();
            await _runtimeManager.SyncFromProjectsAsync(_appState);
            stoppingToken.ThrowIfCancellationRequested();
            _sampler.Start();
            _loggerBuffer.PushLocalized("[Info] Daq 宿主启动完成，设备 {0} 台", argument: _runtimeManager.Count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Daq 宿主初始化失败");
            _loggerBuffer.PushLocalized("[Error] Daq 宿主初始化失败: {0}", argument: ex.Message);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    #endregion

    #region 插件加载
    /// <summary>按 PluginList.json 逐个 InitPlugin 加载插件程序集（对齐 WPF Init 流程）</summary>
    private void InitPlugins()
    {
        List<PluginListModel> plugins;
        try
        {
            plugins = PluginCatalog.Load(forUpdate: true);
        }
        catch (Exception ex)
        {
            // 清单损坏时保留现场，仅跳过本轮装载。监控采样与配置管理仍需可用。
            _logger.LogError(ex, "插件清单读取失败");
            _loggerBuffer.PushLocalized("插件清单读取失败", "[Error] ");
            return;
        }
        foreach (var item in plugins)
        {
            try
            {
                var path = item.PluginDetails.Path;
                if (!PluginDirectory.IsPackage(WebPaths.FilePath, item.Type, path))
                    throw new InvalidDataException("插件路径不合法");
                var iName = string.Format("Snet.Model.interface.I{0}", item.Type);
                PluginHandlerCore.PluginOperate.InitPlugin(path, iName);
                _logger.LogInformation("插件加载成功: {Name} {Version}", item.Name, item.Version);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "插件加载失败: {Name}", item.Name);
            }
        }
    }

    /// <summary>宿主和监控采样器由容器分别管理，解除订阅后再释放后台任务。</summary>
    public override void Dispose()
    {
        _sampler.Sample -= OnServiceSample;
        base.Dispose();
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _stopping, 1);
        _logger.LogInformation("DaqHostedService 停止");
        // 先取消并等待初始化/主循环，防止清理后初始化继续启动服务或设备。
        await base.StopAsync(cancellationToken);
        // 进程停止时逆序释放：先停采集，再关服务端
        await _runtimeManager.DisposeAsync();
        await _appState.FlushPendingChangesAsync();
        await StopServerServicesAsync();
        await _sampler.DisposeAsync();
    }

    #endregion

    #region 服务配置与并发控制
    /// <summary>MQTT 服务端的运行状态和待生效配置，驱动实例由宿主发布到全局状态服务。</summary>
    public BuiltInServiceState MqttServer { get; } = new(true);

    /// <summary>OPC UA 服务端的监听端口、待生效配置、最近状态和故障原因。</summary>
    public BuiltInServiceState UaServer { get; } = new(false);

    /// <summary>复用桌面端的有界历史及最近事件索引。多用户按电路的当前语言渲染同一份记录。</summary>
    public TrayNoticeTracker ServiceNotices { get; } = new();

    /// <summary>停止后不再接收配置写入或启动请求，已有服务仍允许走正常清理流程。</summary>
    private bool IsStopping() => Volatile.Read(ref _stopping) != 0;

    /// <summary>根据编辑器选择的协议定位唯一配置文件，不接受浏览器传入的路径。</summary>
    private static string ServerPath(bool mqtt) => mqtt ? WebPaths.MqttServerConfigPath : WebPaths.UaServerConfigPath;

    /// <summary>读取独立的编辑副本。用户输入期间不持有操作门，确认时再校验打开时的文件版本。</summary>
    /// <param name="mqtt">为真时编辑 MQTT，否则编辑 OPC UA。</param>
    /// <param name="token">当前电路取消或页面释放时停止等待。</param>
    /// <param name="start">本次读取为启动或重试做准备。仅读取配置时不改变运行结果。</param>
    /// <returns>配置对象、原始内容的版本标记和失败提示键。首次配置的版本为 null。</returns>
    public async Task<(object? Settings, string? Original, string? Error)> ReadServerSettingsAsync(
        bool mqtt, CancellationToken token = default, bool start = false)
    {
        var state = mqtt ? MqttServer : UaServer;
        try
        {
            await _serverGate.WaitAsync(token);
            try
            {
                if (IsStopping()) return (null, null, "服务已停止");
                if (start && state.Running == true) return (null, null, "服务已启动");
                var result = await ReadSettingsCoreAsync(state, mqtt, interactive: true, start, token);
                if (result.Error == null) ServiceNotices.RecordService(state.Id, state.Name, "修改服务配置");
                return result;
            }
            finally
            {
                _serverGate.Release();
                _appState.NotifyServerStateChanged();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return (null, null, "已取消操作");
        }
    }

    /// <summary>仅文件或目录确实不存在时允许首次配置。权限、锁定和其他 I/O 错误必须交给上层报告。</summary>
    private static async Task<string?> ReadConfigurationAsync(bool mqtt, CancellationToken token)
    {
        try { return await File.ReadAllTextAsync(ServerPath(mqtt), token); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>编辑器只保留用于冲突检测的版本，避免在长生命周期电路内重复保存整份含凭据的配置原文。</summary>
    private static string? ConfigurationVersion(string? json) => json == null
        ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>持有服务操作门时加载。启动必须有已保存配置，只有用户打开编辑器时才提供初始值。</summary>
    private async Task<(object? Settings, string? Original, string? Error)> ReadSettingsCoreAsync(
        BuiltInServiceState state, bool mqtt, bool interactive, bool start, CancellationToken token)
    {
        string? json = null;
        try
        {
            json = await ReadConfigurationAsync(mqtt, token);
            if (json == null)
            {
                state.SetConfiguration(false, null);
                ServiceNotices.RecordService(state.Id, state.Name, "未找到服务配置");
                if (!interactive) return (null, null, "未找到服务配置");
            }
            var settings = BuiltInServiceSettings.Read(mqtt, json);
            if (!interactive) BuiltInServiceSettings.Validate(settings);
            if (json != null) state.SetConfiguration(true, BuiltInServiceSettings.Port(settings));
            return (settings, interactive ? ConfigurationVersion(json) : null, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var key = json == null ? "服务配置读取失败" : mqtt ? "MQTT 配置无效" : "OPC UA 配置无效";
            if (json != null) state.SetConfiguration(true, null);
            if (start) state.SetRunning(false, key);
            ReportResult(state, key, failed: true, ex);
            return (null, null, key);
        }
    }

    /// <summary>按确认时的参数保存。运行中的服务仅更新下次启动配置，不打断已连接的客户端。</summary>
    /// <param name="mqtt">配置所属的协议。</param>
    /// <param name="settings">本次确认的驱动参数，不能为空或跨协议使用。</param>
    /// <param name="original">打开编辑器时取得的文件版本，用于阻止其他电路的新配置被覆盖。</param>
    /// <param name="start">为真时，成功保存后使用同一份配置启动服务。</param>
    /// <param name="token">请求取消令牌。原子替换完成后保留已提交的配置。</param>
    /// <returns>执行结果及由当前电路翻译的资源键。</returns>
    public Task<(bool Ok, string Message)> SaveServerSettingsAsync(bool mqtt, object settings,
        string? original, bool start, CancellationToken token = default) =>
        RunServerCommandAsync(mqtt, async (state, cancellation) =>
        {
            if (start && state.Running == true) return (false, "服务已启动");
            string key = "参数校验失败";
            object confirmed;
            try
            {
                if (mqtt ? settings is not MqttServiceData.Basics : settings is not OpcUaServiceData.Basics)
                    throw new InvalidDataException();

                // 表单保存后仍可能被后续输入修改。以实际写入的快照启动，驱动不持有电路中的可变对象。
                var json = settings.ToJson(true);
                confirmed = BuiltInServiceSettings.Read(mqtt, json);
                BuiltInServiceSettings.Validate(confirmed);
                key = "服务配置读取失败";
                var current = await ReadConfigurationAsync(mqtt, cancellation);
                if (ConfigurationVersion(current) != original)
                    return ReportResult(state, "服务配置已变更，请重新打开后再保存。", failed: true);

                key = "服务配置保存失败";
                if (current != json)
                    await ProjectHandlerCore.WriteToFileAsync(ServerPath(mqtt), json, cancellation);
                state.SetConfiguration(true, BuiltInServiceSettings.Port(confirmed));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // 保存并启动失败才切换为故障。普通编辑失败保持实际运行状态，也不能发布尚未写盘的端口。
                if (start) state.SetRunning(false, key);
                return ReportResult(state, key, failed: true, ex);
            }

            if (!start)
                return ReportResult(state, state.Running == true ? "保存的配置将在下次启动时生效。" : "服务配置已保存");
            ServiceNotices.RecordService(state.Id, state.Name, "服务配置已保存");
            return await StartConfiguredAsync(state, confirmed, cancellation);
        }, token);

    /// <summary>串行化编辑提交、后台恢复和单项启停。退出或电路取消时释放门，正在清理的服务不能半途放弃释放。</summary>
    private async Task<(bool Ok, string Message)> RunServerCommandAsync(bool mqtt,
        Func<BuiltInServiceState, CancellationToken, Task<(bool Ok, string Message)>> command,
        CancellationToken token = default)
    {
        var state = mqtt ? MqttServer : UaServer;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _hostToken);
        try
        {
            await _serverGate.WaitAsync(linked.Token);
            try
            {
                if (IsStopping()) return (false, "服务已停止");
                return await RunLockedAsync(state, () => command(state, linked.Token));
            }
            finally { _serverGate.Release(); }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            ServiceNotices.RecordService(state.Id, state.Name, "已取消操作");
            return (false, "已取消操作");
        }
    }

    /// <summary>持门期间同步忙碌和最终状态。使用同一入口覆盖单项操作、插件更新暂停和宿主退出。</summary>
    private async Task<(bool Ok, string Message)> RunLockedAsync(
        BuiltInServiceState state, Func<Task<(bool Ok, string Message)>> command)
    {
        if (!state.TryBegin()) return (false, "正在处理");
        try
        {
            _appState.NotifyServerStateChanged();
            return await command();
        }
        finally
        {
            state.End();
            _appState.NotifyServerStateChanged();
        }
    }

    #endregion

    #region 服务端启动与停止
    /// <summary>按桌面端顺序尝试读取并启动已有的 UA、MQTT 配置。单项失败不影响另一服务或采集设备初始化。</summary>
    public async Task InitServerServicesAsync()
    {
        await StartServerAsync("ua");
        await StartServerAsync("mqtt");
    }

    /// <summary>宿主启动及插件替换后恢复。只能使用已经确认的配置，缺失或损坏时保留现场。</summary>
    /// <param name="kind">服务标识 mqtt 或 ua。</param>
    public Task<(bool Ok, string Message)> StartServerAsync(string kind)
    {
        if (kind is not ("mqtt" or "ua")) return Task.FromResult((false, "未知服务"));
        return RunServerCommandAsync(kind == "mqtt", async (state, token) =>
        {
            if (state.Running == true) return (false, "服务已启动");
            var result = await ReadSettingsCoreAsync(state, kind == "mqtt", interactive: false, start: true, token);
            if (result.Settings == null) return (false, result.Error!);
            return await StartConfiguredAsync(state, result.Settings, token);
        });
    }

    /// <summary>仅成功且未取消的实例可发布给采集线程。驱动未启动成功时由共享生命周期逻辑负责退订与释放。</summary>
    private async Task<(bool Ok, string Message)> StartConfiguredAsync(
        BuiltInServiceState state, object settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ServiceNotices.RecordService(state.Id, state.Name, "服务启动");
        string? error;
        try
        {
            if (settings is MqttServiceData.Basics mqtt)
            {
                var service = MqttServiceOperate.Instance(mqtt);
                service.OnInfoEventAsync += MqttService_OnInfoEventAsync;
                error = await BuiltInServiceLifecycle.StartAsync(service, state,
                    () => service.OnInfoEventAsync -= MqttService_OnInfoEventAsync, IsStopping, token);
                if (error == null) _appState.MqttService = service;
            }
            else
            {
                var service = OpcUaServiceOperate.Instance((OpcUaServiceData.Basics)settings);
                service.OnInfoEventAsync += UaService_OnInfoEventAsync;
                error = await BuiltInServiceLifecycle.StartAsync(service, state,
                    () => service.OnInfoEventAsync -= UaService_OnInfoEventAsync, IsStopping, token);
                if (error == null) _appState.UaService = service;
            }
        }
        catch (Exception ex)
        {
            error = state.StartError(ex.Message);
            state.SetRunning(false, error);
            return ReportResult(state, error, failed: true, ex);
        }
        if (error == "已取消操作")
        {
            ServiceNotices.RecordService(state.Id, state.Name, error);
            return (false, error);
        }
        state.SetRunning(error == null, error);
        return ReportResult(state, error ?? (state == MqttServer ? "MQTT 服务启动成功" : "OPC UA 服务启动成功"),
            failed: error != null);
    }

    /// <summary>停止用户选定的内置服务。等待操作门时可以取消，撤销实例后必须完成停止与释放。</summary>
    /// <param name="kind">服务标识 mqtt 或 ua。</param>
    /// <param name="token">等待期间的取消令牌。</param>
    /// <param name="startedAt">确认窗口打开时的启动时间。取得操作门后若实例已更换，拒绝关闭新实例。</param>
    public Task<(bool Ok, string Message)> StopServerAsync(string kind, CancellationToken token = default,
        DateTime? startedAt = null) =>
        kind is "mqtt" or "ua"
            ? RunServerCommandAsync(kind == "mqtt", (state, _) =>
                startedAt.HasValue && startedAt != state.ChangedAt
                    ? Task.FromResult((false, "服务已重新启动，请重新确认停止操作。"))
                    : StopServerCoreAsync(state), token)
            : Task.FromResult((false, "未知服务"));

    /// <summary>插件替换前，在同一操作门内捕获并停止现有服务。只恢复本次实际暂停的服务。</summary>
    public async Task<string[]> SuspendServerServicesAsync()
    {
        await _serverGate.WaitAsync();
        try
        {
            var running = new List<string>(2);
            if (_appState.MqttService != null)
            {
                running.Add("mqtt");
                await RunLockedAsync(MqttServer, () => StopServerCoreAsync(MqttServer));
            }
            if (_appState.UaService != null)
            {
                running.Add("ua");
                await RunLockedAsync(UaServer, () => StopServerCoreAsync(UaServer));
            }
            return running.ToArray();
        }
        finally { _serverGate.Release(); }
    }

    /// <summary>宿主退出时同样按顺序关闭所有服务，不再执行恢复。</summary>
    public async Task StopServerServicesAsync() => await SuspendServerServicesAsync();

    /// <summary>先撤销全局引用并退订事件，再停止及释放。停止失败保留故障原因，不让无效实例继续被使用。</summary>
    private async Task<(bool Ok, string Message)> StopServerCoreAsync(BuiltInServiceState state)
    {
        bool mqtt = state == MqttServer;
        Snet.Model.@interface.IOff? service = mqtt ? _appState.MqttService : _appState.UaService;
        if (service == null) return (false, "服务未启动");
        if (service is MqttServiceOperate mq)
        {
            _appState.MqttService = null;
            mq.OnInfoEventAsync -= MqttService_OnInfoEventAsync;
        }
        else if (service is OpcUaServiceOperate ua)
        {
            _appState.UaService = null;
            ua.OnInfoEventAsync -= UaService_OnInfoEventAsync;
        }
        ServiceNotices.RecordService(state.Id, state.Name, "服务停止");
        bool stopped;
        Exception? failure = null;
        try { stopped = await BuiltInServiceLifecycle.StopAsync(service); }
        catch (Exception ex)
        {
            stopped = false;
            failure = ex;
        }
        state.SetRunning(stopped ? null : false, "服务端停止失败");
        return ReportResult(state, stopped ? (mqtt ? "MQTT 服务已停止" : "OPC UA 服务已停止") : "服务端停止失败",
            failed: !stopped, failure);
    }

    #endregion

    #region 运行记录
    /// <summary>这里只追踪两个服务，固定使用空设备快照，不遍历运行时、项目树或点位。</summary>
    private static readonly TraySnapshot NoDevices = new();

    /// <summary>复用已有的一秒采样节拍。即使所有浏览器都已关闭，故障和恢复时间仍由唯一宿主连续跟踪。</summary>
    private void OnServiceSample(MonitorSampler.MonitorSample sample)
    {
        if (IsStopping()) return;
        SampleServiceHealth(DateTimeOffset.Now);
        // 设备墙沿用同一节拍补齐静默设备的累计时间；没有在线控制台时跳过设备采样。
        _runtimeManager.SampleDevices();
    }

    /// <summary>沿用托盘持续异常和恢复的确认窗口。主动停止传入 null，撤销故障而不生成恢复记录。</summary>
    /// <param name="now">当前采样时间，用于确定持续时长。Web 只记录历史，不发送系统通知。</param>
    private void SampleServiceHealth(DateTimeOffset now) =>
        ServiceNotices.Sample(NoDevices, MqttServer.Running, UaServer.Running, static _ => false, now);

    /// <summary>服务记录保留资源键，控制台根据浏览器语言显示。失败只记录异常类型，不泄露配置、证书或目录。</summary>
    private (bool Ok, string Message) ReportResult(
        BuiltInServiceState state, string key, bool failed = false, Exception? exception = null)
    {
        ServiceNotices.RecordService(state.Id, state.Name, key, failed);
        if (exception != null)
            _logger.LogError("[{Service}] {Reason} ({Type})", state.Name, key, exception.GetType().Name);
        _loggerBuffer.PushLocalized(key, $"[{(failed ? "Error" : "Info")}] [{state.Name}] ");
        return (!failed, key);
    }

    /// <summary>客户端连接或认证事件不代表整个 MQTT 服务异常。</summary>
    private Task MqttService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
        RecordDriverEventAsync(MqttServer, "MqttService", e);

    /// <summary>UA 桥接读写错误仅进入服务日志，不改变监听状态。</summary>
    private Task UaService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
        RecordDriverEventAsync(UaServer, "OpcUaService", e);

    /// <summary>两处日志共用一次序列化，服务详情按有界索引读取，不因每个驱动事件重新遍历采集设备。</summary>
    private Task RecordDriverEventAsync(BuiltInServiceState state, string source, EventInfoResult e)
    {
        var json = e.ToJson(true);
        ServiceNotices.RecordLog(state.Id, state.Name, $"[{source}] {json}", isError: !e.Status);
        _loggerBuffer.Push(ConsoleLogFormatter.Service(source, e.Status, json));
        return Task.CompletedTask;
    }

    #endregion
}
