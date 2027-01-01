using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.handler;
using Snet.Iot.Daq.viewModel;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@event;
using Snet.Model.@interface;
using System.Collections.Concurrent;
using System.Reflection;
using System.Windows;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>沿真实 WPF 命令、订阅回调和图谱快照验证同步，不读取现有配置或建立现场设备连接。</summary>
public sealed class WpfSynchronizationTests
{
    /// <summary>控制台统一触发刷新时读取真实累计值。暂停、恢复和释放只影响展示，不改写设备计时器。</summary>
    [Fact]
    public async Task CollectTimeFollowsTheSharedTickAndPollingLifetime()
    {
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var timer = new RuntimeSecondsRecorderHandler();
        var elapsed = typeof(RuntimeSecondsRecorderHandler).GetField("_totalSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int changes = 0;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.CollectTime)) changes++; };
        model.StopPolling();
        model.StartPolling(timer);
        elapsed.SetValue(timer, 7.9d);
        model.RefreshCollectTime();
        model.RefreshCollectTime();
        Assert.Equal(7, model.CollectTime);
        Assert.Equal(1, changes);

        model.StopPolling();
        elapsed.SetValue(timer, 24d);
        model.RefreshCollectTime();
        Assert.Equal(7, model.CollectTime);
        model.StartPolling(timer);
        model.RefreshCollectTime();
        Assert.Equal(24, model.CollectTime);
        Assert.Equal(2, changes);

        await model.DisposeAsync();
        elapsed.SetValue(timer, 30d);
        model.RefreshCollectTime();
        Assert.Equal(2, changes);
        Assert.Throws<ObjectDisposedException>(() => model.StartPolling(timer));
    }

    /// <summary>空文件、无绑定设备和空子节点应在弹出覆盖选项和写入数据库前被拒绝。</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("[{}]")]
    [InlineData("[null]")]
    [InlineData("""[{"NodeType":"Describe","Name":"Line","Children":[null]}]""")]
    [InlineData("""[{"NodeType":"Describe","Name":"Line","Details":[{}]}]""")]
    public async Task InvalidImportCannotReplaceExistingProject(string json)
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            await System.IO.File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<System.IO.InvalidDataException>(() => ProjectSettingsModel.ReadImportAsync(path));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    /// <summary>换参后拒绝旧参数的验证结果。主清单提交失败时，还原参数文件、最后修改时间与验证状态。</summary>
    [Fact]
    public void PluginEditInvalidatesLateVerificationAndRestoresStatusOnRollback()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            const string original = "{\"SN\":\"before\"}";
            const string changed = "{\"SN\":\"after\"}";
            var plugin = new PluginConfigModel
            {
                SN = "before.json", Param = original, Status = true, ConfigPath = directory.FullName
            };
            var configs = new ConcurrentDictionary<string, PluginConfigModel>();
            configs[plugin.Guid] = plugin;
            var previousTime = plugin.Time;
            Assert.True(plugin.CreateLocalConfig());
            var rollback = PluginSettingsModel.StagePluginEdit(plugin, changed, "after.json");
            Assert.NotNull(rollback);
            Assert.False(plugin.Status);
            Assert.Null(PluginHandlerCore.ApplyVerification(configs, plugin, original, true));
            Assert.False(plugin.Status);
            rollback();
            Assert.True(plugin.Status);
            Assert.Equal(original, plugin.Param);
            Assert.Equal(previousTime, plugin.Time);
            Assert.Equal("before.json", plugin.SN);
            Assert.Equal(original, System.IO.File.ReadAllText(Assert.Single(directory.GetFiles()).FullName));

            var unchanged = PluginSettingsModel.StagePluginEdit(plugin, original, "before.json");
            Assert.NotNull(unchanged);
            Assert.True(plugin.Status);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>项目文件保存失败须先撤销本次编辑。下一次写入能获得锁，且成功时不触发补偿。</summary>
    [Fact]
    public async Task ProjectSaveRollsBackFailedChangeAndReleasesGate()
    {
        var project = new ProjectTreeViewModelCore { Name = "edited" };
        Assert.False(await ProjectHandler.SaveConfigAsync([project], "\0", () => project.Name = "original"));
        Assert.Equal("original", project.Name);

        string path = System.IO.Path.GetTempFileName();
        try
        {
            Assert.True(await ProjectHandler.SaveConfigAsync([project], path, () => Assert.Fail("保存成功时不应回滚")));
            Assert.Contains("original", await System.IO.File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    /// <summary>程序恢复、鼠标/键盘切换以及取消选中后，详情命令必须始终作用于当前节点。</summary>
    [Fact]
    public async Task DetailsCommandsTrackSelectionAndClearStaleTarget()
    {
        var first = new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0" }) { IsSelected = true };
        var second = new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D1" });
        var project = new ProjectTreeViewModelCore { Details = [first, second] };
        var details = new ProjectDetailsModel();
        details.SetValue(project, [project]);
        Assert.Same(first, details.DetailsNodeSelectedItem);

        await details.TreeView_SelectedItemChanged.ExecuteAsync(new RoutedPropertyChangedEventArgs<object>(first, second));
        Assert.Same(second, details.DetailsNodeSelectedItem);
        Assert.False(first.IsSelected);
        Assert.True(second.IsSelected);

        await details.TreeView_SelectedItemChanged.ExecuteAsync(new RoutedPropertyChangedEventArgs<object>(second, null!));
        Assert.Null(details.DetailsNodeSelectedItem);
        Assert.False(second.IsSelected);
        await details.ReadAsync();
        await details.WriteAsync();
    }

    /// <summary>无地址时不能创建驱动。启动失败与已停采的显示相互独立，未采集的 WebApi 命令须反馈。</summary>
    [Fact]
    public async Task EmptyDeviceHasNoSampleTimeAndCannotReportSuccessfulStartup()
    {
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var node = Device();
        node.Details.Clear();
        var logs = new List<string>();
        var errors = new List<string?>();
        await model.SettingsAsync(node, (_, result) =>
        {
            if (!result.Status) errors.Add(result.Message);
            return Task.CompletedTask;
        }, message => { logs.Add(message); return Task.CompletedTask; }, new HashSet<string>());

        Assert.Null(model.UpdateTime);
        Assert.Equal(App.Translate("未采集"), model.CollectStatus);
        Assert.True(model.OnSoftCollect.CanExecute(null));
        Assert.False(model.OffSoftCollect.CanExecute(null));
        Assert.True(model.Collect.CanExecute(null));
        Assert.False(model.Stop.CanExecute(null));
        await model.Collect.ExecuteAsync(null);
        Assert.False(model.IsRun);
        Assert.Equal(App.Translate("启动失败"), model.CollectStatus);
        Assert.Equal(App.Translate("设备下没有可采集的地址"), Assert.Single(errors));
        Assert.True(model.DeviceStatusChangLiang);
        Assert.Equal(System.Windows.Media.Colors.Red, model.LedColor);
        await model.WASatrt.ExecuteAsync(null);
        await model.WAStop.ExecuteAsync(null);
        await model.WARequestExample.ExecuteAsync(null);
        Assert.Equal(3, logs.Count);
        Assert.All(logs, message => Assert.Contains(model.DeviceName, message));
    }

    /// <summary>热升级前按整个包的接口名匹配设备，配置重绑后停止命中旧的转发目标。</summary>
    [Fact]
    public async Task PluginUsersFollowCurrentBindingsWithoutDriverPaths()
    {
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var node = Device();
        var mq = new PluginConfigModel { Name = "Mq", SN = "Mq.out.Mq.Config.json", Type = PluginType.Mq };
        node.Details[0].Children.Add(new ProjectDetailsTreeViewModelCore(mq));
        await ApplyAsync(model, node);
        var graph = model.CurrentGraph;
        await ApplyAsync(model, node);
        Assert.Same(graph, model.CurrentGraph);
        Assert.True(model.UsesPlugin(PluginType.Daq, new HashSet<string> { "Driver" }));
        Assert.True(model.UsesPlugin(PluginType.Mq, new HashSet<string> { "Other", "Mq" }));
        Assert.False(model.UsesPlugin(PluginType.Mq, new HashSet<string> { "Driver" }));
        node.Details[0].Children.Clear();
        node.Name = "renamed";
        await ApplyAsync(model, node);
        Assert.NotSame(graph, model.CurrentGraph);
        Assert.Equal("renamed", model.TraySnapshot().Hierarchy[^1]);
        Assert.False(model.UsesPlugin(PluginType.Mq, new HashSet<string> { "Mq" }));
        Assert.Empty(model.TraySnapshot().Sources);
    }

    /// <summary>同一标识重启后旧回调不得影响新状态，失败、恢复、正常数据和停采均同步到卡片与托盘。</summary>
    [Fact]
    public async Task LateCallbacksCannotOverwriteRestartedDevice()
    {
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var node = Device();
        await ApplyAsync(model, node);
        var failed = new FakeDaq { SubscribeFailures = 1 };
        Attach(model, node.DaqDetails, failed);
        await model.Collect.ExecuteAsync(null);
        Assert.Equal(App.Translate("启动失败"), model.CollectStatus);
        Assert.Equal(1, failed.Disposals);

        var old = new FakeDaq();
        Attach(model, node.DaqDetails, old);
        await model.Collect.ExecuteAsync(null);
        Assert.True(model.IsRun);
        Assert.False(model.Collect.CanExecute(null));
        Assert.True(model.Stop.CanExecute(null));
        var data = Field<EventHandlerAsync<EventDataResult>>(model, "_dataEvent");
        var info = Field<EventHandlerAsync<EventInfoResult>>(model, "_infoEvent");
        await info(node.DaqDetails.Guid, EventInfoResult.CreateFailureResult("[ 重连中 ]"));
        Assert.Equal(App.Translate("重连中"), model.CollectStatus);
        Assert.Equal(TrayDeviceState.Reconnecting, model.TraySnapshot().State);
        await model.Stop.ExecuteAsync(null);
        Assert.Equal(1, old.Disposals);
        Assert.Equal(App.Translate("未采集"), model.CollectStatus);
        Assert.False(model.DeviceStatusChangLiang);

        var current = new FakeDaq();
        current.Values["D0"] = (short)5;
        Attach(model, node.DaqDetails, current);
        await model.Collect.ExecuteAsync(null);
        await data(node.DaqDetails.Guid, EventDataResult.CreateFailureResult("过期批次"));
        await info(node.DaqDetails.Guid, EventInfoResult.CreateFailureResult("[ 重连中 ]"));
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.CollectStatus) && model.CollectStatus == App.Translate("正常"))
                received.TrySetResult();
        };
        await current.PublishAsync();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(TrayDeviceState.Running, model.TraySnapshot().State);
        Assert.NotNull(model.UpdateTime);
        var time = model.UpdateTime;
        await ApplyAsync(model, node);
        Assert.Equal(1, current.Subscriptions);
        Assert.Equal(time, model.UpdateTime);
        await model.Stop.ExecuteAsync(null);
        Assert.True(model.Collect.CanExecute(null));
        Assert.False(model.Stop.CanExecute(null));
    }

    /// <summary>使用固定逻辑点名，使每次运行都能比对相同配置的复用行为。</summary>
    private static ProjectTreeViewModelCore Device() => new(new PluginConfigModel
    {
        Name = "Driver", SN = "Driver.demo.Daq.Config.json", Time = new DateTime(2020, 1, 1)
    })
    {
        Details = [new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0", Length = 1 })]
    };

    /// <summary>通过使设备不依赖控制台单例的回调接线，测试不会触发全局数据库初始化。</summary>
    private static Task ApplyAsync(ConsoleDeviceModel model, ProjectTreeViewModelCore node) =>
        model.SettingsAsync(node, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, new HashSet<string>());

    /// <summary>注入已有模拟连接，仍经过正式的 DqaHandler 打开、订阅、退订、释放和回调路径。</summary>
    private static void Attach(ConsoleDeviceModel model, PluginConfigModel device, FakeDaq driver)
    {
        var handler = new DqaHandler(device);
        Field<ConcurrentDictionary<string, IDaq>>(handler, "icoDaq")[device.Guid] = driver;
        typeof(ConsoleDeviceModel).GetField("daqHandler", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, handler);
    }

    /// <summary>取回订阅的原始事件委托，模拟已进入驱动事件队列但尚未执行的回调。</summary>
    private static T Field<T>(object owner, string name) =>
        Assert.IsType<T>(owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner));
}
