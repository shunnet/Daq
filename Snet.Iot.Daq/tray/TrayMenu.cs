using CommunityToolkit.Mvvm.Input;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.viewModel;
using Snet.Windows.Controls.property.wpf;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Ui = Wpf.Ui.Controls;
using Symbol = Wpf.Ui.Controls.SymbolRegular;
using static Snet.Iot.Daq.App;

namespace Snet.Iot.Daq.tray;

/// <summary>按 Deploy 的图标、行高、文字列、间距和弹出模板生成菜单。每次只实例化当前展开分支。</summary>
internal sealed partial class TrayMenu
{
    private readonly ContextMenu _root;
    private readonly TrayNoticeTracker _tracker;
    private readonly Func<TrayAction, string?, Task> _execute;
    private readonly Func<TrayPreferences, Task> _save;
    private readonly Action<string> _warning;
    private readonly HashSet<Action> _visible = [];
    private TrayPreferences _options = new();

    /// <summary>更新下一次点击所依据的偏好，避免保存过程中用户重新打开菜单后用旧值覆盖新值。</summary>
    internal void ApplyPreferences(TrayPreferences options)
    {
        _options = options;
        if (_root.IsOpen) _root.IsOpen = false;
    }
    private TraySnapshot _frame = new();
    private ConsoleServiceState? _mqtt;
    private ConsoleServiceState? _ua;
    private bool _ready;

    /// <summary>只依赖快照、设置和命令回调。关闭菜单时释放所有层级、文本更新器与临时索引。</summary>
    internal TrayMenu(ContextMenu root, TrayNoticeTracker tracker, Func<TrayAction, string?, Task> execute,
        Func<TrayPreferences, Task> save, Action<string> warning)
    {
        _root = root;
        _tracker = tracker;
        _execute = execute;
        _save = save;
        _warning = warning;
        _root.Closed += (_, _) => Clear();
    }

    /// <summary>按本次打开的语言构建一级菜单，不预先构造项目、设备和转发目标子项。</summary>
    internal void Build(TrayPreferences options, ConsoleServiceState? mqtt, ConsoleServiceState? ua, bool ready)
    {
        Clear();
        _options = options;
        _mqtt = mqtt;
        _ua = ua;
        Refresh(_tracker.Frame, ready);
        _root.MaxHeight = Math.Max(100, SystemParameters.WorkArea.Height - 16);
        var items = _root.Items;
        var top = Command(Symbol.Desktop20, $"Snet.Iot.Daq  v{typeof(TrayMenu).Assembly.GetName().Version}", TrayAction.Show);
        if (top.Header is TextBlockEx title)
        {
            title.FontWeight = FontWeights.SemiBold;
            title.FontSize = 14;
        }
        items.Add(top);
        items.Add(Command(Symbol.Window20, Translate("显示主窗口"), TrayAction.Show));
        items.Add(new Separator());
        items.Add(Live(Branch(Symbol.Server20, "", list => Projects(list, _frame.Devices, 0)),
            () => $"{Translate("采集设备")}    {_frame.Running}/{_frame.Devices.Count}"));
        items.Add(Live(Branch(Symbol.ArrowSwap20, "", Targets),
            () => $"{Translate("转发设备")}    {_frame.Online}/{_frame.Targets.Count}"));
        items.Add(Command(Symbol.DataLine20, Translate("通信图谱"), TrayAction.Graph));
        items.Add(Live(Branch(Symbol.Warning20, "", Issues), () => $"{Translate("异常设备")}    {_frame.Affected}"));
        items.Add(new Separator());
        items.Add(Branch(Symbol.PlugConnected20, Translate("内置服务"), Services));
        items.Add(Branch(Symbol.TextBulletListLtr20, Translate("运行日志"), Logs));
        items.Add(Branch(Symbol.Flash20, Translate("批量操作"), Batch));
        items.Add(new Separator());
        items.Add(Setting("消息通知", options.Notifications, p => p with { Notifications = !p.Notifications }));
        items.Add(Branch(Symbol.Settings20, Translate("托盘设置"), Settings));
        items.Add(new Separator());
        items.Add(Command(Symbol.Power20, Translate("退出程序"), TrayAction.Exit));
    }

    /// <summary>只更改可见行的文本，保留当前 Popup、键盘焦点和用户已打开的子菜单。</summary>
    internal void Refresh(TraySnapshot frame, bool ready)
    {
        _ready = ready;
        // 启停与配置命令只改变服务入口的可用性，同一设备快照继续复用已生成的索引。
        if (!ReferenceEquals(_frame, frame))
        {
            _frame = frame;
            _devices = null;
            _targets = null;
            _active = null;
        }
        if (_root.IsOpen)
            foreach (var update in _visible.ToArray()) update();
    }

    /// <summary>关闭、再次打开均先断开旧菜单，不长时间保留旧设备快照。</summary>
    private void Clear()
    {
        _mqtt = _ua = null;
        _visible.Clear();
        _root.Items.Clear();
    }

    /// <summary>统一使用 Snet 文字控件和 WPF-UI 符号，长名称省略并保留完整提示与无障碍名称。</summary>
    private static Ui.MenuItem Item(Symbol icon, string label, Func<Task>? run = null)
    {
        var item = new Ui.MenuItem
        {
            Header = new TextBlockEx { MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
            Icon = new Ui.SymbolIcon { Symbol = icon, FontSize = 16 },
            VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 32, Padding = new Thickness(0)
        };
        Label(item, label);
        if (run != null) item.Command = new AsyncRelayCommand(run);
        item.Loaded += static (sender, _) =>
        {
            if (sender is not Ui.MenuItem control) return;
            if (control.Template?.FindName("Chevron", control) is Ui.SymbolIcon chevron)
                chevron.Margin = new Thickness(0);
            if (control.Template?.FindName("Header", control) is ContentPresenter presenter)
                presenter.VerticalAlignment = VerticalAlignment.Center;
            if (control.Template?.FindName("Popup", control) is System.Windows.Controls.Primitives.Popup popup)
                popup.HorizontalOffset = 5;
        };
        return item;
    }

    /// <summary>仅在文字变化时更新依赖属性，避免触发多余排版。</summary>
    private static void Label(Ui.MenuItem item, string label)
    {
        if (item.Header is not TextBlockEx text || text.Text == label) return;
        text.Text = label;
        item.ToolTip = label.Length > 32 ? label : null;
        AutomationProperties.SetName(item, label);
    }

    /// <summary>子菜单卸载即停止更新，重新展开时再从当前快照取值。</summary>
    private Ui.MenuItem Live(Ui.MenuItem item, Func<string> text)
    {
        void Update() => Label(item, text());
        Update();
        item.Loaded += (_, _) => { _visible.Add(Update); Update(); };
        item.Unloaded += (_, _) => _visible.Remove(Update);
        return item;
    }

    /// <summary>菜单项捕获稳定标识，不捕获设备模型或连接实例。</summary>
    private Ui.MenuItem Command(Symbol icon, string label, TrayAction action, string? id = null) =>
        Item(icon, label, () => _execute(action, id));

    /// <summary>静态信息行不能被当作命令触发。</summary>
    private static Ui.MenuItem Note(string label)
    {
        var item = Item(Symbol.Info20, label);
        // 信息行保持主题的正文对比度，不进入键盘导航，也不响应点击。
        item.IsHitTestVisible = false;
        item.Focusable = false;
        return item;
    }

    /// <summary>先追加再移除旧项，避免 WPF 在子项瞬时为空时主动关闭弹层。忽略后代冒泡事件。</summary>
    private Ui.MenuItem Branch(Symbol icon, string label, Action<ItemCollection> populate)
    {
        var branch = Item(icon, label);
        branch.Items.Add(new Separator());
        branch.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, branch)) return;
            int previous = branch.Items.Count;
            try { populate(branch.Items); }
            catch (Exception ex) { _warning(ex.Message); }
            if (branch.Items.Count == previous) branch.Items.Add(Note(Translate("暂无记录")));
            for (int i = 0; i < previous; i++) branch.Items.RemoveAt(0);
        };
        return branch;
    }

    /// <summary>分层范围索引，每层最多创建 20 个菜单项。万台设备时不会预建几百个分页入口。</summary>
    private void Page<T>(ItemCollection items, IReadOnlyList<T> data, Func<T, Ui.MenuItem> row, int start = 0, int? end = null)
    {
        int limit = end ?? data.Count;
        int span = 1;
        while ((limit - start - 1) / span >= 20) span *= 20;
        for (int i = start; i < limit; i += span)
        {
            if (span == 1) items.Add(row(data[i]));
            else
            {
                int from = i, to = Math.Min(i + span, limit);
                items.Add(Branch(Symbol.Folder20, $"{from + 1} – {to}", list => Page(list, data, row, from, to)));
            }
        }
    }

    /// <summary>状态优先级依次为故障、质量告警、等待数据、正常和空闲。内置服务单独参与故障判断。</summary>
    internal static Color Badge(TraySnapshot frame, bool serviceFailed) =>
        serviceFailed || frame.HasFailure ? Color.FromRgb(232, 74, 83) :
        frame.Affected > 0 ? Color.FromRgb(243, 165, 42) :
        frame.Waiting ? Color.FromRgb(67, 151, 255) :
        frame.Running > 0 ? Color.FromRgb(34, 192, 129) : Color.FromRgb(145, 157, 171);

    /// <summary>原生悬浮提示与复制摘要共享同一统计口径，不包含地址、密钥、连接字符串。</summary>
    internal static string Summary(TraySnapshot frame, bool serviceFailed) =>
        $"Snet.Iot.Daq   ·   {Translate("异常设备")} {frame.Affected}" + (serviceFailed ? $"  {Translate("服务异常")}" : "") +
        $"\n{Translate("采集设备")} {frame.Running}/{frame.Devices.Count}   ·   {Translate("采集质量")} {Quality(frame.Quality)}" +
        $"\n{Translate("转发设备")} {frame.Online}/{frame.Targets.Count}   ·   {Rate(frame.HasRate, frame.Rate)}";

    /// <summary>显示具体来源、首次发生时间及持续时长，恢复后使用已冻结的时间差。</summary>
    internal static string Detail(TrayNotice notice, DateTimeOffset now)
    {
        var source = notice.TargetName == null ? notice.Name : $"{notice.Name} → {notice.TargetName}";
        var elapsed = notice.Duration ?? now - notice.Time;
        var duration = notice.Kind is TrayNoticeKind.Start or TrayNoticeKind.Stop ? "" : $"  ·  {Duration((long)elapsed.TotalSeconds)}";
        return $"{source}  {Translate(notice.TitleKey)}  {notice.Time.LocalDateTime:HH:mm:ss}{duration}";
    }

    /// <summary>跨日累计时长按总小时展示，避免超过一天后回绕。</summary>
    private static string Duration(long seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    /// <summary>有效速率为零和没有首个完整采样区间分别显示。</summary>
    private static string Rate(bool known, double rate) => known ? $"{rate:0.##} msg/s" : "—";

    /// <summary>未收到质量样本时不误报零质量。</summary>
    private static string Quality(double? quality) => quality.HasValue ? $"{quality:0.0}%" : "—";
}
