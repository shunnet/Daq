using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using ScottPlot.WPF;
using Snet.Core.handler;
using Snet.Iot.Daq.chart;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.Core.services;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.utility;
using Snet.Iot.Daq.view;
using Snet.Log;
using Snet.Model.data;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using Snet.Utility;
using Snet.Windows.Controls.handler;
using Snet.Windows.Controls.message;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using static Snet.Iot.Daq.utility.SystemMonitoring;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 控制台视图模型，负责系统监控信息显示、OPC UA/MQTT 服务端管理、日志输出以及采集设备运行状态的综合管理。
    /// </summary>
    public class ConsoleModel : BindNotify, IDisposable, IAsyncDisposable
    {
        #region 构造函数
        /// <summary>
        /// 构造函数
        /// </summary>
        public ConsoleModel()
        {
            _collectTimeTimer.Tick += RefreshCollectTimes;
            GlobalConfigModel.ActiveConsole = this;
            _initializationTask = InitializeObservedAsync();
        }
        #endregion

        /// <summary>初始化、系统采样和清理均由视图模型持有，应用退出时等待任务结束。</summary>
        private readonly Task _initializationTask;
        private Task? _monitorTask;
        private readonly SemaphoreSlim _refreshGate = new(1, 1);
        private readonly SemaphoreSlim _serverGate = new(1, 1);
        /// <summary>控制台所属线程，服务命令和状态通知与 WPF 设备集合在同一线程执行。</summary>
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        /// <summary>全部设备共用一个界面时钟，独立于硬件传感器与托盘。空控制台不安排轮询。</summary>
        private readonly DispatcherTimer _collectTimeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        private readonly object _disposalGate = new();
        private Task? _disposalTask;
        private int _stopping;

        /// <summary>内置 MQTT 服务的唯一状态对象，启动、编辑和停止均就地更新。</summary>
        public ConsoleServiceState MqttServer { get; } = new(mqtt: true);

        /// <summary>内置 OPC UA 服务的唯一状态对象，与 MQTT 互不覆盖。</summary>
        public ConsoleServiceState UaServer { get; } = new(mqtt: false);

        /// <summary>兼容托盘采样入口。客户端连接异常不改变服务状态。</summary>
        internal bool? MqttRunning => MqttServer.Running;

        /// <summary>内置 OPC UA 生命周期结果。设备读取失败由采集侧统计，不误报服务端停机。</summary>
        internal bool? UaRunning => UaServer.Running;

        /// <summary>观察构造时启动的初始化；错误记录到日志，避免丢弃任务导致异常无人处理。</summary>
        private async Task InitializeObservedAsync()
        {
            try { await InitAsync(); }
            catch (OperationCanceledException) when (globalToken.IsCancellationRequested) { }
            catch (Exception ex) { LogHelper.Error($"控制台初始化失败: {ex.Message}"); }
        }

        #region 监控信息

        private static readonly System.Windows.Media.SolidColorBrush s_cpuBrush = CreateFrozenBrush(MonitorChart.CpuColor);
        private static readonly System.Windows.Media.SolidColorBrush s_gpuBrush = CreateFrozenBrush(MonitorChart.GpuColor);
        private static readonly System.Windows.Media.SolidColorBrush s_ramBrush = CreateFrozenBrush(MonitorChart.RamColor);

        private static System.Windows.Media.SolidColorBrush CreateFrozenBrush(string hex)
        {
            if (new System.Windows.Media.BrushConverter().ConvertFromString(hex) is not System.Windows.Media.SolidColorBrush brush)
                throw new ArgumentException(nameof(hex));

            brush.Freeze();
            return brush;
        }
        public double Cpu
        {
            get => GetProperty(() => Cpu);
            set => SetProperty(() => Cpu, value);
        }
        public System.Windows.Media.Brush Cpu_Foreground
        {
            get => cpu_Foreground;
            set => SetProperty(ref cpu_Foreground, value);
        }
        private System.Windows.Media.Brush cpu_Foreground = s_cpuBrush;

        public double Gpu
        {
            get => GetProperty(() => Gpu);
            set => SetProperty(() => Gpu, value);
        }
        public System.Windows.Media.Brush Gpu_Foreground
        {
            get => gpu_Foreground;
            set => SetProperty(ref gpu_Foreground, value);
        }
        private System.Windows.Media.Brush gpu_Foreground = s_gpuBrush;

        public double RAM
        {
            get => GetProperty(() => RAM);
            set => SetProperty(() => RAM, value);
        }
        public System.Windows.Media.Brush RAM_Foreground
        {
            get => ram_Foreground;
            set => SetProperty(ref ram_Foreground, value);
        }
        private System.Windows.Media.Brush ram_Foreground = s_ramBrush;

        /// <summary>
        /// 更新系统检测值
        /// </summary>
        private async Task UpdateSystemMonitoringValueAsync(SystemMonitoring monitor, CancellationToken token)
        {
            try
            {
                await Task.Run(async () =>
                {
                    // 在循环外分配字典，避免每次迭代产生 GC 压力
                    System.Collections.Concurrent.ConcurrentDictionary<string, double> values = new();

                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(MonitorChart.IntervalMilliseconds));
                    while (await timer.WaitForNextTickAsync(token))
                    {
                        values.Clear(); // 每次采样独立，缺失传感器不沿用上次数据。
                        HardwareData hardwareData = monitor.GetInfo();

                        foreach (var iteminfolist in hardwareData.Info)
                        {
                            if (iteminfolist.Key.Equals("内存"))
                            {
                                foreach (var item in iteminfolist.Values)
                                {
                                    if (double.TryParse(item.Value, System.Globalization.CultureInfo.InvariantCulture, out double value)
                                        && item.Key.Equals("负载,Memory") && double.IsFinite(value))
                                    {
                                        values["RAM"] = value;
                                    }
                                }
                            }
                            if (iteminfolist.Key.Equals("英伟达显卡") || iteminfolist.Key.Equals("英特尔显卡") || iteminfolist.Key.Equals("AMD显卡"))
                            {
                                foreach (var item in iteminfolist.Values)
                                {
                                    if (double.TryParse(item.Value, System.Globalization.CultureInfo.InvariantCulture, out double value)
                                        && item.Key.Equals("负载,GPU Core") && double.IsFinite(value))
                                    {
                                        values["Gpu"] = value;
                                    }
                                }
                            }
                            if (iteminfolist.Key.Equals("处理器"))
                            {
                                foreach (var item in iteminfolist.Values)
                                {
                                    if (double.TryParse(item.Value, System.Globalization.CultureInfo.InvariantCulture, out double value)
                                        && item.Key.Equals("负载,CPU Total") && double.IsFinite(value))
                                    {
                                        values["Cpu"] = value;
                                    }
                                }
                            }
                        }
                        if (!values.IsEmpty)
                        {
                            foreach (var item in values)
                            {
                                double value = Math.Round(item.Value, 2);
                                UpdateLineSeriesData(item.Key, value);

                                switch (item.Key)
                                {
                                    case "Cpu":
                                        Cpu = value;
                                        break;
                                    case "Gpu":
                                        Gpu = value;
                                        break;
                                    case "RAM":
                                        RAM = value;
                                        break;
                                }
                            }
                        }
                    }
                }, token).ConfigureAwait(false);
            }
            catch (TaskCanceledException) { }
            catch (OperationCanceledException) { }
            catch (Exception ex) { await uiMessage.ShowAsync(ex.Message); }
        }

        /// <summary>
        /// 更新指定名称的图表线条数据，将最新数值推送到图表组件进行实时绘制。
        /// </summary>
        /// <param name="name">线条名称（如 "Cpu"、"Gpu"、"RAM"）</param>
        /// <param name="value">最新数值</param>
        private void UpdateLineSeriesData(string name, double value)
        {
            chartOperate?.Update(name, value);
        }
        #endregion

        #region 属性
        /// <summary>
        /// ui信息处理器
        /// </summary>
        private UiMessageHandler uiMessage = UiMessageHandler.Instance("Info");

        /// <summary>
        /// 图表操作
        /// </summary>
        private ChartOperate? chartOperate;

        /// <summary>
        /// 系统信息监控
        /// </summary>
        private SystemMonitoring? systemMonitoring;

        /// <summary>
        /// 全局的任务取消控制
        /// </summary>
        private CancellationTokenSource globalToken = new CancellationTokenSource();

        /// <summary>
        /// 控件
        /// </summary>
        public WpfPlot ChartControl
        {
            get => chartControl;
            set => SetProperty(ref chartControl, value);
        }
        private WpfPlot chartControl = new WpfPlot();

        /// <summary>
        /// 信息事件
        /// </summary>
        public string Info
        {
            get => GetProperty(() => Info);
            set => SetProperty(() => Info, value);
        }

        /// <summary>
        /// 设备集合
        /// </summary>
        public ObservableCollection<ConsoleDevice> Devices
        {
            get => _Devices;
            set => SetProperty(ref _Devices, value);
        }
        private ObservableCollection<ConsoleDevice> _Devices = new ObservableCollection<ConsoleDevice>();
        #endregion

        #region 命令与方法
        /// <summary>
        /// 数据清空
        /// </summary>
        public IAsyncRelayCommand Clear => p_Clear ??= new AsyncRelayCommand(ClearAsync);
        private IAsyncRelayCommand? p_Clear;
        /// <summary>
        /// 清空消息
        /// </summary>
        /// <returns></returns>
        public async Task ClearAsync()
        {
            await uiMessage.ClearAsync();
        }

        /// <summary>修改保存的 MQTT 参数，不中断已连接客户端。</summary>
        public IAsyncRelayCommand MqttServerUpdate => p_MqttServerUpdate ??= new AsyncRelayCommand(MqttServerUpdateAsync);
        private IAsyncRelayCommand? p_MqttServerUpdate;
        /// <summary>打开现有配置，保存后下次启动服务时使用。</summary>
        public Task MqttServerUpdateAsync() => OnDispatcherAsync(() => ConfigureServerAsync(mqtt: true, start: false));

        /// <summary>控制台与托盘共用 MQTT 启动入口。</summary>
        public IAsyncRelayCommand MqttServerStart => p_MqttServerStart ??= new AsyncRelayCommand(MqttServerStartAsync);
        private IAsyncRelayCommand? p_MqttServerStart;
        /// <summary>确认 MQTT 配置后启动。</summary>
        public Task MqttServerStartAsync() => OnDispatcherAsync(() => ConfigureServerAsync(mqtt: true, start: true));

        /// <summary>停止本机 MQTT 服务。</summary>
        public IAsyncRelayCommand MqttServerStop => p_MqttServerStop ??= new AsyncRelayCommand(MqttServerStopAsync);
        private IAsyncRelayCommand? p_MqttServerStop;
        /// <summary>先摘除服务引用，再断开连接并刷新设备。</summary>
        public Task MqttServerStopAsync() => OnDispatcherAsync(() => StopServerAsync(mqtt: true));

        /// <summary>修改保存的 OPC UA 参数，不中断已连接客户端。</summary>
        public IAsyncRelayCommand OpcUaServerUpdate => p_OpcUaServerUpdate ??= new AsyncRelayCommand(OpcUaServerUpdateAsync);
        private IAsyncRelayCommand? p_OpcUaServerUpdate;
        /// <summary>兼容旧配置中未声明 CloseDaqOnStop 的情况。</summary>
        public Task OpcUaServerUpdateAsync() => OnDispatcherAsync(() => ConfigureServerAsync(mqtt: false, start: false));

        /// <summary>控制台与托盘共用 OPC UA 启动入口。</summary>
        public IAsyncRelayCommand OpcUaServerStart => p_OpcUaServerStart ??= new AsyncRelayCommand(OpcUaServerStartAsync);
        private IAsyncRelayCommand? p_OpcUaServerStart;
        /// <summary>确认 OPC UA 配置后启动。</summary>
        public Task OpcUaServerStartAsync() => OnDispatcherAsync(() => ConfigureServerAsync(mqtt: false, start: true));

        /// <summary>停止本机 OPC UA 服务。</summary>
        public IAsyncRelayCommand OpcUaServerStop => p_OpcUaServerStop ??= new AsyncRelayCommand(OpcUaServerStopAsync);
        private IAsyncRelayCommand? p_OpcUaServerStop;
        /// <summary>停止服务后刷新设备，不主动重启正常采集。</summary>
        public Task OpcUaServerStopAsync() => OnDispatcherAsync(() => StopServerAsync(mqtt: false));

        /// <summary>从后台调用时先切回控制台线程，调用方始终等待完整的异步操作。</summary>
        /// <param name="operation">需要访问界面或绑定状态的操作。</param>
        private Task OnDispatcherAsync(Func<Task> operation) =>
            _dispatcher.CheckAccess() ? operation() : _dispatcher.InvokeAsync(operation).Task.Unwrap();

        /// <summary>服务编辑器是共享控件。对话框不持有生命周期门，退出无需等待用户完成编辑。</summary>
        private bool _editingServer;

        /// <summary>只向对应服务的运行记录追加操作步骤，不把配置内容、账号或凭据写入日志。</summary>
        /// <param name="state">操作所属的服务。</param>
        /// <param name="key">当前操作的本地化词条。</param>
        private static void RecordService(ConsoleServiceState state, string key) =>
            GlobalConfigModel.TrayNotices.RecordService(state.Id, state.Name, key);

        /// <summary>托盘和详情记录可翻译的事件键，控制台文本框和磁盘日志保留当时语言的结果。</summary>
        private Task ShowServiceAsync(ConsoleServiceState state, string key, bool isError = false)
        {
            GlobalConfigModel.TrayNotices.RecordService(state.Id, state.Name, key, isError);
            return WriteMessageAsync(App.Translate(key));
        }

        /// <summary>读取已保存参数，按需进入编辑器。未确认、损坏或退出中的配置不会写回，也不会按默认端口启动。</summary>
        /// <param name="mqtt">选择 MQTT 或 OPC UA 本地服务。</param>
        /// <param name="start">启动服务；为假时仅保存配置。</param>
        /// <param name="interactive">用户操作时显示编辑器，宿主自动启动只读已有配置。</param>
        private async Task ConfigureServerAsync(bool mqtt, bool start, bool interactive = true)
        {
            if (Volatile.Read(ref _stopping) != 0 || (interactive && _editingServer)) return;
            var path = mqtt ? GlobalConfigModel.MqttServerConfigPath : GlobalConfigModel.UaServerConfigPath;
            var state = mqtt ? MqttServer : UaServer;
            if (state.IsBusy) return;
            bool Running() => mqtt ? GlobalConfigModel.mqttService != null : GlobalConfigModel.uaService != null;
            if (start && Running())
            {
                if (interactive) await MessageBox.Show(App.Translate("已启动"), state.Name);
                return;
            }
            if (interactive && DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return;
            if (!state.TryBegin()) return;
            if (interactive) _editingServer = true;
            object? settings = null;
            string? errorKey = "服务配置读取失败";
            try
            {
                bool exists = File.Exists(path);
                if (!exists)
                {
                    state.SetConfiguration(false, null);
                    RecordService(state, "未找到服务配置");
                    if (!interactive) return;
                }
                string? json = exists ? await File.ReadAllTextAsync(path, globalToken.Token) : null;
                errorKey = mqtt ? "MQTT 配置无效" : "OPC UA 配置无效";
                var loaded = BuiltInServiceSettings.Read(mqtt, json);
                // 后台恢复只使用有效端口。交互编辑仍需保留旧值，让用户可直接修正越界配置。
                if (!interactive) BuiltInServiceSettings.Validate(loaded);
                settings = loaded;
                if (exists) state.SetConfiguration(true, BuiltInServiceSettings.Port(settings));
                if (interactive)
                {
                    if (Volatile.Read(ref _stopping) != 0 || DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return;
                    errorKey = "参数校验失败";
                    RecordService(state, "修改服务配置");
                    GlobalConfigModel.param.SetBasics(settings);
                    if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() != true ||
                        Volatile.Read(ref _stopping) != 0)
                    {
                        RecordService(state, "已取消操作");
                        return;
                    }
                    var edited = GlobalConfigModel.param.GetBasics();
                    if (edited?.GetType() != settings.GetType()) throw new InvalidDataException();
                    BuiltInServiceSettings.Validate(edited);
                    settings = edited;
                }

                await _serverGate.WaitAsync();
                try
                {
                    if (Volatile.Read(ref _stopping) != 0 || (start && Running())) return;
                    if (interactive)
                    {
                        // 编辑器可能就地修改对象。只有写入成功后才更新待生效端口，取消或写入失败不改变原配置。
                        errorKey = "服务配置保存失败";
                        await ProjectHandlerCore.WriteToFileAsync(path, settings.ToJson(true), globalToken.Token);
                        state.SetConfiguration(true, BuiltInServiceSettings.Port(settings));
                        RecordService(state, !start && state.Running == true
                            ? "保存的配置将在下次启动时生效。" : "服务配置已保存");
                    }
                    if (!start || Volatile.Read(ref _stopping) != 0) return;

                    // 未成功启动的服务不发布到全局，设备线程不会拿到处于初始化或释放过程中的对象。
                    errorKey = null;
                    RecordService(state, "服务启动");
                    if (settings is MqttServiceData.Basics mqttSettings)
                    {
                        var service = MqttServiceOperate.Instance(mqttSettings);
                        service.OnInfoEventAsync += MqttService_OnInfoEventAsync;
                        if (await StartServerAsync(service, state, () => service.OnInfoEventAsync -= MqttService_OnInfoEventAsync))
                            GlobalConfigModel.mqttService = service;
                    }
                    else
                    {
                        var service = OpcUaServiceOperate.Instance((OpcUaServiceData.Basics)settings);
                        service.OnInfoEventAsync += UaService_OnInfoEventAsync;
                        if (await StartServerAsync(service, state, () => service.OnInfoEventAsync -= UaService_OnInfoEventAsync))
                            GlobalConfigModel.uaService = service;
                    }
                    if (Running())
                    {
                        state.SetRunning(true);
                        // 没有新数据的设备也需立即注入，不能等下一次采集事件。
                        if (!mqtt)
                            foreach (var device in Devices) device.DataContext.GetSource<ConsoleDeviceModel>()?.TriggerUaForwarding();
                        await ShowServiceAsync(state, mqtt ? "MQTT 服务启动成功" : "OPC UA 服务启动成功");
                    }
                }
                finally { _serverGate.Release(); }
                // 启动未成功时保留原有设备状态和本次失败原因，避免无关的设备刷新覆盖启动结果。
                if (interactive && Running()) await RefreshAsync();
            }
            catch (OperationCanceledException) when (Volatile.Read(ref _stopping) != 0) { RecordService(state, "已取消操作"); }
            catch (Exception ex)
            {
                // 单项服务启动失败不能阻塞另一项服务及采集设备列表初始化。
                if (settings == null) state.SetConfiguration(File.Exists(path), null);
                errorKey ??= Running() ? "服务异常" : state.StartError(ex.Message);
                if (start && !Running() && Volatile.Read(ref _stopping) == 0) state.SetRunning(false, errorKey);
                string message = App.Translate(errorKey);
                GlobalConfigModel.TrayNotices.RecordService(state.Id, state.Name, errorKey, isError: true);
                LogHelper.Error($"[ {state.Name} ] {message} ({ex.GetType().Name})", foldername: "msg");
                if (interactive && Volatile.Read(ref _stopping) == 0 && !DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag))
                    await MessageBox.Show(message, state.Name);
            }
            finally
            {
                if (interactive) _editingServer = false;
                state.End();
            }
        }

        /// <summary>由公共生命周期管理候选实例，宿主只负责发布成功结果或展示本次失败原因。</summary>
        /// <param name="service">尚未发布给设备线程的服务实例。</param>
        /// <param name="state">与托盘共用的服务状态。</param>
        /// <param name="detach">启动未成功时解除信息事件订阅。</param>
        private async Task<bool> StartServerAsync<T>(T service, ConsoleServiceState state, Action detach)
            where T : Snet.Model.@interface.IOn, IAsyncDisposable
        {
            string? key = await BuiltInServiceLifecycle.StartAsync(service, state, detach,
                () => Volatile.Read(ref _stopping) != 0, globalToken.Token);
            if (key == null) return true;
            if (key == "已取消操作")
                RecordService(state, key);
            else
            {
                state.SetRunning(false, key);
                await ShowServiceAsync(state, key, isError: true);
            }
            return false;
        }

        /// <summary>停止指定服务。主动停服不计为断线；日志或停机异常也不会遗留失效引用。</summary>
        private async Task StopServerAsync(bool mqtt)
        {
            var state = mqtt ? MqttServer : UaServer;
            if (Volatile.Read(ref _stopping) != 0 || state.IsBusy) return;
            if (mqtt ? GlobalConfigModel.mqttService == null : GlobalConfigModel.uaService == null)
            {
                await MessageBox.Show(App.Translate("未启动"), state.Name);
                return;
            }
            if (!state.TryBegin()) return;
            try
            {
                await _serverGate.WaitAsync();
                try
                {
                    if (Volatile.Read(ref _stopping) != 0) return;
                    await StopServerCoreAsync(mqtt);
                }
                finally { _serverGate.Release(); }
                await RefreshAsync();
            }
            finally { state.End(); }
        }

        /// <summary>手动停止和退出共用清理流程。持有生命周期门时先撤销全局引用和事件，再断开服务并释放资源。</summary>
        /// <param name="mqtt">指定需要停止的服务，不影响另一项服务或正常采集。</param>
        private async Task StopServerCoreAsync(bool mqtt)
        {
            var state = mqtt ? MqttServer : UaServer;
            Snet.Model.@interface.IOff? service = mqtt ? GlobalConfigModel.mqttService : GlobalConfigModel.uaService;
            if (service == null) return;
            if (service is MqttServiceOperate mq)
            {
                GlobalConfigModel.mqttService = null;
                mq.OnInfoEventAsync -= MqttService_OnInfoEventAsync;
            }
            else if (service is OpcUaServiceOperate ua)
            {
                GlobalConfigModel.uaService = null;
                ua.OnInfoEventAsync -= UaService_OnInfoEventAsync;
            }
            bool stopped;
            try
            {
                RecordService(state, "服务停止");
                stopped = await BuiltInServiceLifecycle.StopAsync(service);
            }
            catch (Exception ex)
            {
                stopped = false;
                LogHelper.Error($"[ {state.Name} ] {App.Translate("服务端停止失败")} ({ex.GetType().Name})", foldername: "msg");
            }
            state.SetRunning(stopped ? null : false, "服务端停止失败");
            string key = stopped ? (mqtt ? "MQTT 服务已停止" : "OPC UA 服务已停止") : "服务端停止失败";
            await ShowServiceAsync(state, key, isError: !stopped);
        }

        /// <summary>客户端连接和鉴权结果只写入服务日志，不据此将整个 MQTT 服务标为故障。</summary>
        private Task MqttService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
            ShowAsync(ConsoleLogFormatter.Service("MqttService", e.Status, e.ToJson(true)), MqttServer.Id, MqttServer.Name, !e.Status);

        /// <summary>桥接设备读写错误保留在 OPC UA 日志，不等同于服务停止。</summary>
        private Task UaService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
            ShowAsync(ConsoleLogFormatter.Service("OpcUaService", e.Status, e.ToJson(true)), UaServer.Id, UaServer.Name, !e.Status);

        /// <summary>
        /// 刷新
        /// </summary>
        public IAsyncRelayCommand Refresh => refresh ??= new AsyncRelayCommand(GlobalConfigModel.RefreshAsyncFunc ??= RefreshAsync);
        private IAsyncRelayCommand? refresh;
        /// <summary>串行同步设备集合；等待前后检查退出状态，避免多个刷新创建同一设备或在关闭后启动设备。</summary>
        public Task RefreshAsync() => OnDispatcherAsync(RefreshCoreAsync);

        /// <summary>在集合所属线程读取各设备的累计秒数。界面繁忙时按实际记录器取值，不补排错过的刷新。</summary>
        private void RefreshCollectTimes(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _stopping) != 0) return;
            foreach (var device in Devices)
            {
                if (device.DataContext is not ConsoleDeviceModel model) continue;
                try { model.RefreshCollectTime(); }
                catch (Exception ex) { LogHelper.Error($"设备时长刷新失败: {ex.Message}"); }
            }
        }

        /// <summary>设备集合和托盘均归属界面线程，后台调用必须先切回调度器再读写集合。</summary>
        private async Task RefreshCoreAsync()
        {
            if (Volatile.Read(ref _stopping) != 0) return;
            await _refreshGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref _stopping) != 0) return;
                List<IProjectTreeViewModel> devices = GlobalConfigModel.ProjectDict.GetAllDeviceNodes();
                await ShowAsync(devices.Count + " " + App.Translate("台设备已成功加载"));
                await SyncDevicesAsync(devices, Devices);
            }
            finally
            {
                // 初始化中途失败时也可能已经加入部分设备，退出期间则不得重新启动计时器。
                _collectTimeTimer.IsEnabled = Volatile.Read(ref _stopping) == 0 && Devices.Count != 0;
                _refreshGate.Release();
            }
        }

        /// <summary>
        /// 同步设备集合（正向创建 / 更新 + 反向移除）
        /// </summary>
        /// <param name="sourceDevices">项目树中的设备节点</param>
        /// <param name="uiDevices">UI 显示的设备集合</param>
        private async Task SyncDevicesAsync(
            List<IProjectTreeViewModel> sourceDevices,
            ObservableCollection<ConsoleDevice> uiDevices)
        {
            if (sourceDevices == null || uiDevices == null)
                return;

            // 刷新门已保证当前界面独占同步流程。按配置标识复用模型，避免重复查找和创建同一设备。
            var deviceMap = new Dictionary<string, ConsoleDeviceModel>(uiDevices.Count, StringComparer.Ordinal);
            var changes = new HashSet<ConsoleDeviceModel>();
            foreach (var device in uiDevices)
                if (device.DataContext is ConsoleDeviceModel model)
                    deviceMap.TryAdd(model.ToString(), model);

            // 批量设备共用版本索引。版本信息仅用于展示，清单读取失败不应阻塞采集或设备释放。
            IReadOnlyDictionary<string, string>? versions = null;
            if (sourceDevices.Count != 0)
            {
                try { versions = PluginHandlerCore.GetPluginVersions(GlobalConfigModel.UI_PluginListConfigPath); }
                catch (Exception ex) { LogHelper.Error(ex.Message, foldername: "msg"); }
            }
            var duplicatePaths = ProjectHandlerCore.GetDuplicateDevicePaths(sourceDevices);
            var validGuids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in sourceDevices)
            {
                if (Volatile.Read(ref _stopping) != 0) return;
                string guid = item.DaqDetails.Guid;
                if (!validGuids.Add(guid))
                    continue;

                // 绑定稳定标识，多个设备使用同一转发插件时仍可独立节流、检索和定位。
                string version = versions?.GetValueOrDefault(item.DaqDetails.Name, "-") ?? "-";
                string hierarchy = item.GetHierarchyPath();
                Task Report(PluginConfigModel plugin, BaseModel result) => ResultAsync(guid, hierarchy, plugin, result);
                Task Write(string message) => ShowAsync(message, guid, hierarchy);

                if (deviceMap.TryGetValue(guid, out var existing))
                {
                    var previous = existing.CurrentGraph;
                    // 仅调整转发目标时复用采集图，另核对转发签名以使托盘中的旧采样及时失效。
                    var forwarding = existing.ForwardingSignature;
                    await existing.SettingsAsync(item, Report, Write, duplicatePaths, version, globalToken.Token);
                    if (previous != existing.CurrentGraph || forwarding != existing.ForwardingSignature) changes.Add(existing);
                    continue;
                }

                var device = new ConsoleDevice();
                if (device.DataContext is not ConsoleDeviceModel model)
                    throw new InvalidOperationException(nameof(ConsoleDeviceModel));

                try
                {
                    await model.SettingsAsync(item, Report, Write, duplicatePaths, version, globalToken.Token);
                    uiDevices.Add(device);
                    deviceMap.TryAdd(guid, model);
                }
                catch
                {
                    // 构造函数已订阅语言事件，初始化失败时也必须解除。
                    await model.DisposeAsync();
                    throw;
                }
            }

            // 移除已失效或重复的卡片，仅释放不再使用的模型。
            for (int index = uiDevices.Count - 1; index >= 0; index--)
            {
                if (uiDevices[index].DataContext is ConsoleDeviceModel model)
                {
                    var guid = model.ToString();
                    if (validGuids.Contains(guid) && ReferenceEquals(deviceMap[guid], model))
                        continue;
                    await model.DisposeAsync();
                }
                uiDevices.RemoveAt(index);
            }

            // 复用同一批模型并按卡片顺序发布。无变化的刷新不重建来源；就地改名或修改转发关系也需通知托盘。
            var tray = GlobalConfigModel.TrayDevices;
            for (int i = 0; i < uiDevices.Count; i++)
            {
                var model = (ConsoleDeviceModel)uiDevices[i].DataContext;
                if (i == tray.Count) tray.Add(model);
                else if (tray[i] != model || changes.Contains(model)) tray[i] = model;
            }
            while (tray.Count > uiDevices.Count) tray.RemoveAt(tray.Count - 1);
        }


        /// <summary>
        /// 失败消息节流缓存（相同设备+消息在 1 秒窗口内只显示一次）<br/>
        /// 防止 MQ/采集持续失败时消息洪峰刷屏界面并持续写日志
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _errorThrottle = new();

        /// <summary>
        /// 设备结果信息
        /// </summary>
        /// <param name="deviceId">实际发起操作的设备标识。</param>
        /// <param name="hierarchy">设备完整路径。</param>
        /// <param name="model">采集或转发插件配置。</param>
        /// <param name="result">插件操作结果。</param>
        private async Task ResultAsync(string deviceId, string hierarchy, PluginConfigModel model, BaseModel result)
        {
            if (!result.Status)
            {
                string msg = ConsoleLogFormatter.Format(result.Time, $"[ {model.Type} ] {result.Message}", "Error");
                string key = $"{deviceId}|{model.Guid}|{result.Message}";
                long now = DateTime.UtcNow.Ticks;
                if (_errorThrottle.TryGetValue(key, out long last))
                {
                    if (now - last < TimeSpan.TicksPerSecond)
                        return;
                }
                _errorThrottle[key] = now;
                if (_errorThrottle.Count > 1000)
                    _errorThrottle.Clear();  // 防止失败消息种类过多时字典本身无限增长

                GlobalConfigModel.TrayNotices.RecordLog(deviceId, hierarchy, $"[ {model.Type} ] {result.Message}",
                    model.Type == Snet.Model.@enum.PluginType.Mq ? model.Guid : null, isError: true);
                await uiMessage.ShowAsync(msg, withTime: false);
                LogHelper.Error(msg, foldername: "msg");
            }
        }

        /// <summary>
        /// 界面显示信息
        /// </summary>
        /// <param name="message">控制台原有消息。</param>
        /// <param name="id">可选的服务或设备标识。</param>
        /// <param name="name">显示名称或层级。</param>
        /// <param name="isError">明确失败的事件同步进入异常日志。</param>
        private Task ShowAsync(string message, string? id = null, string? name = null, bool isError = false)
        {
            GlobalConfigModel.TrayNotices.RecordLog(id, name, message, isError: isError);
            return WriteMessageAsync(message);
        }

        /// <summary>向控制台和本机日志输出相同时间戳的消息，不重复追加托盘记录。</summary>
        private async Task WriteMessageAsync(string message)
        {
            string msg = ConsoleLogFormatter.Format(DateTime.Now, message);
            await uiMessage.ShowAsync(msg, withTime: false);
            LogHelper.Info(msg, foldername: "msg");
        }


        /// <summary>
        /// 初始化
        /// </summary>
        /// <returns></returns>
        private async Task InitAsync()
        {
            // 界面消息处理
            uiMessage.OnInfoEventAsync += UiMessage_OnInfoEventAsync;
            await uiMessage.StartAsync();
            globalToken.Token.ThrowIfCancellationRequested();

            // 图表操作
            chartOperate = ChartOperate.Instance(new()
            {
                ChartControl = ChartControl,
                LineAdjust = true,
                HideGrid = true
            });
            chartOperate.On();
            chartOperate.Create(new() { SN = "Cpu", Title = MonitorChart.CpuLabel, TitleEN = "Cpu", Color = MonitorChart.CpuColor });
            chartOperate.Create(new() { SN = "Gpu", Title = MonitorChart.GpuLabel, TitleEN = "Gpu", Color = MonitorChart.GpuColor });
            chartOperate.Create(new() { SN = "RAM", Title = MonitorChart.RamLabel, TitleEN = "RAM", Color = MonitorChart.RamColor });

            // 系统监控
            systemMonitoring = SystemMonitoring.Instance();

            // 更新系统检测值
            _monitorTask = UpdateSystemMonitoringValueAsync(systemMonitoring, globalToken.Token);

            //OPCUA服务端启动
            await ConfigureServerAsync(mqtt: false, start: true, interactive: false);
            globalToken.Token.ThrowIfCancellationRequested();

            //Mqtt服务端启动
            await ConfigureServerAsync(mqtt: true, start: true, interactive: false);
            globalToken.Token.ThrowIfCancellationRequested();

            //赋值插件信息
            GlobalConfigModel.RefreshAsyncFunc = RefreshAsync;

            //刷新
            await RefreshAsync();
        }
        #endregion
        /// <summary>把信息处理器事件转换为绑定文本；命名委托用于退出时准确退订。</summary>
        private Task UiMessage_OnInfoEventAsync(object? sender, EventInfoResult e)
        {
            Info = e.Message ?? string.Empty;
            return Task.CompletedTask;
        }

        /// <summary>同步容器兼容入口只启动并观察清理；正常应用退出必须先等待 DisposeAsync。</summary>
        public void Dispose()
        {
            _ = DisposeAsync().AsTask().ContinueWith(task => LogHelper.Error($"控制台退出清理失败: {task.Exception}"),
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>进入终态并共同等待初始化、采样、设备及服务端的释放；UI 调用须异步等待，以允许已排队绘图完成。</summary>
        public ValueTask DisposeAsync()
        {
            lock (_disposalGate)
            {
                Volatile.Write(ref _stopping, 1);
                return new ValueTask(_disposalTask ??= OnDispatcherAsync(DisposeCoreAsync));
            }
        }

        /// <summary>取消后台采样后逐项清理；一个插件异常不阻止其余设备或服务端退出。</summary>
        private async Task DisposeCoreAsync()
        {
            await Task.Yield();
            _collectTimeTimer.Stop();
            _collectTimeTimer.Tick -= RefreshCollectTimes;
            async Task ReleaseAsync(Func<Task> action)
            {
                try { await action(); }
                catch (Exception ex) { LogHelper.Error($"控制台资源清理失败: {ex.Message}"); }
            }
            globalToken.Cancel();
            await _initializationTask;
            if (_monitorTask is not null) await ReleaseAsync(() => _monitorTask);
            await _refreshGate.WaitAsync();
            try
            {
                foreach (var device in Devices.ToArray())
                    if (device.DataContext is ConsoleDeviceModel model)
                        await ReleaseAsync(() => model.DisposeAsync().AsTask());
                Devices.Clear();
                GlobalConfigModel.TrayDevices.Clear();
                if (GlobalConfigModel.ActiveConsole == this) GlobalConfigModel.ActiveConsole = null;
                if (GlobalConfigModel.RefreshAsyncFunc == RefreshAsync) GlobalConfigModel.RefreshAsyncFunc = null;
            }
            finally { _refreshGate.Release(); }
            await _serverGate.WaitAsync();
            try
            {
                await ReleaseAsync(() => StopServerCoreAsync(mqtt: true));
                await ReleaseAsync(() => StopServerCoreAsync(mqtt: false));
            }
            finally { _serverGate.Release(); }
            if (chartOperate is not null) await ReleaseAsync(() => chartOperate.DisposeAsync().AsTask());
            systemMonitoring?.Dispose();
            uiMessage.OnInfoEventAsync -= UiMessage_OnInfoEventAsync;
            await ReleaseAsync(() => uiMessage.DisposeAsync().AsTask());
            globalToken.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
