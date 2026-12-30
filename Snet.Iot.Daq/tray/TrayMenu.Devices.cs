using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using System.Windows.Controls;
using System.Windows.Media;
using Ui = Wpf.Ui.Controls;
using Symbol = Wpf.Ui.Controls.SymbolRegular;
using static Snet.Iot.Daq.App;

namespace Snet.Iot.Daq.tray;

/// <summary>按项目层级展示采集设备，按稳定配置标识汇总转发来源。菜单打开时才按需建立当前帧索引。</summary>
internal sealed partial class TrayMenu
{
    private Dictionary<string, TrayDevice>? _devices;
    private Dictionary<string, TrayTarget>? _targets;
    private ILookup<string, TrayNotice>? _active;

    /// <summary>索引仅包含本帧，设备刷新删除后返回空值。</summary>
    private TrayDevice? Device(string id) =>
        (_devices ??= _frame.Devices.ToDictionary(d => d.Id, StringComparer.Ordinal)).GetValueOrDefault(id);

    /// <summary>目标以配置标识区分，避免同名配置相互覆盖。</summary>
    private TrayTarget? Target(string id) =>
        (_targets ??= _frame.Targets.ToDictionary(t => t.Id, StringComparer.Ordinal)).GetValueOrDefault(id);

    /// <summary>按设备索引尚未恢复的异常，同一设备的多个目标分开展示。</summary>
    private IEnumerable<TrayNotice> Active(string id) =>
        (_active ??= _tracker.Active.ToLookup(n => n.DeviceId, StringComparer.Ordinal))[id];

    /// <summary>使用原始结构化路径逐层分组，名称中的分隔符不会被拆分成伪层级。</summary>
    private void Projects(ItemCollection list, IReadOnlyList<TrayDevice> devices, int depth)
    {
        if (devices.All(d => d.Hierarchy.Count <= depth + 1))
        {
            Page(list, devices, d => Collector(d.Id, d.Name));
            return;
        }
        var entries = new List<Func<Ui.MenuItem>>();
        foreach (var group in devices.GroupBy(d => d.Hierarchy.Count > depth + 1 ? d.Hierarchy[depth] : null))
        {
            if (group.Key == null)
            {
                foreach (var device in group)
                    entries.Add(() => Collector(device.Id, device.Name));
            }
            else
            {
                var members = group.ToArray();
                entries.Add(() => Branch(Symbol.Folder20, $"{group.Key}    {members.Length}", next => Projects(next, members, depth + 1)));
            }
        }
        Page(list, entries, create => create());
    }

    /// <summary>异常列表按采集设备去重，名称显示完整路径，转发异常不会冒充采集故障。</summary>
    private void Issues(ItemCollection list)
    {
        var affected = _frame.Devices.Where(TraySelection.HasIssue).ToArray();
        if (affected.Length == 0) list.Add(Note(Translate("暂无告警")));
        Page(list, affected, d => Collector(d.Id, d.Hierarchy.Count > 0 ? string.Join(" › ", d.Hierarchy) : d.Name));
    }

    /// <summary>采集状态和转发结果独立呈现，状态图标只表达当前最重要的一项异常。</summary>
    private Ui.MenuItem Collector(string id, string name)
    {
        var item = Branch(Symbol.Server20, name, list => CollectorDetails(list, id));
        return Live(item, () =>
        {
            var device = Device(id);
            if (device == null) return $"{name}    —";
            var issue = TraySelection.HasIssue(device);
            if (item.Icon is Ui.SymbolIcon icon)
            {
                icon.Symbol = issue ? Symbol.Warning20 : device.Running ? Symbol.CheckmarkCircle20 : Symbol.Stop20;
                icon.Foreground = issue ? device.State == TrayDeviceState.Warning ? Brushes.DarkOrange : Brushes.IndianRed
                    : !device.Running ? Brushes.Gray : device.State == TrayDeviceState.NoData ? Brushes.DodgerBlue : Brushes.MediumSeaGreen;
            }
            var state = CollectionState(device.State);
            if (device.Running && device.Blocked) state += $"  ·  {Translate("转发暂停")}";
            else if (device.Sources.Any(s => s.State == TrayLinkState.Failed)) state += $"  ·  {Translate("转发失败")}";
            return $"{name}    {state}";
        });
    }

    /// <summary>设备详情持续更新摘要，操作只引用设备标识。重复打开时重新计算可用命令。</summary>
    private void CollectorDetails(ItemCollection list, string id)
    {
        if (Device(id) is not { } d) return;
        list.Add(Note($"{d.Name}    {d.Plugin}"));
        list.Add(Live(Note(""), () => Device(id) is { } current
            ? $"{Translate("点位数量")} {current.Points}   ·   {current.Frequency:0.###} Hz   ·   {Quality(current.Quality)}" : "—"));
        list.Add(Live(Note(""), () => Device(id) is { } current
            ? $"{Translate("运行时长")} {Duration(current.UptimeSeconds)}   ·   {Translate("更新时间")} {Clock(current.Updated)}" : "—"));
        if (d.LastError != null) list.Add(Note($"{Translate("最近异常")}   {Translate(d.LastError)}   {Clock(d.LastIncident)}"));
        var incidents = Active(id).ToArray();
        Page(list, incidents, n => Live(Note(""), () => Active(id).Contains(n) ? Detail(n, DateTimeOffset.Now) : Translate("已结束")));
        list.Add(new Separator());
        list.Add(Command(Symbol.DataLine20, Translate("通信图谱"), TrayAction.Graph, id));
        list.Add(Command(Symbol.DocumentText20, Translate("运行日志"), TrayAction.Logs, id));
        list.Add(new Separator());
        Operations(list, d);
    }

    /// <summary>集中映射采集状态与语言资源。</summary>
    private static string CollectionState(TrayDeviceState state) => Translate(state switch
    {
        TrayDeviceState.Running => "运行中",
        TrayDeviceState.Warning => "点位质量异常",
        TrayDeviceState.Reconnecting => "重连中",
        TrayDeviceState.Fault => "采集异常",
        TrayDeviceState.NoData => "等待数据",
        _ => "已停止"
    });

    /// <summary>按最近一次发送结果展示真实转发状态，未首发不假定在线。</summary>
    private static string LinkState(TrayLinkState state) => Translate(state switch
    {
        TrayLinkState.Online => "已连接",
        TrayLinkState.Failed => "转发失败",
        TrayLinkState.Pending => "等待发送",
        TrayLinkState.Blocked => "转发暂停",
        _ => "已停止"
    });

    /// <summary>时间戳为 Unix 毫秒，未观察到任何结果时保留空占位。</summary>
    private static string Clock(long time) => time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("HH:mm:ss") : "—";

    /// <summary>每个转发配置只出现一次，共享时合计各采集来源的发送增量。</summary>
    private void Targets(ItemCollection list) => Page(list, _frame.Targets, target =>
    {
        var item = Branch(Symbol.ArrowSwap20, target.Name, children => TargetDetails(children, target.Id));
        return Live(item, () =>
        {
            if (Target(target.Id) is not { } current) return "—";
            if (item.Icon is Ui.SymbolIcon icon)
                icon.Foreground = current.State switch
                {
                    TrayLinkState.Online => Brushes.MediumSeaGreen,
                    TrayLinkState.Failed => Brushes.IndianRed,
                    TrayLinkState.Blocked => Brushes.DarkOrange,
                    TrayLinkState.Pending => Brushes.DodgerBlue,
                    _ => Brushes.Gray
                };
            return $"{current.Name}    {LinkState(current.State)}   ·   {Rate(current.HasRate, current.Rate)}";
        });
    });

    /// <summary>展开目标后展示独立来源数量、失败数量、最近发送时间与累计成功数。</summary>
    private void TargetDetails(ItemCollection list, string id)
    {
        if (Target(id) is not { } target) return;
        list.Add(Note($"{target.Name}    {target.Plugin}"));
        list.Add(Live(Note(""), () => Target(id) is { } t
            ? $"{Translate("来源在线")} {t.Online}/{t.Sources.Count}   ·   {Translate("转发失败")} {t.Failed}" : "—"));
        list.Add(Live(Note(""), () => Target(id) is { } t
            ? $"{Translate("累计发送")} {t.Sent}   ·   {Translate("最近发送")} {Clock(t.Updated)}" : "—"));
        list.Add(Live(Note(""), () => Target(id) is { } t
            ? $"{Translate("最长在线时长")} {Duration(t.OnlineSeconds)}   ·   {Rate(t.HasRate, t.Rate)}" : "—"));
        list.Add(Command(Symbol.DocumentText20, Translate("运行日志"), TrayAction.Logs, "target:" + id));
        list.Add(new Separator());
        Page(list, target.Sources, source => Live(Branch(Symbol.Server20, source.DeviceName,
            children => CollectorDetails(children, source.DeviceId)), () =>
        {
            var link = Device(source.DeviceId)?.Sources.FirstOrDefault(s => s.TargetId == id);
            return link == null ? "—" : $"{link.DeviceName}    {LinkState(link.State)}   ·   {Rate(link.HasRate, link.Rate)}";
        }));
    }
}
