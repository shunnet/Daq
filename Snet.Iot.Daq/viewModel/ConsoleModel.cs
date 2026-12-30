using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using ScottPlot.WPF;
using Snet.Core.handler;
using Snet.Iot.Daq.chart;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.mvvm;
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
            GlobalConfigModel.ActiveConsole = this;
            _initializationTask = InitializeObservedAsync();
        }
        #endregion

        /// <summary>初始化、系统采样和清理均由视图模型持有，应用退出时等待任务结束。</summary>
        private readonly Task _initializationTask;
        private Task? _monitorTask;
        private readonly SemaphoreSlim _refreshGate = new(1, 1);
        private readonly SemaphoreSlim _serverGate = new(1, 1);
        private readonly object _disposalGate = new();
        private Task? _disposalTask;
        private int _stopping;

        /// <summary>内置 MQTT 生命周期结果。空值表示尚未启动或已主动停用，客户端连接异常不改变服务状态。</summary>
        internal bool? MqttRunning { get; private set; }

        /// <summary>内置 OPC UA 生命周期结果。设备读取失败由采集侧统计，不误报服务端停机。</summary>
        internal bool? UaRunning { get; private set; }

        /// <summary>观察构造时启动的初始化；错误记录到日志，避免丢弃任务导致异常无人处理。</summary>
        private async Task InitializeObservedAsync()
        {
            try { await InitAsync(); }
            catch (OperationCanceledException) when (globalToken.IsCancellationRequested) { }
            catch (Exception ex) { LogHelper.Error($"控制台初始化失败: {ex.Message}"); }
        }

        #region 监控信息

        private static readonly System.Windows.Media.SolidColorBrush s_cpuBrush = CreateFrozenBrush("#4CAF50");
        private static readonly System.Windows.Media.SolidColorBrush s_gpuBrush = CreateFrozenBrush("#F44336");
        private static readonly System.Windows.Media.SolidColorBrush s_ramBrush = CreateFrozenBrush("#2196F3");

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

                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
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
        public Task MqttServerUpdateAsync() => ConfigureServerAsync(mqtt: true, start: false);

        /// <summary>控制台与托盘共用 MQTT 启动入口。</summary>
        public IAsyncRelayCommand MqttServerStart => p_MqttServerStart ??= new AsyncRelayCommand(MqttServerStartAsync);
        private IAsyncRelayCommand? p_MqttServerStart;
        /// <summary>确认 MQTT 配置后启动。</summary>
        public Task MqttServerStartAsync() => ConfigureServerAsync(mqtt: true, start: true);

        /// <summary>停止本机 MQTT 服务。</summary>
        public IAsyncRelayCommand MqttServerStop => p_MqttServerStop ??= new AsyncRelayCommand(MqttServerStopAsync);
        private IAsyncRelayCommand? p_MqttServerStop;
        /// <summary>先摘除服务引用，再断开连接并刷新设备。</summary>
        public Task MqttServerStopAsync() => StopServerAsync(mqtt: true);

        /// <summary>修改保存的 OPC UA 参数，不中断已连接客户端。</summary>
        public IAsyncRelayCommand OpcUaServerUpdate => p_OpcUaServerUpdate ??= new AsyncRelayCommand(OpcUaServerUpdateAsync);
        private IAsyncRelayCommand? p_OpcUaServerUpdate;
        /// <summary>兼容旧配置中未声明 CloseDaqOnStop 的情况。</summary>
        public Task OpcUaServerUpdateAsync() => ConfigureServerAsync(mqtt: false, start: false);

        /// <summary>控制台与托盘共用 OPC UA 启动入口。</summary>
        public IAsyncRelayCommand OpcUaServerStart => p_OpcUaServerStart ??= new AsyncRelayCommand(OpcUaServerStartAsync);
        private IAsyncRelayCommand? p_OpcUaServerStart;
        /// <summary>确认 OPC UA 配置后启动。</summary>
        public Task OpcUaServerStartAsync() => ConfigureServerAsync(mqtt: false, start: true);

        /// <summary>停止本机 OPC UA 服务。</summary>
        public IAsyncRelayCommand OpcUaServerStop => p_OpcUaServerStop ??= new AsyncRelayCommand(OpcUaServerStopAsync);
        private IAsyncRelayCommand? p_OpcUaServerStop;
        /// <summary>停止服务后刷新设备，不主动重启正常采集。</summary>
        public Task OpcUaServerStopAsync() => StopServerAsync(mqtt: false);

        /// <summary>服务编辑器是共享控件。对话框不持有生命周期门，退出无需等待用户完成编辑。</summary>
        private bool _editingServer;

        /// <summary>读取已保存参数，按需进入编辑器。未确认、损坏或退出中的配置不会写回，也不会按默认端口启动。</summary>
        /// <param name="mqtt">选择 MQTT 或 OPC UA 本地服务。</param>
        /// <param name="start">启动服务；为假时仅保存配置。</param>
        /// <param name="interactive">用户操作时显示编辑器，宿主自动启动只读已有配置。</param>
        private async Task ConfigureServerAsync(bool mqtt, bool start, bool interactive = true)
        {
            if (Volatile.Read(ref _stopping) != 0 || (interactive && _editingServer)) return;
            var path = mqtt ? GlobalConfigModel.MqttServerConfigPath : GlobalConfigModel.UaServerConfigPath;
            var name = mqtt ? "MQTT" : "OPC UA";
            var id = mqtt ? "service:mqtt" : "service:ua";
            bool Running() => mqtt ? GlobalConfigModel.mqttService != null : GlobalConfigModel.uaService != null;
            if (start && Running())
            {
                if (interactive) await MessageBox.Show(App.Translate("已启动"), name);
                return;
            }
            if (interactive && DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return;
            if (interactive) _editingServer = true;
            try
            {
                string? json = File.Exists(path) ? await File.ReadAllTextAsync(path, globalToken.Token) : null;
                if (json == null && (!interactive || !start)) return;
                object? settings = mqtt
                    ? json == null ? new MqttServiceData.Basics() : json.ToJsonEntity<MqttServiceData.Basics>()
                    : json == null ? new OpcUaServiceData.Basics() : json.ToJsonEntity<OpcUaServiceData.Basics>();
                if (settings == null) throw new InvalidDataException(App.Translate(mqtt ? "MQTT 配置无效" : "OPC UA 配置无效"));
                if (settings is OpcUaServiceData.Basics ua) UaForwarding.ApplyPlatformDefaults(ua, json);
                if (interactive)
                {
                    if (Volatile.Read(ref _stopping) != 0 || DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return;
                    GlobalConfigModel.param.SetBasics(settings);
                    if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() != true ||
                        Volatile.Read(ref _stopping) != 0) return;
                    var edited = GlobalConfigModel.param.GetBasics();
                    if (edited?.GetType() != settings.GetType()) return;
                    settings = edited;
                }

                await _serverGate.WaitAsync();
                try
                {
                    if (Volatile.Read(ref _stopping) != 0 || (start && Running())) return;
                    if (interactive) await ProjectHandlerCore.WriteToFileAsync(path, settings.ToJson(true));
                    if (!start || Volatile.Read(ref _stopping) != 0) return;

                    // 未成功启动的服务不发布到全局，设备线程不会拿到处于初始化或释放过程中的对象。
                    if (settings is MqttServiceData.Basics mqttSettings)
                    {
                        var service = MqttServiceOperate.Instance(mqttSettings);
                        service.OnInfoEventAsync += MqttService_OnInfoEventAsync;
                        MqttRunning = await StartServerAsync(service, id, name, () => service.OnInfoEventAsync -= MqttService_OnInfoEventAsync);
                        if (MqttRunning == true) GlobalConfigModel.mqttService = service;
                    }
                    else
                    {
                        var service = OpcUaServiceOperate.Instance((OpcUaServiceData.Basics)settings);
                        service.OnInfoEventAsync += UaService_OnInfoEventAsync;
                        UaRunning = await StartServerAsync(service, id, name, () => service.OnInfoEventAsync -= UaService_OnInfoEventAsync);
                        if (UaRunning == true)
                        {
                            GlobalConfigModel.uaService = service;
                            // 没有新数据的设备也需立即注入，不能等下一次采集事件。
                            foreach (var device in Devices) device.DataContext.GetSource<ConsoleDeviceModel>()?.TriggerUaForwarding();
                        }
                    }
                }
                finally { _serverGate.Release(); }
                if (interactive) await RefreshAsync();
            }
            catch (OperationCanceledException) when (Volatile.Read(ref _stopping) != 0) { }
            catch (Exception ex)
            {
                // 单项服务启动失败不能阻塞另一项服务及采集设备列表初始化。
                if (start && !Running())
                {
                    if (mqtt) MqttRunning = false;
                    else UaRunning = false;
                }
                GlobalConfigModel.TrayNotices.RecordLog(id, name, ex.Message, isError: true);
                LogHelper.Error($"[ {name} ] {ex.Message}", foldername: "msg");
                if (interactive && Volatile.Read(ref _stopping) == 0 && !DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag))
                    await MessageBox.Show(ex.Message, name);
            }
            finally { if (interactive) _editingServer = false; }
        }

        /// <summary>服务启动返回失败或抛错时均解除事件并释放实例，避免下一次重试看到失效的服务。</summary>
        private async Task<bool> StartServerAsync<T>(T service, string id, string name, Action detach)
            where T : Snet.Model.@interface.IOn, IAsyncDisposable
        {
            bool keep = false;
            try
            {
                var result = await service.OnAsync(globalToken.Token);
                await ShowAsync(result.ToJson(true), id, name, !result.Status);
                keep = result.Status && Volatile.Read(ref _stopping) == 0;
                return keep;
            }
            finally
            {
                if (!keep)
                {
                    detach();
                    await service.DisposeAsync();
                }
            }
        }

        /// <summary>停止指定服务。主动停服不计为断线；日志或停机异常也不会遗留失效引用。</summary>
        private async Task StopServerAsync(bool mqtt)
        {
            var name = mqtt ? "MQTT" : "OPC UA";
            var id = mqtt ? "service:mqtt" : "service:ua";
            if (Volatile.Read(ref _stopping) != 0) return;
            if (mqtt ? GlobalConfigModel.mqttService == null : GlobalConfigModel.uaService == null)
            {
                await MessageBox.Show(App.Translate("未启动"), name);
                return;
            }
            await _serverGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref _stopping) != 0) return;
                Snet.Model.@interface.IOff? service = mqtt ? GlobalConfigModel.mqttService : GlobalConfigModel.uaService;
                if (service == null) return;
                if (service is MqttServiceOperate mq)
                {
                    GlobalConfigModel.mqttService = null;
                    MqttRunning = null;
                    mq.OnInfoEventAsync -= MqttService_OnInfoEventAsync;
                }
                else if (service is OpcUaServiceOperate ua)
                {
                    GlobalConfigModel.uaService = null;
                    UaRunning = null;
                    ua.OnInfoEventAsync -= UaService_OnInfoEventAsync;
                }
                try
                {
                    var result = await service.OffAsync();
                    await ShowAsync(result.ToJson(true), id, name, !result.Status);
                }
                finally { await ((IAsyncDisposable)service).DisposeAsync(); }
            }
            finally { _serverGate.Release(); }
            await RefreshAsync();
        }

        /// <summary>客户端连接和鉴权结果只写入服务日志，不据此将整个 MQTT 服务标为故障。</summary>
        private Task MqttService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
            ShowAsync($"[ MqttService ] {e.Status.ToString().ToUpperInvariant()}\r\n{e.ToJson(true)}", "service:mqtt", "MQTT", !e.Status);

        /// <summary>桥接设备读写错误保留在 OPC UA 日志，不等同于服务停止。</summary>
        private Task UaService_OnInfoEventAsync(object? sender, EventInfoResult e) =>
            ShowAsync($"[ OpcUaService ] {e.Status.ToString().ToUpperInvariant()}\r\n{e.ToJson(true)}", "service:ua", "OPC UA", !e.Status);

        /// <summary>
        /// 刷新
        /// </summary>
        public IAsyncRelayCommand Refresh => refresh ??= new AsyncRelayCommand(GlobalConfigModel.RefreshAsyncFunc ??= RefreshAsync);
        private IAsyncRelayCommand? refresh;
        /// <summary>串行同步设备集合；等待前后检查退出状态，避免多个刷新创建同一设备或在关闭后启动设备。</summary>
        public async Task RefreshAsync()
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
            finally { _refreshGate.Release(); }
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
                    await existing.SettingsAsync(item, Report, Write, duplicatePaths, version);
                    continue;
                }

                var device = new ConsoleDevice();
                if (device.DataContext is not ConsoleDeviceModel model)
                    throw new InvalidOperationException(nameof(ConsoleDeviceModel));

                try
                {
                    await model.SettingsAsync(item, Report, Write, duplicatePaths, version);
                    uiDevices.Add(device);
                    deviceMap.Add(guid, model);
                }
                catch
                {
                    // 构造函数已经启动采样并订阅语言事件，初始化失败时也必须解除。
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

            GlobalConfigModel.TrayDevices.Clear();
            foreach (var device in uiDevices)
                if (device.DataContext is ConsoleDeviceModel model)
                    GlobalConfigModel.TrayDevices.Add(model);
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
                string msg = $"[ Error ] {result.Time} : [ {model.Type} ] {result.Message}";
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
        private async Task ShowAsync(string message, string? id = null, string? name = null, bool isError = false)
        {
            GlobalConfigModel.TrayNotices.RecordLog(id, name, message, isError: isError);
            string msg = $"[ Info ] {DateTime.Now} : {message}";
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
            chartOperate.Create(new() { SN = "Cpu", Title = "处理器", TitleEN = "Cpu", Color = "#4CAF50" });
            chartOperate.Create(new() { SN = "Gpu", Title = "显卡", TitleEN = "Gpu", Color = "#F44336" });
            chartOperate.Create(new() { SN = "RAM", Title = "内存", TitleEN = "RAM", Color = "#2196F3" });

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
                return new ValueTask(_disposalTask ??= DisposeCoreAsync());
            }
        }

        /// <summary>取消后台采样后逐项清理；一个插件异常不阻止其余设备或服务端退出。</summary>
        private async Task DisposeCoreAsync()
        {
            await Task.Yield();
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
                var mqtt = GlobalConfigModel.mqttService;
                var ua = GlobalConfigModel.uaService;
                GlobalConfigModel.mqttService = null;
                GlobalConfigModel.uaService = null;
                if (mqtt is not null)
                {
                    mqtt.OnInfoEventAsync -= MqttService_OnInfoEventAsync;
                    await ReleaseAsync(async () => { try { await mqtt.OffAsync(); } finally { await mqtt.DisposeAsync(); } });
                }
                if (ua is not null)
                {
                    ua.OnInfoEventAsync -= UaService_OnInfoEventAsync;
                    await ReleaseAsync(async () => { try { await ua.OffAsync(); } finally { await ua.DisposeAsync(); } });
                }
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
