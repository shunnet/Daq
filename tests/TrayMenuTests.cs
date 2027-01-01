using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.tray;
using Snet.Iot.Daq.viewModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Item = Wpf.Ui.Controls.MenuItem;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>使用独立 STA 线程验证真实菜单树，不注册系统托盘、不写注册表、不连接设备。</summary>
public sealed class TrayMenuTests
{
    /// <summary>模拟万台设备，通过实际子菜单事件展开到最后一台。确认分页、稳定标识、设置及通知不会串用。</summary>
    [Fact]
    public async Task MenuExpandsOnlyTheRequestedPageAndKeepsCommandIdentity()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var frame = new TrayMonitor().Sample(Enumerable.Range(1, 10000).Select(i => new TrayDevice
                {
                    Id = i.ToString(), Name = "PLC", Hierarchy = ["工厂 / A", "车间", "PLC"],
                    State = i == 10000 ? TrayDeviceState.Reconnecting : TrayDeviceState.Running,
                    Sources = [new TraySource { DeviceId = i.ToString(), TargetId = "shared", TargetName = "MQ", State = TrayLinkState.Online }]
                }));
                Assert.Equal(1, frame.Retryable);
                Assert.Equal(10000, Assert.Single(frame.Targets).Sources.Count);
                var tracker = new TrayNoticeTracker();
                tracker.Sample(frame, true, null, _ => true, DateTimeOffset.Now);
                var root = new ContextMenu();
                var actions = new List<(TrayAction, string?)>();
                var saved = new List<TrayPreferences>();
                var errors = new List<string>();
                var menu = new TrayMenu(root, tracker, (action, id) =>
                {
                    actions.Add((action, id));
                    return Task.CompletedTask;
                }, p => { saved.Add(p); return Task.CompletedTask; }, errors.Add);
                var settings = new TrayPreferences();
                var mqtt = new ConsoleServiceState(true);
                var ua = new ConsoleServiceState(false);
                mqtt.SetRunning(true);
                menu.Build(settings, mqtt, ua, true);
                var rows = root.Items.OfType<Item>().ToArray();
                Assert.Equal(12, rows.Length);
                Assert.IsType<Separator>(Assert.Single(rows[2].Items.Cast<object>()));
                var current = rows[2];
                for (int depth = 0; depth < 10; depth++)
                {
                    var page = Expand(current);
                    Assert.InRange(page.Length, 1, 20);
                    if (page.Any(item => item.Command != null))
                    {
                        foreach (var item in page.Where(item => item.IsEnabled)) item.Command?.Execute(null);
                        break;
                    }
                    current = page[^1];
                }
                Assert.Contains((TrayAction.Graph, "10000"), actions);
                Assert.Contains((TrayAction.Retry, "10000"), actions);
                Assert.DoesNotContain((TrayAction.Start, "10000"), actions);
                Assert.Single(Expand(rows[3]));
                Assert.Single(Expand(rows[5]));
                Assert.Single(Expand(rows[5]));
                var services = Expand(rows[6]);
                Assert.Equal(2, services.Length);
                rows[6].RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, rows[6]));
                Assert.Same(services[0], rows[6].Items[0]);
                Assert.Equal(2, rows[6].Items.Count);
                // 对话框期间重新打开的菜单不能执行第二次配置，完成后同一棵菜单树恢复可用。
                menu.Refresh(frame, false);
                var blocked = Expand(services[0]);
                Assert.False(blocked[0].IsEnabled);
                Assert.False(blocked[1].IsEnabled);
                menu.Refresh(frame, true);
                var commands = Expand(services[0]);
                Assert.True(commands[0].IsEnabled);
                Assert.True(commands[1].IsEnabled);
                commands[0].Command!.Execute(null);
                Assert.Contains((TrayAction.StopService, mqtt.Id), actions);
                mqtt.SetRunning(null);
                commands[0].Command!.Execute(null);
                Assert.Contains((TrayAction.StartService, mqtt.Id), actions);
                commands[1].Command!.Execute(null);
                Assert.Contains((TrayAction.EditService, mqtt.Id), actions);
                Expand(services[1])[2].Command!.Execute(null);
                Assert.Contains((TrayAction.Logs, ua.Id), actions);
                var batch = Expand(rows[8]);
                Assert.False(batch[0].IsEnabled);
                Assert.True(batch[1].IsEnabled && batch[2].IsEnabled);
                rows[9].Command!.Execute(null);
                Assert.Equal(settings with { Notifications = false }, Assert.Single(saved));
                var options = Expand(rows[10]);
                var quiet = options[^1];
                Expand(quiet)[0].Command!.Execute(null);
                Assert.NotNull(tracker.MutedUntil);
                Expand(quiet)[^1].Command!.Execute(null);
                Assert.Null(tracker.MutedUntil);
                Assert.Empty(errors);
                root.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, root));
                Assert.Empty(root.Items);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken);
    }

    /// <summary>在没有桌面窗口的测试宿主中按 WPF 的路由事件展开子级，不启动菜单命令。</summary>
    private static Item[] Expand(Item branch)
    {
        // 离屏宿主没有真实 Popup，按收起后重新展开的顺序派发完整事件。
        branch.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuClosedEvent, branch));
        branch.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, branch));
        return branch.Items.OfType<Item>().ToArray();
    }

    /// <summary>验证图标状态优先级。服务失败和严重设备错误优先于等待首批数据或质量告警。</summary>
    [Fact]
    public void BadgeRanksFaultsBeforeWarningsAndWaiting()
    {
        var idle = new TraySnapshot();
        var running = idle with { Running = 1 };
        var waiting = running with { Waiting = true };
        var warning = waiting with { Affected = 1 };
        var fault = warning with { HasFailure = true };
        var colors = new[] { idle, running, waiting, warning, fault }.Select(f => TrayMenu.Badge(f, false));
        Assert.Equal(5, colors.Distinct().Count());
        Assert.Equal(TrayMenu.Badge(fault, false), TrayMenu.Badge(idle, true));
        Assert.Equal(TrayMenu.Badge(fault, false), TrayMenu.Badge(warning, true));
    }

    /// <summary>消息总开关优先，恢复提醒独立于断线提醒，停用某类不能改变其他分类。</summary>
    [Fact]
    public void NoticePreferencesSeparateFailureFromRecovery()
    {
        var preferences = new TrayPreferences { NotifyMqFailure = false, NotifyMqRecovery = true };
        var failure = new TrayNotice(TrayNoticeKind.Forwarding, "id", "opc", "转发失败", DateTimeOffset.Now);
        Assert.False(TrayController.Enabled(preferences, failure));
        Assert.True(TrayController.Enabled(preferences, failure with { Recovered = true }));
        Assert.True(TrayController.Enabled(preferences, failure with { Kind = TrayNoticeKind.Connection }));
        foreach (var kind in Enum.GetValues<TrayNoticeKind>())
            Assert.False(TrayController.Enabled(preferences with { Notifications = false }, failure with { Kind = kind, Recovered = true }));
    }
}
