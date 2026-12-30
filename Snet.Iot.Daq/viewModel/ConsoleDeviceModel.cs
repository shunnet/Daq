using CommunityToolkit.Mvvm.Input;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.data;
using Snet.Log;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Opc.ua.service;
using Snet.Utility;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Channels;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 控制台设备视图模型，负责单个采集设备的运行控制、数据读写、字节处理、OPC UA 专用实例注入以及 MQ 消息转发。
    /// </summary>
    public class ConsoleDeviceModel : BindNotify, IDisposable, IAsyncDisposable
    {
        #region 构造函数
        /// <summary>
        /// 无参构造函数
        /// </summary>
        public ConsoleDeviceModel() : this(ResolvePluginVersion, static () => GlobalConfigModel.uaService) { }

        /// <summary>由宿主提供版本和当前 UA 服务的查询入口，设备本身不持有服务端实例。</summary>
        /// <param name="resolveVersion">按插件名查询当前版本。</param>
        /// <param name="getUaService">每次注册或撤销时获取当前服务，未启用时返回空。</param>
        internal ConsoleDeviceModel(Func<string, string> resolveVersion, Func<OpcUaServiceOperate?> getUaService)
        {
            _resolveVersion = resolveVersion;
            _getUaService = getUaService;
            StartPolling(runtime);
            Snet.Core.handler.LanguageHandler.OnLanguageEventAsync += LanguageHandler_OnLanguageEventAsync;
        }
        #endregion

        #region 属性

        /// <summary>读取当前插件版本的宿主入口。</summary>
        private readonly Func<string, string> _resolveVersion;
        /// <summary>动态查询服务端，避免复用停止前的 UA 服务实例。</summary>
        private readonly Func<OpcUaServiceOperate?> _getUaService;

        /// <summary>
        /// 字节处理
        /// </summary>
        private BytesHandler? bytesHandler;

        /// <summary>
        /// 外部回调需要显示的消息
        /// </summary>
        private Func<string, Task>? ShowAsync;

        /// <summary>
        /// 外部回调需要显示的结果消息
        /// </summary>
        private Func<PluginConfigModel, BaseModel, Task>? ResultAsync;

        /// <summary>
        /// 采集驱动
        /// </summary>
        private DqaHandler? daqHandler;

        /// <summary>
        /// 消息处理
        /// </summary>
        private ConcurrentDictionary<string, MqHandler> mqHandlers = new();

        /// <summary>
        /// 字节处理模型缓存<br/>
        /// 值保存参数来源与解析结果，来源变化(配置更新/组包移除)时自动重新解析或清除
        /// </summary>
        private ConcurrentDictionary<string, (object Source, List<BytesModel> Models)> bytesModels = new();

        /// <summary>
        /// 字节模型解析失败的地址集合<br/>
        /// 避免每个数据事件对同一地址重复提示
        /// </summary>
        private readonly ConcurrentDictionary<string, byte> _failedBytesModels = new();

        /// <summary>
        /// 运行时间记录
        /// </summary>
        private RuntimeSecondsRecorderHandler runtime = new();

        /// <summary>运行配置快照签名，避免其他设备编辑或无关 UI 刷新导致重复停止和订阅。</summary>
        private string settingsSignature = string.Empty;
        /// <summary>当前配置中的项目和设备名称快照，由 UA 注册任务复用。</summary>
        private string[] _forwardingPath = [];
        /// <summary>当前设备的 MQ 消息 SN 前缀，配置更新时重新计算。</summary>
        private string _mqSnPrefix = string.Empty;
        /// <summary>路径与其他设备重合时停止转发，采集和 WebApi 仍由原逻辑管理。</summary>
        private bool _forwardingBlocked;
        /// <summary>仅在配置切换时替换整张图，保证打开的弹窗始终读取当前设备。</summary>
        private volatile CommunicationGraph _graph = null!;
        /// <summary>同步发布运行标记、图谱与层级。仅覆盖内存快照，不持锁等待启停、驱动 I/O 或遍历点表。</summary>
        private readonly Lock _snapshotGate = new();

        /// <summary>按需取得当前设备的图谱快照，避免将驱动配置和采集值发送到界面。</summary>
        internal object GraphSnapshot() => _graph.Snapshot(IsRun, mqHandlers, CollectTime);

        /// <summary>复用控制台的项目层级、采集计数和转发处理器，托盘刷新不发起网络访问。</summary>
        /// <returns>本次采样的设备状态和每个绑定目标的独立累计计数。</returns>
        internal TrayDevice TraySnapshot()
        {
            lock (_snapshotGate)
            {
                // 直接读取线程安全的运行计时器，后台采样无需访问界面属性或调度器。
                return _graph.TraySnapshot(IsRun, mqHandlers, (int)runtime.TotalSeconds, _forwardingPath);
            }
        }

        /// <summary>取得与设备卡片、配置变更共用的操作门后复核状态，跳过确认期间停采、恢复或移除的设备。</summary>
        /// <param name="operation">用户确认的采集动作。</param>
        /// <returns>是否在门内接受并执行。启动失败仍由原有流程清理并上报，调用方按最终运行状态统计结果。</returns>
        internal async Task<bool> TryTrayOperationAsync(TrayOperation operation)
        {
            var accepted = false;
            await RunDeviceOperationAsync(async () =>
            {
                lock (disposalLock)
                    if (disposalTask is not null) return;
                if (_graph is null || !TraySelection.CanExecute(TraySnapshot(), operation)) return;
                accepted = true;
                await (operation switch
                {
                    TrayOperation.Start => CollectCoreAsync(),
                    TrayOperation.Stop => StopCoreAsync(),
                    TrayOperation.Retry => RetryCoreAsync(),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                });
            });
            return accepted;
        }

        /// <summary>图谱的初始选中键，配置重命名后仍能定位原设备。</summary>
        internal string GraphId => _graph.Id;

        /// <summary>OPC UA 后台注册任务的占位标志（0 空闲 / 1 进行中），保证同一设备同一时刻只有一个注册流程。</summary>
        private int _uaBusy;
        /// <summary>最近一次后台注册任务；停止设备时要等它结束，才能确定该对象是否已注册、需要取消注册。</summary>
        private Task _uaTask = Task.CompletedTask;
        /// <summary>停止设备时等待 OPC UA 注册/取消注册完成的上限；服务端正在启动或停止时这些操作要排队等生命周期门。</summary>
        private static readonly TimeSpan UaStopTimeout = TimeSpan.FromSeconds(15);
        /// <summary>设备模型生命周期内的取消源，释放时取消尚未完成的后台注册（不持有计时器，无需额外释放）。</summary>
        private readonly CancellationTokenSource _uaLifetime = new();

        /// <summary>
        /// 地址索引缓存（单线程路径，每次重建）
        /// </summary>
        private readonly ConcurrentDictionary<string, IAddressModel> _addressIndex = new();

        /// <summary>
        /// MQ 配置映射缓存（单线程路径，每次重建）
        /// </summary>
        private readonly ConcurrentDictionary<string, List<PluginConfigModel>> _mqPluginMap = new();




        /// <summary>
        /// 数据通道容量上限<br/>
        /// 原为 ushort.MaxValue(65535)，消费端变慢时每条事件携带整包地址数据，积压可达数百 MB。<br/>
        /// 1024 已能满足正常采集吞吐，超出时由 Wait 模式提供背压。
        /// </summary>
        private const int ChannelCapacity = 1024;

        /// <summary>
        /// 通道配置，延迟创建
        /// </summary>
        private BoundedChannelOptions channel => p_Channel ??= new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        };
        private BoundedChannelOptions? p_Channel;

        /// <summary>
        /// 数据事件通道
        /// </summary>
        private Channel<EventDataResult>? DataSyncChannel;
        private Task? _dataConsumerTask;

        /// <summary>
        /// 全局消息取消通知
        /// </summary>
        private CancellationTokenSource? TokenSource;

        /// <summary>
        /// 是否正在运行采集
        /// </summary>
        public bool IsRun = false;

        /// <summary>
        /// 采集配置
        /// </summary>
        private PluginConfigModel DaqData
        {
            get => GetProperty(() => DaqData);
            set => SetProperty(() => DaqData, value);
        }

        /// <summary>
        /// 采集插件路径
        /// </summary>
        public string DaqPluginPath { get; set; } = string.Empty;

        /// <summary>
        /// 消息插件路径
        /// </summary>
        public List<string> MqPluginPath { get; set; } = [];

        /// <summary>
        /// 地址数量
        /// </summary>
        public int AddressCount
        {
            get => GetProperty(() => AddressCount);
            set => SetProperty(() => AddressCount, value);
        }

        /// <summary>
        /// 地址数据
        /// </summary>
        private ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> AddressDatas
        {
            get => GetProperty(() => AddressDatas);
            set => SetProperty(() => AddressDatas, value);
        }

        /// <summary>
        /// 项目信息
        /// </summary>
        private IProjectTreeViewModel Project
        {
            get => GetProperty(() => Project);
            set => SetProperty(() => Project, value);
        }

        /// <summary>
        /// 设备指示灯是否闪烁
        /// </summary>
        public bool DeviceStatusFlashing
        {
            get => GetProperty(() => DeviceStatusFlashing);
            set => SetProperty(() => DeviceStatusFlashing, value);
        }

        /// <summary>
        /// 设备状态常亮 绿色代表正常
        /// </summary>
        public bool DeviceStatusChangLiang
        {
            get => GetProperty(() => DeviceStatusChangLiang);
            set => SetProperty(() => DeviceStatusChangLiang, value);
        }

        /// <summary>
        /// 设备名称
        /// </summary>
        public string DeviceName
        {
            get => GetProperty(() => DeviceName);
            set => SetProperty(() => DeviceName, value);
        }

        /// <summary>
        /// 设备类型
        /// </summary>
        public string DeviceType
        {
            get => GetProperty(() => DeviceType);
            set => SetProperty(() => DeviceType, value);
        }

        /// <summary>
        /// 底层插件包版本（热更新后一目了然）
        /// </summary>
        public string DeviceVersion
        {
            get => GetProperty(() => DeviceVersion);
            set => SetProperty(() => DeviceVersion, value);
        }

        /// <summary>
        /// 设备层级
        /// </summary>
        public string DeviceHierarchy
        {
            get => GetProperty(() => DeviceHierarchy);
            set => SetProperty(() => DeviceHierarchy, value);
        }
        /// <summary>
        /// 设备层级（完整路径）
        /// </summary>
        public string DeviceHierarchyToolTip
        {
            get => GetProperty(() => DeviceHierarchyToolTip);
            set => SetProperty(() => DeviceHierarchyToolTip, value);
        }


        /// <summary>
        /// 采集时间
        /// </summary>
        public int CollectTime
        {
            get => GetProperty(() => CollectTime);
            set => SetProperty(() => CollectTime, value);
        }

        /// <summary>
        /// 采集状态
        /// </summary>
        public string CollectStatus
        {
            get => collectStatus;
            set => SetProperty(ref collectStatus, value);
        }
        private string collectStatus = App.Translate("未知");

        /// <summary>
        /// 更新时间
        /// </summary>
        public DateTime UpdateTime
        {
            get => GetProperty(() => UpdateTime);
            set => SetProperty(() => UpdateTime, value);
        }

        /// <summary>
        /// LED 颜色
        /// </summary>
        public System.Windows.Media.Color LedColor
        {
            get => ledColor;
            set => SetProperty(ref ledColor, value);
        }
        private System.Windows.Media.Color ledColor = System.Windows.Media.Colors.Green;
        #endregion

        #region 事件
        /// <summary>
        /// 信息事件
        /// </summary>
        private async Task DqaHandler_OnInfoEventAsync(object? sender, EventInfoResult e)
        {
            if (disposed || sender is string id && id != DaqData.Guid) return;
            _graph.RecordInfo(e);
            await RefreshCollectionStatusAsync();
            await ResultMsgAsync(DaqData, new ResultModel(e.Status, e.Message) { Time = e.Time });
        }

        /// <summary>
        /// 数据事件
        /// </summary>
        private async Task DqaHandler_OnDataEventAsync(object? sender, EventDataResult e)
        {
            var channel = DataSyncChannel;
            var source = TokenSource;
            if (channel is null || source is null || sender is string id && id != DaqData.Guid) return;
            if (e.Status) _graph.RecordBatch();

            try { await channel.Writer.WriteAsync(e, source.Token); }
            catch (ObjectDisposedException) when (!ReferenceEquals(source, TokenSource)) { /* 停止已释放这次事件所属的取消源。 */ }
            catch (OperationCanceledException) { /* 停止时取消入队，驱动事件正常结束。 */ }
            catch (ChannelClosedException) { /* 停止时通道完成，不将其报告为驱动故障。 */ }
        }

        #endregion

        #region 命令

        /// <summary>
        /// webapi 启动
        /// </summary>
        public IAsyncRelayCommand WASatrt => waStart ??= new AsyncRelayCommand(WASatrtAsync);
        private IAsyncRelayCommand? waStart;
        /// <summary>与采集启停共用操作门，避免 WebApi 操作访问正在释放的驱动。</summary>
        private Task WASatrtAsync() => RunDeviceOperationAsync(WASatrtCoreAsync);

        /// <summary>操作门内执行 WebApi WASatrt，处理器不存在时不创建新连接。</summary>
        private async Task WASatrtCoreAsync()
        {
            if (daqHandler == null)
            {
                return;
            }
            if (DaqData.WebApi == null)
            {
                if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("未设置WebApi参数"));
                return;
            }

            if ((await daqHandler.WAStatusAsync(DaqData.Guid)).GetDetails(out string? message))
            {
                if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + message);
                return;
            }

            OperateResult result = await daqHandler.WAOnAsync(DaqData.Guid, DaqData.WebApi);
            //写入结果回调
            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + (result.Status ? App.Translate("WebApi启动成功") : App.Translate("WebApi启动失败") + "," + result.Message));
        }

        /// <summary>
        /// webapi 停止
        /// </summary>
        public IAsyncRelayCommand WAStop => waStop ??= new AsyncRelayCommand(WAStopAsync);
        private IAsyncRelayCommand? waStop;
        /// <summary>与采集启停共用操作门，避免 WebApi 操作访问正在释放的驱动。</summary>
        private Task WAStopAsync() => RunDeviceOperationAsync(WAStopCoreAsync);

        /// <summary>操作门内执行 WebApi WAStop，处理器不存在时不创建新连接。</summary>
        private async Task WAStopCoreAsync()
        {
            if (daqHandler == null)
            {
                return;
            }
            if (DaqData.WebApi == null)
            {
                if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("未设置WebApi参数"));
                return;
            }

            if (!(await daqHandler.WAStatusAsync(DaqData.Guid)).GetDetails(out string? message))
            {
                if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + message);
                return;
            }

            OperateResult result = await daqHandler.WAOffAsync(DaqData.Guid);
            //写入结果回调
            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + (result.Status ? App.Translate("WebApi停止成功") : App.Translate("WebApi停止失败") + "," + result.Message));
        }

        /// <summary>
        /// webapi 示例请求
        /// </summary>
        public IAsyncRelayCommand WARequestExample => waRequestExample ??= new AsyncRelayCommand(WARequestExampleAsync);
        private IAsyncRelayCommand? waRequestExample;
        /// <summary>与采集启停共用操作门，避免 WebApi 操作访问正在释放的驱动。</summary>
        private Task WARequestExampleAsync() => RunDeviceOperationAsync(WARequestExampleCoreAsync);

        /// <summary>操作门内执行 WebApi WARequestExample，处理器不存在时不创建新连接。</summary>
        private async Task WARequestExampleCoreAsync()
        {
            if (daqHandler == null)
            {
                return;
            }
            if (DaqData.WebApi == null)
            {
                if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("未设置WebApi参数"));
                return;
            }
            OperateResult result = await daqHandler.WARequestExampleAsync(DaqData.Guid);
            //写入结果回调
            if (ShowAsync != null) await ShowAsync($"{DeviceHierarchyToolTip}\r\n" + (result.ResultData?.ToString() ?? result.Message ?? string.Empty));
        }

        /// <summary>
        /// 采集
        /// </summary>
        public IAsyncRelayCommand Collect => collect ??= new AsyncRelayCommand(CollectAsync);
        private IAsyncRelayCommand? collect;
        /// <summary>启动与停止、配置替换共用操作门，避免不同命令并发创建处理器和消费者。</summary>
        private Task CollectAsync() => RunDeviceOperationAsync(CollectCoreAsync);

        /// <summary>操作门内启动采集；消费任务归本实例所有，停止时等待退出。</summary>
        private async Task CollectCoreAsync()
        {
            if (IsRun)
                return;

            OperateResult result;
            try
            {
                daqHandler ??= await DqaHandler.InstanceAsync(DaqData);
                _failedBytesModels.Clear();

                // 部分驱动在订阅返回前就上报首批数据。先准备队列和消费者，保证首批不丢，
                // 同时允许超过队列容量的同步上报在消费者腾出空间后继续。
                TokenSource = new CancellationTokenSource();
                var token = TokenSource.Token;
                DataSyncChannel = Channel.CreateBounded<EventDataResult>(channel);
                var reader = DataSyncChannel.Reader;
                _dataConsumerTask = Task.Run(() => DataSyncChannelDataEventAsync(reader, token));
                daqHandler.OnDataEventAsync += DqaHandler_OnDataEventAsync;
                daqHandler.OnInfoEventAsync += DqaHandler_OnInfoEventAsync;

                result = await daqHandler.SubscribeAsync(DaqData.Guid, AddressDatas.Keys.ToList(), DaqData.AutoPack);
                if (result.Status)
                {
                    lock (_snapshotGate)
                    {
                        runtime.Start();
                        IsRun = true;
                    }
                    DeviceStatusFlashing = true;
                    await RefreshCollectionStatusAsync();
                    if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("启动采集"));

                    if (DaqData.WebApi != null)
                        await WASatrtCoreAsync();

                    // 采集启动后在后台注入 OPC UA；服务未启动时由 ConsoleModel 在启动后再次触发。
                    TriggerUaForwarding();
                }
            }
            catch (Exception ex)
            {
                // 插件直接抛出异常与返回失败走相同清理路径，避免重试时重复订阅。
                result = OperateResult.CreateFailureResult(ex.Message);
            }

            if (!result.Status)
                await StopCoreAsync();

            await ResultMsgAsync(DaqData, result);
            if (!result.Status && AddressDatas is { IsEmpty: true })
                await ResultMsgAsync(DaqData, OperateResult.CreateFailureResult(App.Translate("请检查“项目详情”中传输设备是否正确设置给每个地址")));
        }

        /// <summary>
        /// 停止
        /// </summary>
        public IAsyncRelayCommand Stop => stop ??= new AsyncRelayCommand(StopAsync);
        private IAsyncRelayCommand? stop;
        /// <summary>等待其他设备操作完成后停止，不因处理器已为空而漏清理消费者。</summary>
        private Task StopAsync() => RunDeviceOperationAsync(StopCoreAsync);

        /// <summary>操作门内取消生产与消费，等待任务退出后释放驱动和通道。</summary>
        private async Task StopCoreAsync()
        {
            // 逐项清理并记录插件错误，一个资源失败不能阻止其余资源释放。
            async Task ReleaseAsync(Func<Task> action)
            {
                try { await action(); }
                catch (Exception ex) { await LogHelper.ErrorAsync($"设备停止清理异常：{ex.Message}"); }
            }
            // 先阻止新注册和数据入队，等旧消费者退出后再撤销 UA，避免停止期间重新注册。
            lock (_snapshotGate) IsRun = false;
            daqHandler?.OnDataEventAsync -= DqaHandler_OnDataEventAsync;
            daqHandler?.OnInfoEventAsync -= DqaHandler_OnInfoEventAsync;
            DataSyncChannel?.Writer.TryComplete();
            TokenSource?.Cancel();
            await ReleaseAsync(() => _dataConsumerTask ?? Task.CompletedTask);
            _dataConsumerTask = null;
            await ReleaseAsync(UnregisterUaAsync);
            // 先撤下可见引用，再释放取消源；迟到事件不能取到已释放的 Token。
            var stoppedSource = TokenSource;
            TokenSource = null;
            stoppedSource?.Dispose();

            if (DaqData?.WebApi != null)
            {
                await ReleaseAsync(WAStopCoreAsync);
            }

            if (daqHandler is { } handler)
            {
                if (DaqData is { } plugin && AddressDatas is { } addresses)
                    await ReleaseAsync(() => handler.UnSubscribeAsync(plugin.Guid, addresses.Keys.ToList()));
                await ReleaseAsync(() => handler.DisposeAsync().AsTask());
            }
            daqHandler = null;

            foreach (var item in mqHandlers)
            {
                await ReleaseAsync(() => item.Value.DisposeAsync().AsTask());
            }
            mqHandlers.Clear();
            _graph?.Reset();

            CollectStatus = App.Translate("停止");
            DeviceStatusFlashing = false;
            DeviceStatusChangLiang = false;
            runtime.Stop();
            _lastResultStatus = null;

            // 队列已关闭且消费者已退出，释放引用即可回收未处理批次。
            DataSyncChannel = null;

            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("停止采集"));

        }

        /// <summary>
        /// 重试
        /// </summary>
        public IAsyncRelayCommand Retry => retry ??= new AsyncRelayCommand(RetryAsync);
        private IAsyncRelayCommand? retry;
        /// <summary>重试作为一个完整操作执行，停止与重新启动之间不允许配置写入。</summary>
        private Task RetryAsync() => RunDeviceOperationAsync(RetryCoreAsync);

        /// <summary>操作门内重新建立采集，重置本次运行计时。</summary>
        private async Task RetryCoreAsync()
        {
            runtime.Reset();
            await StopCoreAsync();
            await CollectCoreAsync();
            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("重试"));
        }

        /// <summary>
        /// 软启动采集
        /// </summary>
        public IAsyncRelayCommand OnSoftCollect => onSoftCollect ??= new AsyncRelayCommand(OnSoftCollectAsync);
        private IAsyncRelayCommand? onSoftCollect;
        private async Task OnSoftCollectAsync()
        {
            Project.IsSoftStart = true;
            await Project.SetAsync(GlobalConfigModel.ProjectDict);
            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("添加软启采集成功"));
        }

        /// <summary>
        /// 取消软启动采集
        /// </summary>
        public IAsyncRelayCommand OffSoftCollect => offSoftCollect ??= new AsyncRelayCommand(OffSoftCollectAsync);
        private IAsyncRelayCommand? offSoftCollect;
        private async Task OffSoftCollectAsync()
        {
            Project.IsSoftStart = false;
            await Project.SetAsync(GlobalConfigModel.ProjectDict);
            if (ShowAsync != null) await ShowAsync(DeviceHierarchyToolTip + ", " + App.Translate("取消软启采集成功"));
        }
        #endregion

        #region 功能方法
        /// <summary>
        /// 触发本设备注入 OPC UA 服务端（不等待）<br/>
        /// 把采集通道正在使用的 IDaq 对象直接交给 Snet.Opc 服务端借用：服务端自行建节点、采集，
        /// 并把 OPC 客户端的写入反写到设备；本类不再逐点创建节点或写值，也不额外建立连接。<br/>
        /// 触发时机：采集启动后、每个数据批次前（已注册时只是一次无分配的状态检查）、OPC UA 服务启动后（由 ConsoleModel 调用）。
        /// 注册要等服务端的生命周期门，服务启动/停止期间可能耗时数秒，所以放在后台任务里，不阻塞采集循环和设备操作门。
        /// </summary>
        public void TriggerUaForwarding()
        {
            if (!IsRun || disposed || _forwardingBlocked) return;
            var handler = daqHandler;
            if (handler is null || _getUaService() is not { } service) return;
            var plugin = DaqData;
            var daq = handler.GetOpenedDaq(plugin.Guid);
            if (daq is null) return;
            // 热路径：同一对象已注册、注册进行中、或失败退避中，都无需动作。
            if (UaForwarding.IsUpToDate(service, plugin.Guid, daq)) return;
            // 同一设备同一时刻只保留一个后台任务。
            if (Interlocked.CompareExchange(ref _uaBusy, 1, 0) != 0) return;
            // 快照：后台任务不读取之后可能被配置同步替换的字段。
            var addresses = AddressDatas.Keys.ToList();
            _uaTask = RegisterUaAsync(service, plugin, daq, addresses, _forwardingPath, plugin.AutoPack is not null);
        }

        /// <summary>
        /// 后台执行一次注册并把结果写入信息栏；任何异常都在这里消化。<br/>
        /// 注册结果不能走 ResultMsgAsync：它会按成败翻转设备的采集状态灯和状态文字，UA 注册失败不应让正常采集的设备变红。
        /// </summary>
        private async Task RegisterUaAsync(OpcUaServiceOperate service, PluginConfigModel plugin, IDaq daq,
            IReadOnlyCollection<IAddressModel> addresses, IReadOnlyList<string> devicePath, bool usePacker)
        {
            try
            {
                OperateResult? result = await UaForwarding.EnsureRegisteredAsync(service, plugin, daq, () => addresses, usePacker, _uaLifetime.Token, devicePath);
                if (result is not null && ShowAsync is not null) await ShowAsync(DeviceHierarchyToolTip + ", " + result.Message);
            }
            catch (OperationCanceledException)
            {
                // 设备模型正在释放，注册留待下次启动。
            }
            catch (Exception ex)
            {
                await LogHelper.ErrorAsync($"OPC UA 注册异常：{ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _uaBusy, 0);
            }
        }

        /// <summary>
        /// 设备停止或销毁前取消注册：先等进行中的后台注册结束，再通知服务端移除该设备（服务端不会关闭设备），
        /// 这样随后的取消订阅和释放不会撞上仍在使用设备的桥接。服务已停止时没有登记，直接返回；异常由调用方的清理流程记录。
        /// </summary>
        private async Task UnregisterUaAsync()
        {
            var handler = daqHandler;
            if (handler is null || _getUaService() is not { } service) return;
            var plugin = DaqData;
            var daq = handler.GetOpenedDaq(plugin.Guid);
            if (daq is null) return;
            await _uaTask.WaitAsync(UaStopTimeout);
            var result = await UaForwarding.UnregisterAsync(service, plugin.Guid, daq).WaitAsync(UaStopTimeout);
            if (result is { Status: true } && ShowAsync is not null) await ShowAsync(DeviceHierarchyToolTip + ", " + result.Message);
        }

        /// <summary>逐批消费本次订阅的数据。单批回调出错时继续读下一批，避免有界队列写满后永久阻塞驱动。</summary>
        /// <param name="reader">本次订阅专属的通道读取端。</param>
        /// <param name="token">停止设备时取消等待及后续转发。</param>
        private async Task DataSyncChannelDataEventAsync(ChannelReader<EventDataResult> reader, CancellationToken token)
        {
            try
            {
                await foreach (var e in reader.ReadAllAsync(token))
                {
                    if (token.IsCancellationRequested)
                        return;

                    try
                    {
                        if (!e.Status)
                        {
                            _graph.RecordFailure();
                            await RefreshCollectionStatusAsync();
                            await ResultMsgAsync(DaqData, e);
                            continue;
                        }

                        // 数据批次前做一次廉价检查：UA 服务换了新实例、或上次注册失败已过退避期时，在后台重新注入
                        TriggerUaForwarding();

                        // 支持字典与列表两种数据形态（列表为多批次解包结果）
                        switch (e.ResultData)
                        {
                            case ConcurrentDictionary<string, AddressValue> dict:
                                await ProcessKeysAsync(dict, token);
                                break;
                            case List<ConcurrentDictionary<string, AddressValue>> list:
                                foreach (var d in list)
                                    await ProcessKeysAsync(d, token);
                                break;
                            default:
                                await LogHelper.ErrorAsync($"[ DataSyncChannelDataEventAsync ] 未知数据形态：{e.Message}");
                                break;
                        }
                        await RefreshCollectionStatusAsync();
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        // 结果回调本身也可能是异常来源，不能再经同一回调上报。
                        await LogHelper.ErrorAsync($"[ DataSyncChannelDataEventAsync ] {DeviceHierarchyToolTip}：{ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 停止时取消等待中的读取。
            }
        }

        /// <summary>
        /// 处理一组地址值：逐地址解包/转发，单地址异常不影响整组消费
        /// </summary>
        private async Task ProcessKeysAsync(ConcurrentDictionary<string, AddressValue> keys, CancellationToken token)
        {
            if (keys.Count == 0)
                return;

            foreach (var kv in keys)
            {
                if (token.IsCancellationRequested)
                    return;

                try
                {
                    //地址的值
                    AddressValue addressValue = kv.Value;

                    if (!_graph.RecordSample(kv.Key, addressValue))
                    {
                        await ResultMsgAsync(DaqData, EventInfoResult.CreateFailureResult($"{DeviceHierarchyToolTip}, {addressValue.AddressName} - {kv.Value.Message}"));
                        continue;
                    }

                    if (!_addressIndex.TryGetValue(kv.Key, out var addressModel) ||
                        !_mqPluginMap.TryGetValue(kv.Key, out var pluginConfigs))
                        continue;

                    // 字节处理模型：缓存命中且参数来源未变才复用；组包移除(参数为空)时清除缓存
                    List<BytesModel>? bm = GetBytesModels(addressValue);

                    // 参数存在但解析失败：该地址配置了字节解析但无法获得模型，提示后丢弃，避免每周期刷屏
                    if (bm == null && addressValue.AddressExtendParam != null)
                    {
                        _graph.RecordPoint(kv.Key, false);
                        if (_failedBytesModels.TryAdd(addressValue.AddressName, 0) && ShowAsync is not null)
                            await ShowAsync($"{DeviceHierarchyToolTip}, {addressValue.AddressName} - {App.Translate("扩展参数不正确")}");
                        continue;
                    }

                    // 无字节模型，直接转发
                    if (bm == null)
                    {
                        await MqTransmissionAsync(addressModel, addressValue, pluginConfigs, token);
                        continue;
                    }

                    // 字节转换与转发（组包批次 / 手动设置扩展参数的地址均按模型解包，不区分值是否字节数组）
                    await TransformAndForwardAsync(addressValue, bm, addressModel, pluginConfigs, token);
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested)
                        break;
                    await ResultMsgAsync(DaqData, EventInfoResult.CreateFailureResult($"[ DataSyncChannelDataEventAsync ] 地址 {kv.Key} 处理异常：" + ex.Message));
                }
            }
        }

        /// <summary>
        /// 获取地址的字节处理模型<br/>
        /// 组包配置存在时：缓存命中且参数来源未变直接复用，来源变化(配置更新)时重新解析<br/>
        /// 组包配置移除时：立即清除缓存（配置为权威信号）；过渡期数据仍带参数则照常解析不丢<br/>
        /// 数据不携带扩展参数(不可组包地址/未按组包订阅地址)：无缓存或缓存不被使用，直接直通，不做任何缓存操作
        /// </summary>
        private List<BytesModel>? GetBytesModels(AddressValue addressValue)
        {
            object? param = addressValue.AddressExtendParam;

            // 组包配置已移除：清除缓存（配置为权威信号，不依赖数据是否仍携带参数）
            if (DaqData?.AutoPack == null)
            {
                bytesModels.TryRemove(addressValue.AddressName, out _);
                // 数据仍带参数：驱动尚未重新订阅，参数来自数据本身，照常解析过渡期数据（不再重建缓存）
                return param == null ? null : ParseBytesModels(param);
            }

            // 数据不携带扩展参数：这类地址本无缓存，或值非字节数组不会被解包使用，直接直通
            if (param == null)
                return null;

            // 缓存命中且参数来源未变，直接复用，避免每个采集周期重复反序列化与文件读取
            if (bytesModels.TryGetValue(addressValue.AddressName, out var cached) && cached.Source == param)
                return cached.Models;

            List<BytesModel>? models = ParseBytesModels(param);
            if (models != null)
                bytesModels[addressValue.AddressName] = (param, models);
            return models;
        }

        /// <summary>
        /// 解析扩展参数为字节处理模型<br/>
        /// 支持组包模型集合、JSON 字符串、JSON 文件路径三种来源（手动设置与组包格式一致）
        /// </summary>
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

        /// <summary>
        /// 字节转换并转发到 MQ（UA 由注入的 IDaq 独立采集，不再经本类转发）
        /// </summary>
        private async Task TransformAndForwardAsync(AddressValue addressValue, List<BytesModel> bm, IAddressModel addressModel, List<PluginConfigModel> pluginConfigs, CancellationToken token)
        {
            if (addressValue.ResultValue?.GetSource<byte[]>() is not { } bytes)
            {
                _graph.RecordSample(addressValue.AddressName, bm, false);
                await ResultMsgAsync(DaqData, EventInfoResult.CreateFailureResult($"{DeviceHierarchyToolTip}, {addressValue.AddressName} - {App.Translate("扩展参数不正确")}"));
                return;
            }
            bytesHandler ??= await BytesHandler.InstanceAsync(DeviceName);
            OperateResult result = await bytesHandler.TransformAsync(bytes, addressValue.Time, bm, isStringReverseByteWord: DaqData.AutoPack?.IsStringReverseByteWord ?? false);
            if (!result.GetDetails(out ConcurrentDictionary<string, AddressValue>? res) || res is null)
            {
                _graph.RecordSample(addressValue.AddressName, bm, false);
                await ResultMsgAsync(DaqData, EventInfoResult.CreateFailureResult($"{DeviceHierarchyToolTip}, {addressValue.AddressName} - 解包失败：" + result.Message));
                return;
            }

            foreach (var item in res)
            {
                _graph.RecordPoint(item.Key, item.Value.Quality == QualityType.Normal);
                // 以原始地址名重新查索引与 MQ 配置，避免整批数据共用批次首地址的配置
                _addressIndex.TryGetValue(item.Key, out var sourceModel);
                _mqPluginMap.TryGetValue(item.Key, out var sourcePlugins);
                sourceModel ??= addressModel;

                AddressModel newModel = new()
                {
                    Address = item.Key,
                    Describe = item.Value.AddressDescribe ?? string.Empty,
                    EncodingType = item.Value.EncodingType,
                    Guid = sourceModel.Guid,
                    SimplifyValue = sourceModel.SimplifyValue,
                    Length = item.Value.Length,
                    Time = item.Value.Time,
                    Topic = sourceModel.Topic,
                    Type = item.Value.AddressDataType,
                };
                if (token.IsCancellationRequested)
                    return;
                await MqTransmissionAsync(newModel, item.Value, sourcePlugins ?? pluginConfigs, token);
            }
        }

        /// <summary>
        /// 按绑定发送单条逻辑地址消息，每个连接共用当前设备的 SN 路径前缀。
        /// </summary>
        /// <param name="address">原始逻辑地址或已解包子点的发送配置。</param>
        /// <param name="value">采集或解包得到的地址值。</param>
        /// <param name="pluginConfigs">该地址绑定的 MQ 配置。</param>
        /// <param name="token">设备停止后不再向剩余目标发起发送。</param>
        private async Task MqTransmissionAsync(IAddressModel address, AddressValue value, List<PluginConfigModel> pluginConfigs, CancellationToken token)
        {
            if (_forwardingBlocked) return;
            foreach (var item in pluginConfigs)
            {
                if (token.IsCancellationRequested)
                    return;

                if (!mqHandlers.TryGetValue(item.Guid, out var mq))
                {
                    mq = MqHandler.CreateScoped(item);
                    mqHandlers[item.Guid] = mq;
                }
                var result = await mq.ProduceAsync(item.Guid, address, value, _mqSnPrefix);
                await ResultMsgAsync(item, result);
            }
        }

        /// <summary>
        /// 重建地址缓存
        /// </summary>
        private void RebuildAddressCache()
        {
            _addressIndex.Clear();
            foreach (var address in AddressDatas.Keys.Where(a => !string.IsNullOrEmpty(a.Address)))
                _addressIndex[address.Address] = address;
            _mqPluginMap.Clear();
            foreach (var group in AddressDatas.Where(kv => !string.IsNullOrEmpty(kv.Key.Address)).GroupBy(kv => kv.Key.Address))
                _mqPluginMap[group.Key] = group.SelectMany(x => x.Value).ToList();

            //循环MQ插件路径（清空操作移出循环，避免只保留最后一组插件的路径）
            MqPluginPath.Clear();
            foreach (var item in _mqPluginMap)
            {
                foreach (var model in item.Value)
                {
                    string path = PluginHandlerCore.PluginOperate.GetPluginPath(model.Name);
                    if (!MqPluginPath.Contains(path))
                    {
                        MqPluginPath.Add(path);
                    }
                }
            }
        }


        /// <summary>单独设置设备时的兼容入口，控制台全量同步直接传本轮版本索引。</summary>
        private static string ResolvePluginVersion(string pluginName)
        {
            try { return PluginHandlerCore.GetPluginVersions(GlobalConfigModel.UI_PluginListConfigPath).GetValueOrDefault(pluginName, "-"); }
            catch (Exception ex)
            {
                LogHelper.Error(ex.Message, foldername: "msg");
                return "-";
            }
        }

        /// <summary>
        /// 同步项目设备配置及路径冲突状态。
        /// </summary>
        /// <param name="model">项目信息</param>
        /// <param name="resultAsync">采集和发送结果的回调。</param>
        /// <param name="showAsync">运行日志回调。</param>
        /// <param name="duplicatePaths">项目树中无法唯一识别设备的 SN 前缀集合。</param>
        public Task SettingsAsync(IProjectTreeViewModel model, Func<PluginConfigModel, BaseModel, Task> resultAsync,
            Func<string, Task> showAsync, IReadOnlySet<string> duplicatePaths)
            => SettingsAsync(model, resultAsync, showAsync, duplicatePaths, _resolveVersion(model.DaqDetails.Name));

        /// <summary>批量刷新时复用同一份插件清单，保持单设备调用的操作门及生命周期约束。</summary>
        internal Task SettingsAsync(IProjectTreeViewModel model, Func<PluginConfigModel, BaseModel, Task> resultAsync,
            Func<string, Task> showAsync, IReadOnlySet<string> duplicatePaths, string version)
            => RunDeviceOperationAsync(() => SettingsCoreAsync(model, resultAsync, showAsync, duplicatePaths, version));

        /// <summary>操作门内先停止旧配置，再刷新项目引用及缓存，按原状态恢复采集。</summary>
        private async Task SettingsCoreAsync(IProjectTreeViewModel model, Func<PluginConfigModel, BaseModel, Task> resultAsync,
            Func<string, Task> showAsync, IReadOnlySet<string> duplicatePaths, string version)
        {
            var newAddresses = model.Details.ToAddressMqDictionary();
            var signature = DeviceSettings.CreateSignature(model, newAddresses);
            var forwardingPath = model.GetHierarchyNames();
            var mqSnPrefix = MqHandler.CreateDeviceSnPrefix(forwardingPath);
            var forwardingBlocked = duplicatePaths.Contains(mqSnPrefix);
            var first = string.IsNullOrEmpty(settingsSignature);
            var changed = signature != settingsSignature || forwardingBlocked != _forwardingBlocked;
            var restart = IsRun && changed;
            // 配置确实改变时先等待旧消费者退出，无关刷新不会打断正在运行的设备。
            if (changed && (IsRun || daqHandler is not null)) await StopCoreAsync();
            DaqPluginPath = PluginHandlerCore.PluginOperate.GetPluginPath(model.DaqDetails.Name);
            ResultAsync = resultAsync;
            ShowAsync = showAsync;
            Project = model;
            DeviceName = model.Name;
            DeviceType = model.DaqDetails.Name;
            DeviceVersion = version;
            UpdateTime = model.DaqDetails.Time;
            DeviceHierarchyToolTip = model.GetHierarchyPath();
            DeviceHierarchy = DeviceHierarchyToolTip.TruncateByBytes(36);
            AddressCount = ProjectHandlerCore.CountAddressNodes(model.Details);
            if (changed)
            {
                var graph = new CommunicationGraph(model.Name, model.DaqDetails, newAddresses, forwardingBlocked);
                lock (_snapshotGate)
                {
                    _forwardingPath = forwardingPath;
                    _graph = graph;
                }
                _mqSnPrefix = mqSnPrefix;
                _forwardingBlocked = forwardingBlocked;
                AddressDatas = newAddresses;
                RebuildAddressCache();
                settingsSignature = signature;
                if (forwardingBlocked)
                    await showAsync(string.Format(App.Translate("设备路径重复，已暂停此设备的 MQ 和 OPC UA 转发：{0}"), DeviceHierarchyToolTip));
            }
            DaqData = model.DaqDetails;
            if (restart || (first && model.IsSoftStart))
            {
                if (restart) runtime.Reset();
                await CollectCoreAsync();
            }
        }

        /// <summary>缓存资源键，只有状态变化才触发翻译和绑定通知。</summary>
        private string? _lastResultStatus;

        /// <summary>同步插件事件及整批点位质量，避免同批好坏点交替时状态灯闪烁。</summary>
        private async ValueTask RefreshCollectionStatusAsync()
        {
            var status = _graph.ObserveStatus(out var recovery);
            if (_lastResultStatus == status && recovery is null) return;
            _lastResultStatus = status;
            LedColor = status switch
            {
                "正常" => System.Windows.Media.Colors.Green,
                "告警" => System.Windows.Media.Colors.Orange,
                _ => System.Windows.Media.Colors.Red
            };
            DeviceStatusChangLiang = status != "未采集";
            CollectStatus = App.Translate(status);
            if (recovery is TimeSpan elapsed && ShowAsync is not null)
                await ShowAsync(CommunicationGraph.RecoveryMessage(DeviceHierarchyToolTip, App.Translate("已恢复，耗时"), elapsed));
        }

        /// <summary>仅转交日志，避免 MQ 发送成功或服务注册结果覆盖采集状态。</summary>
        public async Task ResultMsgAsync(PluginConfigModel pcm, BaseModel bm)
        {
            if (ResultAsync is not null) await ResultAsync.Invoke(pcm, bm);
        }

        /// <summary>
        /// 开始每秒读取运行时间
        /// </summary>
        public void StartPolling(RuntimeSecondsRecorderHandler recorder)
        {
            lock (disposalLock)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (_pollTask is { IsCompleted: false }) return;
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
                _pollTask = PollAsync(recorder, _cts.Token);
            }
        }

        private async Task PollAsync(RuntimeSecondsRecorderHandler recorder, CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(token))
                {
                    CollectTime = (int)recorder.TotalSeconds;
                }
            }
            catch (OperationCanceledException) { }
        }
        /// <summary>运行时间轮询的取消源，停止后仍由清理流程等待任务退出。</summary>
        private CancellationTokenSource? _cts;
        /// <summary>本实例拥有的运行时间轮询任务。</summary>
        private Task? _pollTask;
        /// <summary>
        /// 停止轮询
        /// </summary>
        public void StopPolling()
        {
            _cts?.Cancel();
        }

        public override string ToString()
        {
            return DaqData.Guid;
        }

        /// <summary>设备操作互斥门，仅使用异步等待，不阻塞界面线程。</summary>
        private readonly SemaphoreSlim operationGate = new(1, 1);
        /// <summary>保护清理任务的首次创建；临界区不执行或等待设备 I/O。</summary>
        private readonly object disposalLock = new();
        /// <summary>所有释放入口共享的清理任务，重复调用不会重复释放。</summary>
        private Task? disposalTask;
        /// <summary>终态标记；取得操作门后再次检查，防止释放后启动。</summary>
        private bool disposed;

        /// <summary>串行执行一个设备操作；已释放实例不再接受任何新的操作。</summary>
        /// <param name="operation">须在互斥门内完成的异步操作。</param>
        private async Task RunDeviceOperationAsync(Func<Task> operation)
        {
            await operationGate.WaitAsync();
            try { if (!disposed) await operation(); }
            finally { operationGate.Release(); }
        }

        /// <summary>兼容同步入口，启动同一异步清理并观察异常；需要等待完成的调用方应使用 DisposeAsync。</summary>
        public void Dispose()
        {
            _ = GetDisposalTask().ContinueWith(task => LogHelper.Error(task.Exception!.GetBaseException().Message),
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>等待消费者和轮询全部退出，再释放资源；所有调用等待同一任务。</summary>
        public ValueTask DisposeAsync() => new(GetDisposalTask());

        /// <summary>取得或创建唯一清理任务，创建流程先异步让出以缩短同步临界区。</summary>
        private Task GetDisposalTask()
        {
            lock (disposalLock) return disposalTask ??= DisposeCoreAsync();
        }

        /// <summary>终态清理；无论驱动停止是否成功都清理轮询和解析器。</summary>
        private async Task DisposeCoreAsync()
        {
            await Task.Yield();
            await operationGate.WaitAsync();
            try
            {
                disposed = true;
                _uaLifetime.Cancel();
                LanguageHandler.OnLanguageEventAsync -= LanguageHandler_OnLanguageEventAsync;
                try { await StopCoreAsync(); }
                finally
                {
                    StopPolling();
                    try { if (_pollTask is not null) await _pollTask; }
                    finally
                    {
                        _cts?.Dispose();
                        _cts = null;
                        _mqPluginMap.Clear();
                        try { if (bytesHandler is not null) await bytesHandler.DisposeAsync(); }
                        finally { bytesHandler = null; bytesModels.Clear(); GC.SuppressFinalize(this); }
                    }
                }
            }
            finally { operationGate.Release(); }
        }
        #endregion

        #region 状态
        private Task LanguageHandler_OnLanguageEventAsync(object? sender, EventLanguageResult e)
        {
            string text = CollectStatus;
            CollectStatus = App.Translate(text);
            return Task.CompletedTask;
        }

        #endregion
    }
}
