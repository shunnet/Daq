using Snet.Core.handler;
using Snet.Iot.Daq.Core.notifications;
using Snet.Model.data;
using Snet.Windows.Controls.combobox;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Snet.Iot.Daq.tray;

/// <summary>托盘的独立只读日志窗口。复用应用主题和语言，不创建控制台、驱动、服务或日志文件。</summary>
public partial class TrayLogWindow : FluentWindow
{
    private const string TargetPrefix = "target:";
    private const int DisplayLimit = 128 * 1024;
    private readonly TrayNoticeTracker _tracker;
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DependencyPropertyDescriptor _selection = DependencyPropertyDescriptor.FromProperty(
        ComboBoxControl.SelectedItemProperty, typeof(ComboBoxControl));
    private readonly Dictionary<string, string> _targetNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _translations = new(StringComparer.Ordinal);
    private long _version = -1;
    private bool _selecting;
    private bool _closed;

    /// <summary>创建非模态窗口，由主窗口持有并在退出前关闭。</summary>
    /// <param name="tracker">同一宿主的日志和状态记录。</param>
    /// <param name="deviceId">采集配置标识、服务标识或带 target: 前缀的转发标识，空值表示全部。</param>
    /// <param name="kind">初始日志类别。</param>
    public TrayLogWindow(TrayNoticeTracker tracker, string? deviceId = null, TrayLogKind kind = TrayLogKind.Live)
    {
        _tracker = tracker;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        SelectDevice(deviceId, kind);
        _selection.AddValueChanged(SourceFilter, OnFilterChanged);
        _selection.AddValueChanged(KindFilter, OnFilterChanged);
        _refresh.Tick += OnRefresh;
        LanguageHandler.OnLanguageEvent += OnLanguageChanged;
        _refresh.Start();
    }

    /// <summary>从另一个托盘入口复用现有窗口，按配置标识重建选择，重名来源不会相互覆盖。</summary>
    /// <param name="deviceId">指定来源，空值表示取消来源限制。</param>
    /// <param name="kind">实时、异常或恢复记录。</param>
    public void SelectDevice(string? deviceId, TrayLogKind kind = TrayLogKind.Live)
    {
        if (_closed) return;
        _selecting = true;
        try
        {
            Title = App.Translate("运行日志");
            var kinds = new Dictionary<TrayLogKind, string>
            {
                [TrayLogKind.Live] = App.Translate("实时日志"),
                [TrayLogKind.Fault] = App.Translate("异常日志"),
                [TrayLogKind.Recovery] = App.Translate("恢复记录")
            };
            KindFilter.ItemsSource = kinds;
            KindFilter.SelectedItem = kinds.First(item => item.Key == kind);

            var frame = _tracker.Frame;
            var sources = new Dictionary<string, string>(StringComparer.Ordinal) { [""] = App.Translate("全部") };
            foreach (var device in frame.Devices)
                sources[device.Id] = device.Hierarchy.Count == 0 ? device.Name : string.Join(" / ", device.Hierarchy);
            _targetNames.Clear();
            string forwarding = App.Translate("转发");
            foreach (var target in frame.Targets)
            {
                _targetNames[target.Id] = target.Name;
                sources[TargetPrefix + target.Id] = forwarding + " · " + target.Name;
            }
            sources["service:mqtt"] = "MQTT";
            sources["service:ua"] = "OPC UA";
            // 来源在菜单打开后被移除，仍允许读取该标识的历史，不能自动回落到其他设备。
            if (deviceId is not null) sources.TryAdd(deviceId, deviceId);
            SourceFilter.ItemsSource = sources;
            SourceFilter.SelectedItem = sources.First(item => item.Key == (deviceId ?? ""));
        }
        finally
        {
            _selecting = false;
        }
        Render(true);
    }

    /// <summary>下拉选择完成后立即刷新；自动刷新暂停时也允许查看其他类别。</summary>
    private void OnFilterChanged(object? sender, EventArgs e)
    {
        if (!_selecting) Render(true);
    }

    /// <summary>最小化、暂停或正在选取文字时不移动视口，恢复后读取最新快照。</summary>
    private void OnRefresh(object? sender, EventArgs e)
    {
        if (IsVisible && WindowState != WindowState.Minimized && Follow.IsChecked == true && Output.SelectionLength == 0)
            Render(false);
    }

    /// <summary>只重绘有变化的记录。限制显示文本总量，避免大批日志阻塞界面或累积撤销历史。</summary>
    private void Render(bool force)
    {
        if (_closed || SourceFilter.SelectedItem is not KeyValuePair<string, string> source ||
            KindFilter.SelectedItem is not KeyValuePair<TrayLogKind, string> selected) return;
        var buffer = selected.Key switch
        {
            TrayLogKind.Fault => _tracker.Faults,
            TrayLogKind.Recovery => _tracker.Recoveries,
            _ => _tracker.Logs
        };
        long version = buffer.Version;
        if (!force && version == _version) return;
        _version = version;

        var entries = source.Key.StartsWith(TargetPrefix, StringComparison.Ordinal)
            ? buffer.Snapshot(targetId: source.Key[TargetPrefix.Length..])
            : buffer.Snapshot(source.Key.Length == 0 ? null : source.Key);
        var lines = new Stack<string>();
        int length = 0;
        for (int i = entries.Length - 1; i >= 0; i--)
        {
            var line = Format(entries[i]);
            length += line.Length + Environment.NewLine.Length;
            if (length > DisplayLimit) break;
            lines.Push(line);
        }
        string text = lines.Count == 0 ? App.Translate("暂无日志") : string.Join(Environment.NewLine, lines);
        if (!force && Output.Text == text) return;
        Output.Text = text;
        Output.ScrollToEnd();
    }

    /// <summary>恢复行同时展示异常时间、确认恢复的实际起点及总耗时，跨天不截断小时数。</summary>
    private string Format(TrayLogEntry entry)
    {
        var line = new StringBuilder();
        if (entry.Notice?.Duration is TimeSpan elapsed)
        {
            line.Append($"{Translate("异常时间")} {(entry.Time - elapsed).LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
            line.Append($"{Translate("恢复时间")} {entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
            line.Append($"{Translate("持续时间")} {(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}  ");
        }
        else
            line.Append($"{entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
        if (entry.IsError && entry.Notice is null) line.Append('[').Append(Translate("异常")).Append("]  ");
        // 控制台的一部分日志已经带完整设备层级，不再二次拼接。
        if (entry.Name is { Length: > 0 } name && entry.TargetId is null &&
            entry.Message?.StartsWith(name, StringComparison.Ordinal) == true)
            return line.Append(entry.Message).ToString();
        if (!string.IsNullOrWhiteSpace(entry.Name)) line.Append(entry.Name);
        if (entry.TargetId is { } id)
            line.Append(" → ").Append(entry.Notice?.TargetName ?? _targetNames.GetValueOrDefault(id, id));
        if (!string.IsNullOrWhiteSpace(entry.Name) || entry.TargetId is not null) line.Append("  ·  ");
        var key = entry.Notice?.TitleKey ?? entry.MessageKey;
        return line.Append(key == null ? entry.Message : Translate(key)).ToString();
    }

    /// <summary>同种状态在当前语言下只解析一次资源，日志正文不参与翻译。</summary>
    private string Translate(string key) =>
        _translations.TryGetValue(key, out var value) ? value : _translations[key] = App.Translate(key);

    /// <summary>设备增删、重命名和语言切换后保留当前的来源与类别，按当前快照重建筛选项。</summary>
    internal void RefreshSources()
    {
        if (_closed || SourceFilter.SelectedItem is not KeyValuePair<string, string> source ||
            KindFilter.SelectedItem is not KeyValuePair<TrayLogKind, string> kind) return;
        SelectDevice(source.Key, kind.Key);
    }

    /// <summary>在窗口线程更新翻译，避免语言广播线程同步等待窗口。</summary>
    private void OnLanguageChanged(object? sender, EventLanguageResult e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _translations.Clear();
            RefreshSources();
        });
    }

    /// <summary>关闭即停止轮询并释放静态语言事件和依赖属性观察器，窗口关闭后日志仍由宿主维护。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _refresh.Stop();
        _refresh.Tick -= OnRefresh;
        LanguageHandler.OnLanguageEvent -= OnLanguageChanged;
        _selection.RemoveValueChanged(SourceFilter, OnFilterChanged);
        _selection.RemoveValueChanged(KindFilter, OnFilterChanged);
        base.OnClosed(e);
    }
}
