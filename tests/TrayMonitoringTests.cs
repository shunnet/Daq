using System.IO;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.viewModel;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>使用实际图谱、设备模型和内存中的消息替身，验证采样不会建立连接或操作设备。</summary>
public sealed class TrayMonitoringTests
{
    /// <summary>版本索引仅在刷新时读取，保留首次命中的版本并允许缺失文件。</summary>
    [Fact]
    public void VersionIndexIsStableForOneRefresh()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tray-versions-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Empty(PluginHandlerCore.GetPluginVersions(path));
            File.WriteAllText(path, """[{"Name":"Driver","Version":"2.0"},{"Name":"Driver","Version":"3.0"}]""");
            var versions = PluginHandlerCore.GetPluginVersions(path);
            File.WriteAllText(path, """[{"Name":"Driver","Version":"4.0"}]""");
            Assert.Equal("2.0", versions["Driver"]);
            Assert.Equal("4.0", PluginHandlerCore.GetPluginVersions(path)["Driver"]);
        }
        finally { File.Delete(path); }
    }

    /// <summary>项目各段名称含分隔符，停采时仍须保留真实层级和绑定，改名后设备标识不变。</summary>
    [Fact]
    public async Task WpfDeviceUsesTheConfiguredHierarchyWithoutOpeningConnections()
    {
        var device = new PluginConfigModel { Name = "Driver", SN = "Driver.demo.Daq.Config.json" };
        var target = new PluginConfigModel { Type = PluginType.Mq, Name = "Mq", SN = "Mq.out.Mq.Config.json" };
        var node = new ProjectTreeViewModelCore(device)
        {
            Name = "设备·一",
            Parent = new ProjectTreeViewModelCore("A > B") { Parent = new ProjectTreeViewModelCore("项目") },
            Details =
            [
                new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0" }, [new ProjectDetailsTreeViewModelCore(target)]),
                new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D1" }, [new ProjectDetailsTreeViewModelCore(target)])
            ]
        };
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        Task SyncAsync() => model.SettingsAsync(node, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, new HashSet<string>());
        await SyncAsync();
        var before = model.TraySnapshot();
        Assert.Equal(new[] { "项目", "A > B", "设备·一" }, before.Hierarchy);
        Assert.Equal(TrayDeviceState.Stopped, before.State);
        Assert.Equal(2, before.Points);
        var source = Assert.Single(before.Sources);
        Assert.Equal(TrayLinkState.Stopped, source.State);
        Assert.Equal(target.Guid, source.TargetId);
        Assert.Equal("out", source.TargetName);
        node.Name = "设备二";
        await SyncAsync();
        var after = model.TraySnapshot();
        Assert.Equal(device.Guid, before.Id);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal("设备二", after.Hierarchy[^1]);
        Assert.Equal("设备·一", before.Hierarchy[^1]);
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 5000; i++)
            {
                var current = model.TraySnapshot();
                Assert.Equal(current.Name, current.Hierarchy[^1]);
                Assert.Equal(current.Id, Assert.Single(current.Sources).DeviceId);
            }
        }, TestContext.Current.CancellationToken);
        for (var i = 0; i < 40; i++)
        {
            node.Name = $"设备{i}";
            node.DaqDetails = new PluginConfigModel { Name = "Driver", SN = $"Driver.demo{i}.Daq.Config.json" };
            await SyncAsync();
            Assert.Equal(node.DaqDetails.Guid, model.GraphId);
            Assert.Equal(model.GraphId, model.TraySnapshot().Id);
        }
        await reader;
    }

    /// <summary>订阅失败保留结果回调并清理设备，恢复后拒绝重复启动，手动停采时排队的重试不能重新启动。</summary>
    /// <param name="blocked">同时验证转发暂停不会阻止采集，且暂停本身不能成为重试依据。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrayOperationsRecheckStateAfterEnteringTheDeviceGate(bool blocked)
    {
        var device = new PluginConfigModel { Name = "Driver", SN = "Driver.demo.Daq.Config.json" };
        var node = new ProjectTreeViewModelCore(device)
        {
            Details = [new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0", Length = 1 })]
        };
        var errors = new List<string?>();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdStop = false;
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var duplicates = new HashSet<string>();
        if (blocked) duplicates.Add(MqHandler.CreateDeviceSnPrefix(node.GetHierarchyNames()));
        await model.SettingsAsync(node, (_, result) =>
        {
            if (!result.Status) errors.Add(result.Message);
            return Task.CompletedTask;
        }, _ =>
        {
            if (!holdStop) return Task.CompletedTask;
            stopEntered.TrySetResult();
            return releaseStop.Task;
        }, duplicates);

        var failed = new FakeDaq { SubscribeFailures = 1 };
        Attach(failed);
        Assert.True(await model.TryTrayOperationAsync(TrayOperation.Start));
        Assert.False(model.IsRun);
        Assert.Contains("模拟订阅失败", errors);
        Assert.Equal(1, failed.Disposals);
        Assert.False(await model.TryTrayOperationAsync(TrayOperation.Retry));

        var healthy = new FakeDaq();
        Attach(healthy);
        Assert.True(await model.TryTrayOperationAsync(TrayOperation.Start));
        Assert.True(model.IsRun, string.Join(Environment.NewLine, errors));
        Assert.Equal(blocked, model.TraySnapshot().Blocked);
        Assert.False(await model.TryTrayOperationAsync(TrayOperation.Start));
        Assert.False(await model.TryTrayOperationAsync(TrayOperation.Retry));
        var graph = (CommunicationGraph)typeof(ConsoleDeviceModel).GetField("_graph",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
        graph.RecordPoint("D0", false);
        Assert.True(TraySelection.CanExecute(model.TraySnapshot(), TrayOperation.Retry));
        holdStop = true;
        var manualStop = model.Stop.ExecuteAsync(null);
        Task<bool> retry;
        try
        {
            await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            retry = model.TryTrayOperationAsync(TrayOperation.Retry);
            Assert.False(retry.IsCompleted);
        }
        finally { releaseStop.TrySetResult(); }
        await manualStop;
        Assert.False(await retry);
        Assert.False(model.IsRun);
        Assert.Equal(1, healthy.Subscriptions);
        Assert.Equal(1, healthy.Disposals);
        Assert.False(await model.TryTrayOperationAsync(TrayOperation.Stop));
        await model.DisposeAsync();
        Assert.False(await model.TryTrayOperationAsync(TrayOperation.Start));

        void Attach(FakeDaq driver)
        {
            var handler = new DqaHandler(device);
            var cache = typeof(DqaHandler).GetField("icoDaq", BindingFlags.NonPublic | BindingFlags.Instance)!;
            ((ConcurrentDictionary<string, IDaq>)cache.GetValue(handler)!)[device.Guid] = driver;
            typeof(ConsoleDeviceModel).GetField("daqHandler", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(model, handler);
        }
    }

    /// <summary>采集、重连和点位异常分开判断，恢复后保留分类而不暴露插件原始错误，重启清零。</summary>
    [Fact]
    public void DeviceQualityAndIncidentHistoryFollowTheCurrentRun()
    {
        var plugin = new PluginConfigModel { Name = "Driver", Param = """{"HandleInterval":500,"Password":"secret"}""" };
        var graph = new CommunicationGraph("泵", plugin, new()
        {
            [new AddressModelCore { Address = "D0" }] = [],
            [new AddressModelCore { Address = "D1" }] = []
        }, false);
        TrayDevice Snapshot(bool running = true) => graph.TraySnapshot(running, new(), 88, ["项目", "泵"]);
        Assert.Equal(TrayDeviceState.NoData, Snapshot().State);
        Assert.Null(Snapshot().Quality);
        graph.RecordBatch();
        graph.RecordPoint("D0", true);
        var first = Snapshot();
        Assert.Equal(1, first.Sampled);
        Assert.Equal(100d, first.Quality);
        Assert.Equal(TrayDeviceState.Running, first.State);
        Assert.Equal(88, first.UptimeSeconds);
        Assert.Equal(2, first.Frequency);
        Assert.True(first.Updated > 0);
        graph.RecordPoint("D1", false);
        Assert.Equal(TrayDeviceState.Warning, Snapshot().State);
        Assert.Equal(50d, Snapshot().Quality);
        Assert.Equal("点位质量异常", Snapshot().LastError);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("secret"));
        Assert.True(Snapshot().PluginFailed);
        Assert.Equal(TrayDeviceState.Fault, Snapshot().State);
        Assert.Equal("采集异常", Snapshot().LastError);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("重连中 secret"));
        Assert.Equal(TrayDeviceState.Reconnecting, Snapshot().State);
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("重连成功"));
        Assert.Equal(TrayDeviceState.Warning, Snapshot().State);
        Assert.False(Snapshot().PluginFailed);
        graph.RecordPoint("D1", true);
        Assert.Equal("重连中", Snapshot().LastError);
        Assert.True(Snapshot().LastIncident > 0);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(Snapshot()));
        graph.RecordFailure();
        Assert.Equal(TrayDeviceState.Fault, Snapshot().State);
        Assert.Equal("整批采集失败", Snapshot().LastError);
        Assert.False(Snapshot().PluginFailed);
        Assert.Equal(0, Snapshot().Valid);
        var stopped = Snapshot(false);
        Assert.Equal(TrayDeviceState.Stopped, stopped.State);
        Assert.Equal(0, stopped.UptimeSeconds);
        Assert.Equal(0, stopped.Frequency);
        Assert.Equal(0, stopped.Updated);
        Assert.Null(stopped.LastError);
        graph.Reset();
        Assert.Null(Snapshot().Valid);
        Assert.Equal(0, Snapshot().LastIncident);
        Assert.Null(Snapshot().LastError);
    }

    /// <summary>多台同名设备绑定同一目标，速率按各自成功增量和真实间隔计算，质量按已采样点数加权。</summary>
    [Fact]
    public void SharedTargetAggregatesMixedResultsWithoutLosingSources()
    {
        var clock = new TrayTestClock();
        var monitor = new TrayMonitor(clock);
        var a = Device("A", 8, TrayLinkState.Online);
        var b = Device("B", 20, TrayLinkState.Online) with
        {
            State = TrayDeviceState.Warning, Points = 10, Sampled = 3, Valid = 2
        };
        var initial = monitor.Sample([a, b]);
        Assert.False(initial.HasRate);
        Assert.Equal(75d, initial.Quality);
        Assert.Equal(2, initial.Running);
        Assert.Equal(1, initial.Faulted);
        Assert.Equal(1, initial.Affected);
        Assert.False(initial.HasFailure);
        Assert.False(initial.Waiting);

        clock.Milliseconds = 2500;
        var frame = monitor.Sample([Device("B", 21, TrayLinkState.Failed), Device("A", 12, TrayLinkState.Online)]);
        var target = Assert.Single(frame.Targets);
        Assert.Equal(1, frame.Online);
        Assert.Equal(1, frame.Affected);
        Assert.True(frame.HasFailure);
        Assert.Equal(TrayLinkState.Failed, target.State);
        Assert.Equal(1, target.Online);
        Assert.Equal(1, target.Failed);
        Assert.Equal(33, target.Sent);
        Assert.Equal(5, target.Delta);
        Assert.True(frame.HasRate);
        Assert.Equal(2d, frame.Rate);
        Assert.Equal(frame.Rate, target.Rate);
        Assert.Equal(0.4d, frame.Devices[0].Rate);
        Assert.Equal(1.6d, frame.Devices[1].Rate);
        Assert.Equal(new[] { "B", "A" }, target.Sources.Select(source => source.DeviceId));
        Assert.False(initial.Targets[0].HasRate);
        Assert.Equal(0, initial.Targets[0].Delta);
    }

    /// <summary>删除、停采、计数回退和时间无增量均不得制造峰值；其他来源仍保持可计算。</summary>
    [Fact]
    public void RatesRestartIndependentlyAfterRemovalStopOrCounterReset()
    {
        var clock = new TrayTestClock();
        var monitor = new TrayMonitor(clock);
        var first = Device("A", 5, TrayLinkState.Online);
        var other = Device("B", 3, TrayLinkState.Online);
        monitor.Sample([first, other]);
        Assert.False(monitor.Sample([first, other]).HasRate);
        clock.Milliseconds += 1000;
        var unchanged = monitor.Sample([other]);
        Assert.True(unchanged.HasRate);
        Assert.Equal(0, unchanged.Rate);
        clock.Milliseconds += 1000;
        var readded = monitor.Sample([Device("A", 100, TrayLinkState.Online), Device("B", 4, TrayLinkState.Online)]);
        Assert.False(readded.Devices[0].HasRate);
        Assert.Equal(1, readded.Rate);
        clock.Milliseconds += 1000;
        Assert.False(monitor.Sample([first]).HasRate);
        clock.Milliseconds += 1000;
        var stopped = monitor.Sample([Device("A", 0, TrayLinkState.Stopped) with { State = TrayDeviceState.Stopped }]);
        Assert.Null(stopped.Quality);
        Assert.Equal(0, stopped.Running);
        clock.Milliseconds += 1000;
        Assert.False(monitor.Sample([first]).HasRate);
        Assert.Empty(monitor.Sample([]).Targets);
    }

    /// <summary>采集和转发异常按设备去重，部分等待、冲突暂停和主动停采的统计独立。</summary>
    [Fact]
    public void FailureAndWaitingFlagsIncludeOnlyRunningDevices()
    {
        var monitor = new TrayMonitor();
        var stopped = Device("A", 0, TrayLinkState.Stopped) with { State = TrayDeviceState.Stopped, Blocked = true };
        var waiting = Device("B", 0, TrayLinkState.Pending);
        var blocked = Device("C", 0, TrayLinkState.Blocked) with { Blocked = true };
        var failed = Device("D", 12, TrayLinkState.Failed) with { State = TrayDeviceState.Reconnecting };
        var frame = monitor.Sample([stopped, waiting, blocked, failed]);
        Assert.Equal(3, frame.Running);
        Assert.Equal(1, frame.Faulted);
        Assert.Equal(2, frame.Affected);
        Assert.Equal(1, frame.Retryable);
        Assert.True(frame.HasFailure);
        Assert.True(frame.Waiting);
        Assert.False(TraySelection.CanExecute(blocked, TrayOperation.Retry));
        var idle = monitor.Sample([stopped]);
        Assert.False(idle.HasFailure);
        Assert.False(idle.Waiting);
        Assert.Equal(0, idle.Affected);
        Assert.True(monitor.Sample([waiting with { State = TrayDeviceState.NoData, Sources = [] }]).Waiting);
    }

    /// <summary>新处理器即使成功数更高也不能沿用旧速率，连续在线时长来自已有发送结果。</summary>
    [Fact]
    public async Task SamplingUsesOnlyScopedSendResultsAndDetectsHandlerReplacement()
    {
        var target = new PluginConfigModel { Name = "Mq", Type = PluginType.Mq };
        var point = new AddressModelCore { Address = "D0", Topic = "fixture" };
        var graph = new CommunicationGraph("同名", new PluginConfigModel(), new() { [point] = [target] }, false);
        var connections = new ConcurrentDictionary<string, MqHandler>();
        var clock = new TrayTestClock();
        var monitor = new TrayMonitor(clock);
        TrayDevice Snapshot() => graph.TraySnapshot(true, connections, 12, ["同名"]);
        TrayTarget Next()
        {
            clock.Milliseconds += 1000;
            return Assert.Single(monitor.Sample([Snapshot()]).Targets);
        }
        Assert.Equal(TrayLinkState.Pending, Next().State);
        Assert.Empty(connections);
        var blocked = new CommunicationGraph("同名", new PluginConfigModel(), new() { [point] = [target] }, true);
        Assert.Equal(TrayLinkState.Blocked, Assert.Single(blocked.TraySnapshot(true, connections, 12, ["同名"]).Sources).State);

        await using var one = MqHandler.CreateScoped(target);
        await using var two = MqHandler.CreateScoped(target);
        var firstMq = Inject(one, target.Guid);
        var secondMq = Inject(two, target.Guid);
        var sample = new AddressValue { SN = point.Guid, AddressName = point.Address, ResultValue = 1, Quality = QualityType.Normal };
        connections[target.Guid] = one;
        Assert.True((await one.ProduceAsync(target.Guid, point, sample)).Status);
        typeof(MqHandler).GetField("_onlineSince", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(one, DateTimeOffset.UtcNow.AddSeconds(-12).ToUnixTimeMilliseconds());
        var first = Next();
        Assert.True(first.OnlineSeconds >= 12);
        Assert.False(first.HasRate);
        Assert.True((await one.ProduceAsync(target.Guid, point, sample)).Status);
        Assert.Equal(1, Next().Rate);
        for (var i = 0; i < 4; i++)
            Assert.True((await two.ProduceAsync(target.Guid, point, sample)).Status);
        connections[target.Guid] = two;
        Assert.False(Next().HasRate);
        Assert.True(Next().HasRate);
        graph.Reset();
        Assert.False(Next().HasRate);
        Assert.Equal(2, firstMq.Messages.Count);
        Assert.Equal(4, secondMq.Messages.Count);
    }

    /// <summary>注入内存消息替身，实际计数和最近结果均由正式处理器写入。</summary>
    /// <param name="handler">本轮测试独占的处理器。</param>
    /// <param name="id">消息配置标识。</param>
    /// <returns>可核对调用次数的消息替身。</returns>
    private static CodeQualityTests.FakeMq Inject(MqHandler handler, string id)
    {
        var mq = DispatchProxy.Create<IMq, CodeQualityTests.FakeMq>();
        var cache = typeof(MqHandler).GetField("icoMq", BindingFlags.NonPublic | BindingFlags.Instance)!;
        ((ConcurrentDictionary<string, IMq>)cache.GetValue(handler)!)[id] = mq;
        return (CodeQualityTests.FakeMq)mq;
    }

    /// <summary>生成一台单点、单目标设备的指定计数快照。</summary>
    /// <param name="id">设备标识。</param>
    /// <param name="sent">成功消息总数。</param>
    /// <param name="state">最后发送结果。</param>
    /// <returns>可用于速率边界测试的独立快照。</returns>
    private static TrayDevice Device(string id, long sent, TrayLinkState state) => new()
    {
        Id = id, Name = "同名", State = TrayDeviceState.Running, Points = 1, Sampled = 1, Valid = 1,
        Sources = [new TraySource { DeviceId = id, DeviceName = "同名", TargetId = "MQ", Sent = sent, State = state }]
    };
}
