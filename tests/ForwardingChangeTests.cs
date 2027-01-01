using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.viewModel;
using Snet.Iot.Daq.Web.Services;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>两端均通过正式数据通道、目标处理器及图谱统计验证转发调整，不依赖网络、真实 MQ 或现场采集插件。</summary>
[Collection(nameof(WebBuiltInServiceTests))]
public sealed class ForwardingChangeTests
{
    /// <summary>仅读取测试设备持有的私有实例成员。</summary>
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>大量地址复用同一目标时摘要长度恒定，更改历史副本中的参数也必须被识别。</summary>
    [Fact]
    public void CompactSignaturesKeepRepeatedTargetParametersOutOfPerPointData()
    {
        var (device, _, target, second) = Device();
        target.Param = new string('x', 1024);
        var bindings = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>();
        for (int i = 0; i < 1024; i++) bindings[new AddressModelCore { Address = $"D{i}" }] = [target];
        var signature = DeviceSettings.CreateSignature(device, bindings);
        Assert.Equal(128, signature.Length);
        Assert.DoesNotContain(target.Param, signature);
        var list = bindings.First().Value;
        list.Add(second);
        var two = DeviceSettings.CreateSignature(device, bindings);
        Assert.Equal(signature[..64], two[..64]);
        Assert.NotEqual(signature[64..], two[64..]);
        list.Reverse();
        Assert.Equal(two, DeviceSettings.CreateSignature(device, bindings));
        list.Remove(second);
        var copy = target.ConnectionSnapshot();
        list[0] = copy;
        Assert.Equal(signature, DeviceSettings.CreateSignature(device, bindings));
        var shared = DeviceSettings.Snapshot(bindings).Values;
        var cloned = shared.First().Single();
        Assert.NotSame(target, cloned);
        Assert.All(shared, targets => Assert.Same(cloned, targets.Single()));
        copy.Param = "not-the-original";
        var conflict = DeviceSettings.CreateSignature(device, bindings);
        Assert.NotEqual(signature[..64], conflict[..64]);
        Assert.DoesNotContain(copy.Param, conflict);
        copy.Param = "edited-again";
        Assert.NotEqual(conflict, DeviceSettings.CreateSignature(device, bindings));
        var snapshot = DeviceSettings.Snapshot(bindings);
        Assert.Contains(snapshot.Values, targets => targets.Single().Param == copy.Param);
        Assert.Contains(snapshot.Values, targets => targets.Single().Param == target.Param);
    }

    /// <summary>挂起时第二次编辑改为采集设置，恢复后必须重读项目并先退出批次门，再等待停采。</summary>
    [Fact]
    public async Task AcquisitionEditWhileWaitingForForwardingRechecksSettingsAndReleasesBatch()
    {
        var token = TestContext.Current.CancellationToken;
        var (device, point, _, _) = Device();
        using var operation = new SemaphoreSlim(1, 1);
        var sync = new DeviceSettingsSync(operation);
        var changes = new List<DeviceChangeKind>();
        async Task StopAsync()
        {
            // 实际停采要等待正在退出的消费者，预先占住此门会造成互相等待。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await sync.BeginBatchAsync(timeout.Token);
            sync.EndBatch();
        }
        async Task<bool?> Apply()
        {
            await operation.WaitAsync(token);
            try
            {
                return await sync.ApplyAsync(device, new HashSet<string>(), () => false, () => sync.Initialized,
                    StopAsync, (kind, _, _) => changes.Add(kind));
            }
            finally { operation.Release(); }
        }
        Assert.False(await Apply());
        await sync.BeginBatchAsync(token);
        Task<bool?> change;
        try
        {
            // 没有行为变化时不应等待当前批次结束。
            var same = Apply();
            Assert.True(same.IsCompletedSuccessfully);
            Assert.False(await same);
            point.Topic = "after";
            change = Apply();
            Assert.False(change.IsCompleted);
            point.Address = "D1";
        }
        finally { sync.EndBatch(); }
        Assert.True(await change.WaitAsync(TimeSpan.FromSeconds(10), token));
        Assert.Equal([DeviceChangeKind.Acquisition, DeviceChangeKind.None, DeviceChangeKind.Acquisition], changes);
    }

    /// <summary>较早的同步已让出操作门，后来的提交必须使其过期，不能让旧配置再次替换新绑定。</summary>
    [Fact]
    public async Task NewerRefreshSupersedesWaitingForwardingChanges()
    {
        var token = TestContext.Current.CancellationToken;
        var (device, point, _, _) = Device();
        using var operation = new SemaphoreSlim(1, 1);
        var sync = new DeviceSettingsSync(operation);
        var published = new List<string>();
        async Task<bool?> Apply()
        {
            await operation.WaitAsync(token);
            try
            {
                return await sync.ApplyAsync(device, new HashSet<string>(), () => false, () => sync.Initialized,
                    () => throw new InvalidOperationException(), (_, snapshot, _) => published.Add(snapshot.Keys.Single().Topic));
            }
            finally { operation.Release(); }
        }
        Assert.False(await Apply());
        await sync.BeginBatchAsync(token);
        Task<bool?> older;
        Task<bool?> newer;
        try
        {
            point.Topic = "intermediate";
            older = Apply();
            Assert.False(older.IsCompleted);
            point.Topic = "latest";
            newer = Apply();
            Assert.False(newer.IsCompleted);
        }
        finally { sync.EndBatch(); }
        Assert.Null(await older.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.False(await newer.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Equal(["before", "latest"], published);
    }

    /// <summary>挂起第一批的一个目标，修改源对象并摘除目标。列表中第二张点表仍必须用原主题和两条原连接。</summary>
    [Fact]
    public async Task WpfKeepsTheWholeBatchOnItsOriginalTargetsAndDoesNotRestartTheDriver()
    {
        var token = TestContext.Current.CancellationToken;
        var (device, point, obsolete, retained) = Device();
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Apply() => model.SettingsAsync(device, (plugin, _) =>
        {
            if (plugin.Guid == retained.Guid && CurrentCount() == 3) next.TrySetResult();
            return Task.CompletedTask;
        }, _ => Task.CompletedTask, new HashSet<string>());
        long CurrentCount() => Field<ConcurrentDictionary<string, MqHandler>>(model, "mqHandlers")[retained.Guid].SentCount;
        await Apply();
        var original = model.CurrentGraph;
        var handler = new DqaHandler(device.DaqDetails);
        var driver = new FakeDaq();
        Field<ConcurrentDictionary<string, IDaq>>(handler, "icoDaq")[device.DaqDetails.Guid] = driver;
        typeof(ConsoleDeviceModel).GetField("daqHandler", Instance)!.SetValue(model, handler);
        await model.Collect.ExecuteAsync(null);
        Assert.True(model.IsRun);
        var cache = Field<ConcurrentDictionary<string, MqHandler>>(model, "mqHandlers");
        var old = Attach(cache, obsolete);
        var live = Attach(cache, retained);
        var completion = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        old.Response = completion.Task;
        Task change;
        try
        {
            await driver.PublishRawAsync(new List<ConcurrentDictionary<string, AddressValue>> { Sample(), Sample() });
            await old.Received.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            point.Topic = "after";
            point.SimplifyValue = true;
            device.Details[0].Children.RemoveAt(0);
            change = Apply();
            Assert.False(change.IsCompleted);
            Assert.Equal(0, old.DisposeCount);
        }
        finally { completion.TrySetResult(OperateResult.CreateSuccessResult("ok")); }
        await change.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(model.IsRun);
        Assert.Equal(1, driver.Subscriptions);
        Assert.Equal(0, driver.Disposals);
        Assert.Equal(1, old.DisposeCount);
        Assert.Equal(0, live.DisposeCount);
        Assert.Equal(2, old.Messages.Count);
        Assert.Equal(2, live.Messages.Count);
        Assert.All(old.Messages, message => Assert.Equal("before", message.Topic));
        Assert.Same(old.Messages[1].Content, live.Messages[1].Content);
        Assert.NotSame(old.Messages[0].Content, old.Messages[1].Content);
        Assert.Same(original, model.CurrentGraph);
        Assert.Equal(1, model.TraySnapshot().Valid);
        Assert.Single(model.TraySnapshot().Sources);
        await driver.PublishRawAsync(Sample());
        await next.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal("after", live.Messages[2].Topic);
        Assert.Contains("\"VAL\"", live.Messages[2].Content);
        Assert.Equal(2, old.Messages.Count);
        retained.Param = "replacement";
        await Apply();
        Assert.Equal(1, live.DisposeCount);
        Assert.Empty(cache);
        Assert.Equal(1, driver.Subscriptions);
        Assert.True(model.IsRun);
    }

    /// <summary>热切换正在等待依赖停采令牌的插件。真实停采命令应能进入，取消发送并正常关闭，不被挂起的更新重启。</summary>
    /// <param name="shutdown">真模拟整个控制台退出，假使用单台设备的手动停采命令。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WpfStopCanCancelAnInFlightSendDuringForwardingRefresh(bool shutdown)
    {
        var token = TestContext.Current.CancellationToken;
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (device, point, first, second) = Device();
        await using var model = new ConsoleDeviceModel(_ => "fixture", () => null);
        Task Apply() => model.SettingsAsync(device, (_, _) => Task.CompletedTask, _ => Task.CompletedTask,
            new HashSet<string>(), "fixture", stopping.Token);
        await Apply();
        var handler = new DqaHandler(device.DaqDetails);
        var driver = new FakeDaq();
        Field<ConcurrentDictionary<string, IDaq>>(handler, "icoDaq")[device.DaqDetails.Guid] = driver;
        typeof(ConsoleDeviceModel).GetField("daqHandler", Instance)!.SetValue(model, handler);
        await model.Collect.ExecuteAsync(null);
        Assert.True(model.IsRun);
        var cache = Field<ConcurrentDictionary<string, MqHandler>>(model, "mqHandlers");
        var targets = new[] { Attach(cache, first), Attach(cache, second) };
        var blocked = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var plugin in targets)
        {
            plugin.Response = blocked.Task;
            plugin.ObserveCancellation = true;
        }
        try
        {
            await driver.PublishRawAsync(Sample());
            await Task.WhenAny(targets.Select(plugin => plugin.Received.Task)).WaitAsync(TimeSpan.FromSeconds(5), token);
            point.Topic = "new-topic";
            var update = Apply();
            Assert.False(update.IsCompleted);
            var stop = shutdown ? stopping.CancelAsync() : model.Stop.ExecuteAsync(null);
            await Task.WhenAll(update, stop).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(model.IsRun);
            Assert.Equal(1, driver.Subscriptions);
            Assert.Equal(1, driver.Disposals);
            Assert.Equal("new-topic", Field<ConcurrentDictionary<string, IAddressModel>>(model, "_addressIndex")["D0"].Topic);
            Assert.Empty(cache);
            Assert.All(targets, plugin => Assert.Equal(1, plugin.DisposeCount));
            Assert.Single(targets.SelectMany(plugin => plugin.Messages));
        }
        finally { blocked.TrySetResult(OperateResult.CreateSuccessResult("cleanup")); }
    }

    /// <summary>真实 Web 消费循环在首个目标抛错后仍继续发送，共用报文引用，计数和状态各自独立。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebSerializesOnceAndRecordsFailuresPerTarget(bool simplify)
    {
        var (device, point, healthy, failed) = Device();
        point.SimplifyValue = simplify;
        await using var runtime = new DeviceRuntime(device, () => null, _ => { }, _ => { }, new LocalizationService(), new object());
        var apply = typeof(DeviceRuntime).GetMethod("ApplySettingsAsync", Instance)!
            .CreateDelegate<Func<IProjectTreeViewModel, IReadOnlySet<string>, IReadOnlyDictionary<string, string>, Task>>(runtime);
        await apply(device, new HashSet<string>(), new Dictionary<string, string>());
        typeof(DeviceRuntime).GetProperty(nameof(DeviceRuntime.IsRun))!.SetValue(runtime, true);
        var graph = Field<CommunicationGraph>(runtime, "_graph");
        var cache = Field<ConcurrentDictionary<string, MqHandler>>(runtime, "_mqHandlers");
        var ok = Attach(cache, healthy);
        var bad = Attach(cache, failed);
        bad.Response = Task.FromException<OperateResult>(new InvalidOperationException("plugin failure"));
        var queue = Channel.CreateBounded<EventDataResult>(1);
        typeof(DeviceRuntime).GetField("_dataChannel", Instance)!.SetValue(runtime, queue);
        Assert.True(queue.Writer.TryWrite(new EventDataResult(true, "", Sample())));
        queue.Writer.Complete();
        await typeof(DeviceRuntime).GetMethod("ConsumeAsync", Instance)!.CreateDelegate<Func<CancellationToken, Task>>(runtime)
            (TestContext.Current.CancellationToken);
        var payload = Assert.Single(ok.Messages).Content;
        Assert.Same(payload, Assert.Single(bad.Messages).Content);
        Assert.Contains(simplify ? "\"VAL\"" : "\"ResultValue\"", payload);
        Assert.Equal(1, cache[healthy.Guid].SentCount);
        Assert.Equal(0, cache[failed.Guid].SentCount);
        Assert.True(cache[healthy.Guid].LastSendSucceeded);
        Assert.False(cache[failed.Guid].LastSendSucceeded);
        Assert.Equal("正常", graph.CollectionStatus);
        var update = runtime.UpdateTime;
        device.Details[0].Children.RemoveAt(1);
        await apply(device, new HashSet<string>(), new Dictionary<string, string>());
        Assert.True(runtime.IsRun);
        Assert.Same(graph, Field<CommunicationGraph>(runtime, "_graph"));
        Assert.Equal(update, runtime.UpdateTime);
        Assert.Equal("正常", graph.CollectionStatus);
        Assert.Single(cache);
        Assert.Equal(1, cache[healthy.Guid].SentCount);
        Assert.Equal(1, bad.DisposeCount);
        Assert.Equal(0, ok.DisposeCount);
    }

    /// <summary>Web 管理器全停或退出时，在途发送正在等待停止令牌，热更新不能反向阻止管理器发出停止请求。</summary>
    /// <param name="dispose">释放整个管理器，或只执行全停并验证后续同步可继续。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WebShutdownInterruptsQueuedRefreshBeforeAwaitingConsumers(bool dispose) =>
        WebStateFixture.WithStateAsync(async (state, log) =>
        {
            var token = TestContext.Current.CancellationToken;
            var (device, point, first, second) = Device();
            await using var manager = new DeviceRuntimeManager(log, state);
            state.ProjectDict.Add(device);
            await manager.SyncFromProjectsAsync(state);
            var runtime = Assert.Single(manager.Runtimes);
            var cache = Field<ConcurrentDictionary<string, MqHandler>>(runtime, "_mqHandlers");
            var targets = new[] { Attach(cache, first), Attach(cache, second) };
            var blocked = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var plugin in targets)
            {
                plugin.Response = blocked.Task;
                plugin.ObserveCancellation = true;
            }

            // 通过实际消费循环模拟正在运行的 Web 订阅。令牌和任务交由原停采流程回收。
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            typeof(DeviceRuntime).GetProperty(nameof(DeviceRuntime.IsRun))!.SetValue(runtime, true);
            typeof(DeviceRuntime).GetField("_cts", Instance)!.SetValue(runtime, session);
            var queue = Channel.CreateBounded<EventDataResult>(1);
            typeof(DeviceRuntime).GetField("_dataChannel", Instance)!.SetValue(runtime, queue);
            Assert.True(queue.Writer.TryWrite(new EventDataResult(true, "", Sample())));
            queue.Writer.Complete();
            var consumer = typeof(DeviceRuntime).GetMethod("ConsumeAsync", Instance)!
                .CreateDelegate<Func<CancellationToken, Task>>(runtime)(session.Token);
            typeof(DeviceRuntime).GetField("_consumeTask", Instance)!.SetValue(runtime, consumer);
            try
            {
                await Task.WhenAny(targets.Select(plugin => plugin.Received.Task)).WaitAsync(TimeSpan.FromSeconds(5), token);
                point.Topic = "last-topic";
                var refresh = manager.SyncFromProjectsAsync(state);
                var stop = dispose ? manager.DisposeAsync().AsTask() : manager.StopAllAsync();
                await Task.WhenAll(refresh, stop).WaitAsync(TimeSpan.FromSeconds(5), token);
                Assert.False(runtime.IsRun);
                Assert.Empty(cache);
                Assert.All(targets, plugin => Assert.Equal(1, plugin.DisposeCount));
                Assert.Single(targets.SelectMany(plugin => plugin.Messages));
                if (dispose) Assert.Empty(manager.Runtimes);
                else
                {
                    Assert.Equal("last-topic", CurrentTopic());
                    point.Topic = "next-round";
                    await manager.SyncFromProjectsAsync(state);
                    Assert.Equal("next-round", CurrentTopic());
                }
                string CurrentTopic() => Field<ConcurrentDictionary<string, IAddressModel>>(runtime, "_addressIndex")["D0"].Topic;
            }
            finally { blocked.TrySetResult(OperateResult.CreateSuccessResult("cleanup")); }
        });

    /// <summary>路径冲突时仍统计好点，即使刚切换主题，两条转发连接也不能因收到采样而发送。</summary>
    [Fact]
    public async Task WebDuplicatePathKeepsAcquisitionAndSkipsForwarding()
    {
        var (device, point, first, second) = Device();
        await using var runtime = new DeviceRuntime(device, () => null, _ => { }, _ => { }, new LocalizationService(), new object());
        var apply = typeof(DeviceRuntime).GetMethod("ApplySettingsAsync", Instance)!
            .CreateDelegate<Func<IProjectTreeViewModel, IReadOnlySet<string>, IReadOnlyDictionary<string, string>, Task>>(runtime);
        var blocked = new HashSet<string> { MqHandler.CreateDeviceSnPrefix(device.GetHierarchyNames()) };
        await apply(device, blocked, new Dictionary<string, string>());
        var cache = Field<ConcurrentDictionary<string, MqHandler>>(runtime, "_mqHandlers");
        var one = Attach(cache, first);
        var two = Attach(cache, second);
        point.Topic = "new-topic";
        await apply(device, blocked, new Dictionary<string, string>());
        var queue = Channel.CreateBounded<EventDataResult>(1);
        typeof(DeviceRuntime).GetField("_dataChannel", Instance)!.SetValue(runtime, queue);
        Assert.True(queue.Writer.TryWrite(new EventDataResult(true, "", Sample())));
        queue.Writer.Complete();
        await typeof(DeviceRuntime).GetMethod("ConsumeAsync", Instance)!.CreateDelegate<Func<CancellationToken, Task>>(runtime)
            (TestContext.Current.CancellationToken);
        Assert.True(runtime.LedGreen);
        Assert.Empty(one.Messages);
        Assert.Empty(two.Messages);
        Assert.Equal(2, cache.Count);
    }

    /// <summary>第一目标的发送仍在进行时取消，必须完成本次记账并跳过剩余目标，不能提前销毁连接。</summary>
    [Fact]
    public async Task CancellationWaitsForCurrentTargetAndSkipsTheNext()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, point, first, second) = Device();
        var cache = new ConcurrentDictionary<string, MqHandler>();
        var sending = Attach(cache, first);
        var skipped = Attach(cache, second);
        await using var firstHandler = cache[first.Guid];
        await using var secondHandler = cache[second.Guid];
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var completion = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        sending.Response = completion.Task;
        var reports = new List<string>();
        var send = MqHandler.ForwardAsync(cache, [first, second], point, Sample()["D0"], "device·",
            (plugin, _, _, _) =>
            {
                reports.Add(plugin.Guid);
                return Task.CompletedTask;
            }, stopping.Token).AsTask();
        try
        {
            await sending.Received.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await stopping.CancelAsync();
            Assert.True(sending.SendToken.IsCancellationRequested);
            Assert.False(send.IsCompleted);
            Assert.Equal(0, sending.DisposeCount);
        }
        finally
        {
            completion.TrySetResult(OperateResult.CreateSuccessResult("ok"));
            await send.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        Assert.Equal(first.Guid, Assert.Single(reports));
        Assert.Equal(1, firstHandler.SentCount);
        Assert.Empty(skipped.Messages);
        Assert.Null(secondHandler.LastSendSucceeded);
    }

    /// <summary>免建子点模型后，主题与身份仍取自逻辑地址，解包值的编码和子项日志名称不能被父地址覆盖。</summary>
    [Fact]
    public async Task UnpackedPointKeepsItsEncodingAndNameWithoutChangingParent()
    {
        var (_, point, target, _) = Device();
        point.EncodingType = EncodingType.UTF8;
        var value = Sample()["D0"];
        value.EncodingType = EncodingType.Unicode;
        var cache = new ConcurrentDictionary<string, MqHandler>();
        var sink = Attach(cache, target);
        await using var handler = cache[target.Guid];
        var reported = new List<string>();
        Task Report(PluginConfigModel plugin, string name, OperateResult result, CancellationToken token)
        {
            reported.Add(name);
            return Task.CompletedTask;
        }

        var token = TestContext.Current.CancellationToken;
        await MqHandler.ForwardAsync(cache, [target], point, value, "device·", Report, token, "child");
        Assert.Equal(System.Text.Encoding.Unicode.CodePage, sink.CodePage);
        var packet = Assert.Single(sink.Messages);
        Assert.Equal(point.Topic, packet.Topic);
        Assert.Contains(point.Guid, packet.Content);
        await MqHandler.ForwardAsync(cache, [target], point, value, "device·", Report, token);
        Assert.Equal(System.Text.Encoding.UTF8.CodePage, sink.CodePage);
        Assert.Equal(["child", "D0"], reported);
        Assert.Equal(packet, sink.Messages[1]);
    }

    /// <summary>同一逻辑点下挂两个独立目标，使用稳定的名称和主题以便核对切换前后的报文。</summary>
    private static (ProjectTreeViewModelCore, AddressModelCore, PluginConfigModel, PluginConfigModel) Device()
    {
        var first = new PluginConfigModel { Name = "one", Type = PluginType.Mq };
        var second = new PluginConfigModel { Name = "two", Type = PluginType.Mq };
        var point = new AddressModelCore { Address = "D0", Length = 1, Topic = "before" };
        var node = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "driver" }) { Name = "first" };
        node.Details.Add(new ProjectDetailsTreeViewModelCore(point,
            [new ProjectDetailsTreeViewModelCore(first), new ProjectDetailsTreeViewModelCore(second)]));
        return (node, point, first, second);
    }

    /// <summary>每次都创建独立采样，验证复用范围不超出单次发送。</summary>
    private static ConcurrentDictionary<string, AddressValue> Sample() => new()
    {
        ["D0"] = new() { AddressName = "D0", ResultValue = 42, Quality = QualityType.Normal }
    };

    /// <summary>直接在本设备独占连接缓存中注入 IMq，不替换正式计时、消费、序列化和清理逻辑。</summary>
    private static ControlledMq Attach(ConcurrentDictionary<string, MqHandler> cache, PluginConfigModel target)
    {
        var connection = DispatchProxy.Create<IMq, ControlledMq>();
        var handler = cache[target.Guid] = MqHandler.CreateScoped(target);
        Field<ConcurrentDictionary<string, IMq>>(handler, "icoMq")[target.Guid] = connection;
        return (ControlledMq)(object)connection;
    }

    /// <summary>仅为测试取出宿主已有的通道、图谱和缓存，避免扩大运行时公共接口。</summary>
    private static T Field<T>(object owner, string name) =>
        Assert.IsType<T>(owner.GetType().GetField(name, Instance)!.GetValue(owner));
}
