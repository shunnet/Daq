using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.viewModel;
using System.Windows.Controls;
using Ui = Wpf.Ui.Controls;
using Symbol = Wpf.Ui.Controls.SymbolRegular;
using static Snet.Iot.Daq.App;

namespace Snet.Iot.Daq.tray;

/// <summary>管理命令、服务状态与偏好入口，复用控制台的操作范围和资源词条。</summary>
internal sealed partial class TrayMenu
{
    /// <summary>服务状态来自启动和停止结果，主动停止和启动失败分开展示。</summary>
    private void Services(ItemCollection list)
    {
        AddService(_mqtt);
        AddService(_ua);

        void AddService(ConsoleServiceState? service)
        {
            if (service == null) return;
            list.Add(Live(Branch(Symbol.PlugConnected20, service.Name, children =>
            {
                // 菜单展开后仍可能发生自动启动。原位更新文案、图标和命令，不打断键盘焦点。
                var toggle = Item(Symbol.Play20, "", () => _execute(service.ToggleAction, service.Id));
                var edit = Command(Symbol.Settings20, Translate("修改配置"), TrayAction.EditService, service.Id);
                children.Add(Live(toggle, () =>
                {
                    toggle.IsEnabled = edit.IsEnabled = _ready && !service.IsBusy;
                    ((Ui.SymbolIcon)toggle.Icon).Symbol = service.ActionIcon;
                    return service.ActionText;
                }));
                children.Add(edit);
                children.Add(Command(Symbol.DocumentText20, Translate("运行日志"), TrayAction.Logs, service.Id));
            }), () =>
            {
                // 仅使用共享状态中的实际监听端口，保存但未生效的端口保留在详情提示中。
                var port = service.Port is int number ? $" · {number}" : "";
                return $"{service.Name}{port}    {(service.IsBusy ? service.ActionText : service.StatusText)}";
            }));
        }
    }

    /// <summary>运行、异常、恢复记录共用同一日志窗体，保留当前来源筛选语义。</summary>
    private void Logs(ItemCollection list)
    {
        list.Add(Command(Symbol.TextBulletListLtr20, Translate("实时日志"), TrayAction.Logs));
        list.Add(Command(Symbol.Warning20, Translate("异常日志"), TrayAction.Faults));
        list.Add(Command(Symbol.CheckmarkCircle20, Translate("恢复记录"), TrayAction.Recoveries));
        list.Add(Divider());
        list.Add(Command(Symbol.Folder20, Translate("打开日志目录"), TrayAction.Folder));
        list.Add(Command(Symbol.Copy20, Translate("复制运行摘要"), TrayAction.Copy));
    }

    /// <summary>刷新配置不等同于重启。控制台将按签名复用未改变的设备。</summary>
    private void Batch(ItemCollection list)
    {
        Operations(list, null);
        list.Add(Divider());
        var refresh = Command(Symbol.ArrowClockwise20, "", TrayAction.Refresh);
        list.Add(Live(refresh, () =>
        {
            refresh.IsEnabled = _ready;
            return Translate("刷新配置");
        }));
    }

    /// <summary>根据同一套控制条件提供单台或批量菜单；点击时重新核实范围。</summary>
    private void Operations(ItemCollection list, TrayDevice? device)
    {
        Add(TrayOperation.Start, Symbol.Play20, TrayAction.Start);
        Add(TrayOperation.Stop, Symbol.Stop20, TrayAction.Stop);
        Add(TrayOperation.Retry, Symbol.ArrowClockwise20, TrayAction.Retry);

        void Add(TrayOperation op, Symbol symbol, TrayAction action)
        {
            int Count() => device == null ? op switch
            {
                TrayOperation.Start => _frame.Devices.Count - _frame.Running,
                TrayOperation.Stop => _frame.Running,
                _ => _frame.Retryable
            } : Device(device.Id) is { } current && TraySelection.CanExecute(current, op) ? 1 : 0;
            string label = OperationName(op, device == null);
            var item = Command(symbol, label, action, device?.Id);
            list.Add(Live(item, () =>
            {
                int count = Count();
                item.IsEnabled = _ready && count > 0;
                return device == null ? $"{label}    {count}" : label;
            }));
        }
    }

    /// <summary>确认框、结果摘要和菜单使用相同动作名称。</summary>
    internal static string OperationName(TrayOperation op, bool batch) => Translate(op switch
    {
        TrayOperation.Start => batch ? "全部启动" : "启动采集",
        TrayOperation.Stop => batch ? "全部停止" : "停止采集",
        _ => batch ? "仅重试异常设备" : "重试"
    });

    /// <summary>与 Deploy 一致，使用复选符号表达当前值；单击后按当前偏好快照只改变一个字段。</summary>
    private Ui.MenuItem Setting(string key, bool value, Func<TrayPreferences, TrayPreferences> change) =>
        Item(value ? Symbol.CheckboxChecked20 : Symbol.CheckboxUnchecked20, Translate(key), () => _save(change(_options)));

    /// <summary>窗口行为、登录启动与通知偏好分组展示。</summary>
    private void Settings(ItemCollection list)
    {
        var s = _options;
        list.Add(Setting("关闭到托盘", s.CloseToTray, p => p with { CloseToTray = !p.CloseToTray }));
        list.Add(Setting("最小化到托盘", s.MinimizeToTray, p => p with { MinimizeToTray = !p.MinimizeToTray }));
        list.Add(Setting("动态状态图标", s.DynamicIcon, p => p with { DynamicIcon = !p.DynamicIcon }));
        list.Add(Divider());
        list.Add(Setting("登录 Windows 时启动", s.StartWithWindows, p => p with { StartWithWindows = !p.StartWithWindows }));
        list.Add(Setting("启动时隐藏主窗口", s.StartHidden, p => p with { StartHidden = !p.StartHidden }));
        list.Add(Setting("退出前确认", s.ConfirmExit, p => p with { ConfirmExit = !p.ConfirmExit }));
        list.Add(Divider());
        list.Add(Branch(Symbol.Settings20, Translate("通知类型"), Categories));
        list.Add(Branch(Symbol.Pause20, Translate("暂停通知"), Quiet));
    }

    /// <summary>采集和转发的异常、恢复分别订阅，质量、服务以及启停独立控制。</summary>
    private void Categories(ItemCollection list)
    {
        var s = _options;
        list.Add(Setting("采集连接异常", s.NotifyDaqFailure, p => p with { NotifyDaqFailure = !p.NotifyDaqFailure }));
        list.Add(Setting("采集连接恢复", s.NotifyDaqRecovery, p => p with { NotifyDaqRecovery = !p.NotifyDaqRecovery }));
        list.Add(Setting("采集质量异常", s.NotifyQuality, p => p with { NotifyQuality = !p.NotifyQuality }));
        list.Add(Setting("转发异常", s.NotifyMqFailure, p => p with { NotifyMqFailure = !p.NotifyMqFailure }));
        list.Add(Setting("转发恢复", s.NotifyMqRecovery, p => p with { NotifyMqRecovery = !p.NotifyMqRecovery }));
        list.Add(Setting("服务异常及恢复", s.NotifyServiceFailure, p => p with { NotifyServiceFailure = !p.NotifyServiceFailure }));
        list.Add(Setting("采集启停", s.NotifyStartStop, p => p with { NotifyStartStop = !p.NotifyStartStop }));
    }

    /// <summary>临时静音仅对本次进程有效；不改变分类偏好，恢复时不补发旧气泡。</summary>
    private void Quiet(ItemCollection list)
    {
        Add("15 分钟", 15);
        Add("1 小时", 60);
        Add("2 小时", 120);
        if (_tracker.MutedUntil is { } until)
        {
            list.Add(Note($"{Translate("静音至")} {until.LocalDateTime:HH:mm:ss}"));
            Add("恢复通知", 0);
        }
        void Add(string key, int minutes) => list.Add(Item(minutes > 0 ? Symbol.Pause20 : Symbol.Play20, Translate(key), () =>
        {
            _tracker.MuteUntil(minutes > 0 ? DateTimeOffset.Now.AddMinutes(minutes) : null);
            return Task.CompletedTask;
        }));
    }
}
