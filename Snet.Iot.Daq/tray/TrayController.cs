using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.view;
using Snet.Iot.Daq.viewModel;
using DialogHost = MaterialDesignThemes.Wpf.DialogHost;
using Snet.Log;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Dialog = Snet.Windows.Controls.message.MessageBox;
using static Snet.Iot.Daq.App;

namespace Snet.Iot.Daq.tray;

/// <summary>管理一次主窗口会话的采样、通知和菜单命令，托盘不持有任何插件或独立设备连接。</summary>
internal sealed class TrayController : IDisposable
{
    private readonly MainWindow _window;
    private readonly TrayMenu _menu;
    private readonly TrayIconHost _host;
    private readonly TrayMonitor _monitor = new();
    private readonly TrayNoticeTracker _tracker = GlobalConfigModel.TrayNotices;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>只观察当前控制台会话的两个轻量状态对象，不在托盘重建或持有驱动。</summary>
    private ConsoleModel? _observed;
    private TrayLogWindow? _logs;
    private Task _sampling = Task.CompletedTask;
    /// <summary>同时只接受一个会改变配置、设备状态或窗口生命周期的操作。</summary>
    private bool _busy;
    private bool _disposed;
    private bool _exiting;
    /// <summary>确认前主窗口处于后台时，关闭结果框后回到原状态。</summary>
    private bool _restoreHidden;
    /// <summary>批量任务执行中收到退出请求时，当前设备收尾后不再派发新操作。</summary>
    private bool _batch;
    private bool _exitRequested;
    /// <summary>控制台设备配置变更时递增，仅在下次采样完成后更新日志筛选，避免每秒重建万台来源。</summary>
    private long _configuration;
    private long _publishedConfiguration;

    /// <summary>只在完整保存成功后替换当前偏好，失败保留原行为。</summary>
    internal TrayPreferences Preferences { get; private set; }

    /// <summary>主窗口句柄就绪后构造，使用现有主题的菜单资源及同一个运行记录器。</summary>
    internal TrayController(MainWindow window, ContextMenu root)
    {
        _window = window;
        Preferences = TrayPreferences.Load(Warn);
        _menu = new TrayMenu(root, _tracker, (action, id) =>
            action == TrayAction.Exit ? RequestExitAsync() : ExecuteAsync(action, id), SaveAsync, Warn);
        _host = new TrayIconHost(window, root, window.RestoreFromTray, Build, Warn, () => OpenLog(null, TrayLogKind.Live));
        ObserveServices(GlobalConfigModel.ActiveConsole);
        _timer.Tick += OnTick;
        GlobalConfigModel.TrayDevices.CollectionChanged += OnDevicesChanged;
    }

    /// <summary>通知只变更代数，不枚举设备，不触发界面排版。</summary>
    private void OnDevicesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        Interlocked.Increment(ref _configuration);

    /// <summary>启动单路采样。注册不成功时保留主窗口及运行记录。</summary>
    internal bool Start()
    {
        bool registered = _host.EnsureRegistered();
        _timer.Start();
        OnTick(this, EventArgs.Empty);
        return registered;
    }

    /// <summary>退出或确认中保留窗口，系统托盘失效时不允许隐藏。</summary>
    internal bool CanHide() => !_busy && !_disposed && _host.EnsureRegistered();

    /// <summary>菜单按打开时的语言与运行状态生成。关闭期间不维护菜单树。</summary>
    private void Build()
    {
        if (_disposed || _exiting) return;
        var console = GlobalConfigModel.ActiveConsole;
        ObserveServices(console);
        _menu.Build(Preferences, console?.MqttServer, console?.UaServer, !_busy && console != null);
    }

    /// <summary>控制台会话切换或退出时成对解除订阅，避免旧页面覆盖新会话状态。</summary>
    private void ObserveServices(ConsoleModel? console)
    {
        if (ReferenceEquals(_observed, console)) return;
        // 会话被替换后，旧菜单中的服务命令不能再作用于新实例。
        _menu.InvalidateSession();
        if (_observed != null)
        {
            _observed.MqttServer.PropertyChanged -= ServiceChanged;
            _observed.UaServer.PropertyChanged -= ServiceChanged;
        }
        _observed = console;
        if (console == null) return;
        console.MqttServer.PropertyChanged += ServiceChanged;
        console.UaServer.PropertyChanged += ServiceChanged;
    }

    /// <summary>服务启停不等待下一轮设备统计，直接更新图标和已展开的菜单。告警仍由单路采样确认。</summary>
    private void ServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ConsoleServiceState.Running) or nameof(ConsoleServiceState.IsBusy)
            or nameof(ConsoleServiceState.Error) or nameof(ConsoleServiceState.Port) or nameof(ConsoleServiceState.PendingPort))) return;
        if (!_window.Dispatcher.CheckAccess())
        {
            // 驱动或后台恢复流程也可能发布状态。切回窗口线程后重新核对事件归属。
            if (!_window.Dispatcher.HasShutdownStarted) _window.Dispatcher.InvokeAsync(() => ServiceChanged(sender, e));
            return;
        }
        if (_disposed || _exiting || _observed == null ||
            (sender != _observed.MqttServer && sender != _observed.UaServer)) return;
        Present(_tracker.Frame);
    }

    /// <summary>使用此刻的服务状态，防止较早启动的后台采样覆盖刚完成的启停结果。</summary>
    private void Present(TraySnapshot frame, bool devicesChanged = false)
    {
        var failure = _observed?.MqttRunning == false || _observed?.UaRunning == false;
        _host.Update(TrayMenu.Summary(frame, failure), Preferences.DynamicIcon ? TrayMenu.Badge(frame, failure) : null);
        _menu.Refresh(frame, !_busy && _observed != null, devicesChanged);
    }

    /// <summary>后台采样慢于周期时跳过该帧，避免排队和计数器交错。</summary>
    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed && !_exiting && _sampling.IsCompleted)
            _sampling = SampleAsync();
    }

    /// <summary>在 Dispatcher 复制成员引用，后台读取只读计数、合并共享目标和归并通知，最后仅更新可见项。</summary>
    private async Task SampleAsync()
    {
        try
        {
            long configuration = Volatile.Read(ref _configuration);
            var models = GlobalConfigModel.TrayDevices.ToArray();
            var console = GlobalConfigModel.ActiveConsole;
            ObserveServices(console);
            var options = Preferences;
            var notices = await Task.Run(() =>
            {
                var frame = _monitor.Sample(models.Select(model => model.TraySnapshot()));
                // 聚合万台设备期间项目可能已重新加载。过期帧不能先写入告警或覆盖供菜单读取的快照。
                if (configuration != Volatile.Read(ref _configuration) || Volatile.Read(ref _disposed)) return null;
                return _tracker.Sample(frame, console?.MqttRunning, console?.UaRunning, n => Enabled(options, n), DateTimeOffset.Now);
            });
            if (_disposed || _exiting || notices == null || configuration != _configuration ||
                console != GlobalConfigModel.ActiveConsole) return;
            bool devicesChanged = configuration != _publishedConfiguration;
            Present(_tracker.Frame, devicesChanged);
            if (devicesChanged)
            {
                _publishedConfiguration = configuration;
                _logs?.RefreshSources();
            }
            if (notices.Length != 0 && options == Preferences && _tracker.MutedUntil is null)
            {
                // 同一时间窗只产生一次系统提示；所有设备、目标的原始记录可在日志中查看。
                var first = notices[0];
                string message = TrayMenu.Detail(first, DateTimeOffset.Now);
                if (notices.Length > 1)
                    message += Environment.NewLine + string.Format(Translate("共 {0} 条事件，涉及 {1} 个来源"), notices.Length,
                        notices.Select(n => n.DeviceId).Distinct().Count());
                _host.ShowNotice("Snet.Iot.Daq", message, !first.Recovered && first.Kind is not (TrayNoticeKind.Start or TrayNoticeKind.Stop));
            }
        }
        catch (Exception ex) { Warn(ex.Message); }
    }

    /// <summary>分类开关只影响系统气泡，不影响故障状态、恢复计时及日志。</summary>
    internal static bool Enabled(TrayPreferences p, TrayNotice e) => p.Notifications && (e.Kind switch
    {
        TrayNoticeKind.Connection => e.Recovered ? p.NotifyDaqRecovery : p.NotifyDaqFailure,
        TrayNoticeKind.Forwarding => e.Recovered ? p.NotifyMqRecovery : p.NotifyMqFailure,
        TrayNoticeKind.Point => p.NotifyQuality,
        TrayNoticeKind.Service => p.NotifyServiceFailure,
        _ => p.NotifyStartStop
    });

    /// <summary>不在 Shell 回调中阻塞或弹出模态窗口，诊断信息同步进入异常日志。</summary>
    private void Warn(string message)
    {
        _tracker.RecordLog(null, "Snet.Iot.Daq", message, isError: true);
        LogHelper.Error(message, foldername: "msg");
    }

    /// <summary>偏好和命令共用同一操作门，防止交叉保存覆盖已完成的设置。</summary>
    private Task SaveAsync(TrayPreferences next) => RunAsync(async () =>
    {
        await next.SaveAsync(Preferences);
        Preferences = next;
        _menu.ApplyPreferences(next);
        OnTick(this, EventArgs.Empty);
    });

    /// <summary>主窗口关闭、快捷命令与菜单均通过此入口退出。</summary>
    internal Task RequestExitAsync()
    {
        if (_batch)
        {
            _exitRequested = true;
            return Task.CompletedTask;
        }
        return ExecuteAsync(TrayAction.Exit, null);
    }

    /// <summary>仅接收本会话的服务操作，日志窗口、暂停确认及弹窗互斥均沿用托盘入口。</summary>
    internal Task ExecuteServiceAsync(TrayAction action, ConsoleServiceState service)
    {
        var console = GlobalConfigModel.ActiveConsole;
        if (console == null || (service != console.MqttServer && service != console.UaServer) ||
            action is not (TrayAction.StartService or TrayAction.StopService or TrayAction.EditService or TrayAction.Logs))
            return Task.CompletedTask;
        return ExecuteAsync(action, service.Id, console);
    }

    /// <summary>串行执行托盘操作。先让菜单关闭，再进入对话框或打开图谱。</summary>
    private Task ExecuteAsync(TrayAction action, string? id, ConsoleModel? owner = null) => RunAsync(async () =>
    {
        var console = GlobalConfigModel.ActiveConsole;
        // 控制台入口排队期间可能已切换会话，不把旧窗口的请求转交给新服务。
        if (owner != null && owner != console) return;
        switch (action)
        {
            case TrayAction.Show: _window.RestoreFromTray(); break;
            case TrayAction.Graph: OpenGraph(id); break;
            case TrayAction.Logs: OpenLog(id, TrayLogKind.Live); break;
            case TrayAction.Faults: OpenLog(id, TrayLogKind.Fault); break;
            case TrayAction.Recoveries: OpenLog(id, TrayLogKind.Recovery); break;
            case TrayAction.Copy:
                Clipboard.SetText(TrayMenu.Summary(_tracker.Frame, console?.MqttRunning == false || console?.UaRunning == false));
                break;
            case TrayAction.Folder:
                var config = LogHelper.Get();
                var path = Path.GetFullPath(Path.Combine(config.FileLocation, config.FolderName));
                Directory.CreateDirectory(path);
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
                break;
            case TrayAction.Start: await OperateAsync(TrayOperation.Start, id); break;
            case TrayAction.Stop: await OperateAsync(TrayOperation.Stop, id); break;
            case TrayAction.Retry: await OperateAsync(TrayOperation.Retry, id); break;
            case TrayAction.Refresh:
                if (console != null && await ConfirmAsync(Translate("确定刷新设备配置吗？已修改的设备可能重新连接。")) && console == GlobalConfigModel.ActiveConsole)
                    await console.RefreshAsync();
                break;
            case TrayAction.StartService:
            case TrayAction.StopService:
            case TrayAction.EditService:
                if (console != null && (id == console.MqttServer.Id || id == console.UaServer.Id))
                    await ServiceAsync(console, id == console.MqttServer.Id ? console.MqttServer : console.UaServer, action);
                break;
            case TrayAction.Exit:
                if (Preferences.ConfirmExit && !await ConfirmAsync(string.Format(Translate("退出将停止采集和内置服务。正在运行的采集设备有 {0} 台，确定退出吗？"), _tracker.Frame.Running))) return;
                _exiting = true;
                try
                {
                    await _sampling;
                    await ((MainWindowModel)_window.DataContext).ShutdownAsync();
                }
                finally { _exiting = false; }
                break;
        }
    });

    /// <summary>所有异步菜单回调都有观察者。失败保留完整本地记录并提醒用户，操作结束后解除互斥。</summary>
    private async Task RunAsync(Func<Task> operation)
    {
        if (_disposed || _exiting) return;
        if (_busy)
        {
            if (DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) _window.RestoreFromTray();
            return;
        }
        _busy = true;
        _restoreHidden = false;
        try
        {
            _menu.Refresh(_tracker.Frame, false);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!_disposed) await operation();
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
            if (!_disposed)
            {
                _window.RestoreFromTray();
                if (!DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag))
                    await Dialog.Show(ex.Message, Translate("操作失败"));
            }
        }
        finally
        {
            _busy = false;
            _batch = false;
            // 操作等待期间重新打开的菜单最初不可用，完成后立即恢复，不要求用户关闭再打开。
            if (!_disposed && !_exiting) _menu.Refresh(_tracker.Frame, GlobalConfigModel.ActiveConsole != null);
            if (_exitRequested)
            {
                _exitRequested = false;
                await RequestExitAsync();
            }
            else if (_restoreHidden && !_disposed && !_exiting && !_window.IsForceClose)
                _window.HideToTray();
        }
    }

    /// <summary>只在确认期间唤回隐藏窗口，用户取消时恢复原先的后台运行方式。</summary>
    private async Task<bool> ConfirmAsync(string text)
    {
        bool hidden = !_window.IsVisible;
        _window.RestoreFromTray();
        // 控制台可能已有未提交的编辑器。仅唤回它，不能覆盖其参数或在同一 DialogHost 上叠加对话框。
        if (DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return false;
        bool accepted = await Dialog.Show(text, Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OKCancel,
            Windows.Controls.@enum.MessageBoxImage.Question);
        _restoreHidden = hidden;
        return accepted;
    }

    /// <summary>使用控制台既有配置编辑器、服务生命周期门与停机后的设备刷新逻辑。</summary>
    private async Task ServiceAsync(ConsoleModel console, ConsoleServiceState service, TrayAction action)
    {
        // 确认期间插件替换可能先停再启同一服务。与 Web 一样，旧确认不授权停止新启动的实例。
        var changedAt = service.ChangedAt;
        bool CanRun() => !_disposed && !_exiting && !service.IsBusy && console == GlobalConfigModel.ActiveConsole &&
            (action == TrayAction.EditService || (action == TrayAction.StopService) == (service.Running == true));

        if (!CanRun()) return;
        if (action == TrayAction.StopService)
        {
            if (!await ConfirmAsync(string.Format(Translate("停止 {0} 将断开客户端并中断相关转发，确定继续吗？"), service.Name))) return;
            if (CanRun() && changedAt != service.ChangedAt)
            {
                await Dialog.Show(Translate("服务已重新启动，请重新确认停止操作。"), service.Name);
                return;
            }
        }
        else
        {
            _window.RestoreFromTray();
            if (DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) return;
        }

        if (!CanRun()) return;
        bool mqtt = service == console.MqttServer;
        var command = action switch
        {
            TrayAction.EditService => mqtt ? console.MqttServerUpdate : console.OpcUaServerUpdate,
            TrayAction.StopService => mqtt ? console.MqttServerStop : console.OpcUaServerStop,
            _ => mqtt ? console.MqttServerStart : console.OpcUaServerStart
        };
        if (command.CanExecute(null)) await command.ExecuteAsync(null);
    }

    /// <summary>固定用户确认的设备集合；逐台在设备自身的操作门中重新校验。一次只执行一个驱动操作，不并发冲击现场。</summary>
    private async Task OperateAsync(TrayOperation operation, string? id)
    {
        var models = GlobalConfigModel.TrayDevices.ToArray();
        var selected = await Task.Run(() => models.Where(m => (id == null || m.GraphId == id)
            && TraySelection.CanExecute(m.TraySnapshot(), operation)).ToArray());
        if (selected.Length == 0 || _disposed) return;
        if ((id == null || operation != TrayOperation.Start) &&
            !await ConfirmAsync(string.Format(Translate("确定执行“{0}”吗？将影响 {1} 台设备。"), TrayMenu.OperationName(operation, id == null), selected.Length))) return;

        _batch = id == null;
        int completed = 0, failed = 0;
        foreach (var device in selected)
        {
            if (_disposed || _exiting || _exitRequested) break;
            try
            {
                if (!await device.TryTrayOperationAsync(operation)) continue;
                if (device.IsRun == (operation != TrayOperation.Stop)) completed++;
                else failed++;
            }
            catch (Exception ex)
            {
                failed++;
                _tracker.RecordLog(device.GraphId, device.DeviceHierarchyToolTip, ex.Message, isError: true);
            }
            // 某些内存驱动同步完成，定期让出 Dispatcher 处理输入和窗口重绘。
            if ((completed + failed) % 8 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
        }
        var message = string.Format(Translate("{0}完成，成功 {1} 台，失败 {2} 台，跳过 {3} 台"),
            TrayMenu.OperationName(operation, id == null), completed, failed, selected.Length - completed - failed);
        _tracker.RecordLog(null, "Snet.Iot.Daq", message, isError: failed != 0);
        if (!_disposed && !_exitRequested && (failed != 0 || id == null))
        {
            _window.RestoreFromTray();
            if (!DialogHost.IsDialogOpen(GlobalConfigModel.DialogHostTag)) await Dialog.Show(message, Translate("结果"));
        }
    }

    /// <summary>托盘直接打开图谱；隐藏状态不闪现主窗口，设备被删除时不会误入全局图谱。</summary>
    private void OpenGraph(string? id)
    {
        var device = id == null ? null : GlobalConfigModel.TrayDevices.FirstOrDefault(m => m.GraphId == id);
        if (id != null && device == null) return;
        if (_window.IsVisible) DeviceGraphWindow.Open(_window, device);
        else new DeviceGraphWindow(device) { ShowInTaskbar = true, WindowStartupLocation = WindowStartupLocation.CenterScreen }.ShowDialog();
    }

    /// <summary>重复打开时切换同一日志窗口的筛选条件，避免多份刷新计时器与语言订阅。</summary>
    private void OpenLog(string? id, TrayLogKind kind)
    {
        if (_disposed || _exiting) return;
        if (_logs == null)
        {
            _logs = new TrayLogWindow(_tracker, id, kind);
            _logs.Closed += (_, _) => _logs = null;
            _logs.Show();
        }
        else _logs.SelectDevice(id, kind);
        if (_logs.WindowState == WindowState.Minimized) _logs.WindowState = WindowState.Normal;
        _logs.Activate();
    }

    /// <summary>停止调度，关闭辅助窗口并注销系统资源；晚到的后台采样不会再访问窗口。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Volatile.Write(ref _disposed, true);
        _timer.Stop();
        _timer.Tick -= OnTick;
        GlobalConfigModel.TrayDevices.CollectionChanged -= OnDevicesChanged;
        ObserveServices(null);
        _logs?.Close();
        _host.Dispose();
    }
}
