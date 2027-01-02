using Snet.Core.extend;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>验证单目标 UTF-8 输出、未知插件兼容性和精简字符串的中间分配，无网络和外部服务。</summary>
public sealed class ForwardingUtf8Tests
{
    /// <summary>同时覆盖中文、多级路径和已转义的层级分隔符。</summary>
    private const string Prefix = "厂区·设备%C2%B7一·";

    /// <summary>用于比较字符串分配的原始入口，只在初始化时绑定反射委托。</summary>
    private static readonly Func<IAddressModel, AddressValue, string?, string> Serialize =
        typeof(MqHandler).GetMethod("SerializeValue", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<IAddressModel, AddressValue, string?, string>>();

    /// <summary>替换目标连接，不绕过正式连接探测、状态记录或消息分发逻辑。</summary>
    private static MqHandler Attach(ConcurrentDictionary<string, MqHandler> handlers, PluginConfigModel target, IMq producer)
    {
        var handler = handlers[target.Guid] = MqHandler.CreateScoped(target);
        var field = typeof(MqHandler).GetField("icoMq", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsType<ConcurrentDictionary<string, IMq>>(field.GetValue(handler))[target.Guid] = producer;
        return handler;
    }

    /// <summary>以 SDK 原有格式为基准，逐字节检查单目标发送、非 UTF-8 回退、前缀切换及插件持有数组的生命周期。</summary>
    /// <param name="simplify">两种消息格式均需通过同一插件验证。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleTargetBytesMatchSdkForChangingSamples(bool simplify)
    {
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Address = "D0", Topic = "温度", SimplifyValue = simplify };
        var sample = new AddressValue
        {
            SN = "original", AddressName = "D0", Message = "诊断\n<>&", Time = DateTime.UnixEpoch,
            Quality = QualityType.Normal, AddressDataType = DataType.Double, OriginalValue = new byte[] { 0, 127, 255 }
        };
        var target = new PluginConfigModel { Type = PluginType.Mq };
        var sink = new SdkByteProducer();
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var owner = Attach(handlers, target, sink);
        object?[] readings =
        [
            null, true, -1m, 1.2345678901234567d, -0d, float.NaN, double.PositiveInfinity, double.NegativeInfinity,
            "", "换行\n\t\\\0\"<>&\u2028😀\ud800", new string('温', 1024), new string('测', 1025),
            Array.Empty<byte>(), new byte[] { 0, 254, 255 }, new byte[1024], new byte[1025], new[] { 1, 2, 3 },
            new sbyte[] { -128, -1, 0, 127 }, new[] { JsonTokenType.StartObject, JsonTokenType.Null },
            new { Unit = "℃", Values = new[] { 1.23, double.NaN } }, JsonSerializer.SerializeToElement(new { Count = 7 }),
            DateTimeOffset.UnixEpoch
        ];
        byte[]? previous = null;
        foreach (var encoding in new[] { EncodingType.UTF8, EncodingType.BigEndianUnicode, EncodingType.ASCII, EncodingType.UTF8 })
        foreach (var reading in readings)
        {
            point.EncodingType = encoding;
            sample.ResultValue = reading;
            sample.Time = sample.Time.AddTicks(1);
            var prefix = sample.Time.Ticks % 2 == 0 ? Prefix : "";
            var sn = prefix.Length > 0 ? prefix + point.Guid : sample.SN;
            var compact = sample.GetSimplify();
            compact.SN = sn;
            var full = new AddressValue
            {
                Quality = sample.Quality, Message = sample.Message, OriginalValue = sample.OriginalValue,
                ResultValue = sample.ResultValue, Time = sample.Time
            }.SET(sample);
            full.SN = sn;
            var expected = encoding.GetEncoding().GetBytes(simplify ? compact.ToJson(true) : full.ToJson(true));
            await MqHandler.ForwardAsync(handlers, [target], point, sample, prefix, static (_, _, _, _) => Task.CompletedTask, token);
            Assert.Equal(expected, sink.Bytes);
            Assert.Equal(point.Topic, sink.Topic);
            Assert.Equal(token, sink.Token);
            Assert.Equal("original", sample.SN);
            Assert.NotSame(previous, sink.Bytes);
            if (previous is not null) Assert.Equal(0xff, previous[0]);
            previous = sink.Bytes!;
            previous[0] = 0xff;
        }
        // 自定义插件跳过 JSON 校验时，原输入报错的消息不可因直出而流入发送队列。
        sample.ResultValue = new MalformedUtf8Value();
        Assert.Throws<InvalidOperationException>(() => Serialize(point, sample, Prefix));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MqHandler.ForwardAsync(
            handlers, [target], point, sample, Prefix, static (_, _, _, _) => Task.CompletedTask, token).AsTask());
        Assert.Same(previous, sink.Bytes);
        Assert.Equal(readings.Length * 4, owner.SentCount);
    }

    /// <summary>已连接的自定义协议仍调用字符串重载。第二次发送及与 SDK 混合转发均不可绕过重写。</summary>
    [Fact]
    public async Task CustomProtocolKeepsStringOverloadAfterOpening()
    {
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Topic = "topic", EncodingType = EncodingType.UTF8, SimplifyValue = true };
        var sample = new AddressValue { AddressName = "D0", ResultValue = 1 };
        var first = new PluginConfigModel { Type = PluginType.Mq };
        var second = new PluginConfigModel { Type = PluginType.Mq };
        var custom = new CustomTextProducer();
        var sdk = new SdkByteProducer();
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var one = Attach(handlers, first, custom);
        await using var two = Attach(handlers, second, sdk);
        foreach (var targets in new List<PluginConfigModel>[] { [first], [first], [second, first], [second, first] })
        {
            sample.ResultValue = one.SentCount;
            await MqHandler.ForwardAsync(handlers, targets, point, sample, Prefix, static (_, _, _, _) => Task.CompletedTask, token);
            Assert.Equal(Serialize(point, sample, Prefix), custom.Last.Text);
            Assert.Same(Encoding.UTF8, custom.Last.Encoding);
            Assert.Null(custom.Bytes);
            if (targets.Count == 2) Assert.Equal(Encoding.UTF8.GetBytes(custom.Last.Text), sdk.Bytes);
        }
        Assert.Equal(4, one.SentCount);
        Assert.Equal(2, two.SentCount);
    }

    /// <summary>显式字节接口与虚拟重载分开时，原字符串方法必须继续调用虚拟重载。</summary>
    [Fact]
    public async Task RemappedByteSlotKeepsInheritedTextPath()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        var producer = new RemappedByteProducer();
        await using var owner = Attach(handlers, target, producer);
        var point = new AddressModelCore { Address = "D1", Topic = "text", EncodingType = EncodingType.UTF8 };
        for (int i = 0; i < 3; i++)
        {
            var value = new AddressValue { AddressName = point.Address, ResultValue = i };
            await MqHandler.ForwardAsync(handlers, [target], point, value, Prefix,
                static (_, _, _, _) => Task.CompletedTask, TestContext.Current.CancellationToken);
            Assert.Equal(Encoding.UTF8.GetBytes(Serialize(point, value, Prefix)), producer.Bytes);
        }
        Assert.Equal(3, owner.SentCount);
    }

    /// <summary>正式管道在前一批已连接后移交单目标独占数组。驱动重用采样对象不能改变已经排队的消息。</summary>
    [Fact]
    public async Task ForwardingPipelinePreservesPayloadAcrossBatches()
    {
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Address = "D0", Topic = "sensor", EncodingType = EncodingType.UTF8, SimplifyValue = true };
        var sample = new AddressValue { AddressName = "D0", Quality = QualityType.Normal };
        var table = new ConcurrentDictionary<string, AddressValue> { ["D0"] = sample };
        var target = new PluginConfigModel { Type = PluginType.Mq, Name = "sink" };
        var bindings = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> { [point] = [target] };
        var graph = new CommunicationGraph("fixture", new() { Name = "driver" }, bindings, false);
        var index = new ForwardingIndex(graph, bindings, false);
        using var gate = new SemaphoreSlim(1, 1);
        var queue = new AcquisitionQueue(new DeviceSettingsSync(gate));
        var sink = new SdkByteProducer();
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var owner = Attach(handlers, target, sink);
        var receipts = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        await using var pipeline = new ForwardingPipeline(graph, handlers, "device", "device", Prefix, false, false,
            static text => text, static (message, _) => throw new InvalidOperationException(message),
            (_, _, result, _) => { receipts.Writer.TryWrite(result.Status); return Task.CompletedTask; }, token);
        foreach (var text in new[] { "预热", "温度\n<>&", "下一批" })
        {
            sample.ResultValue = text;
            var expected = Encoding.UTF8.GetBytes(Serialize(point, sample, Prefix));
            using var batch = await queue.StartAsync(new EventDataResult(true, "", table), token);
            Assert.True(await pipeline.DispatchAsync(batch, index));
            sample.ResultValue = "changed";
            Assert.True(await receipts.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.Equal(expected, sink.Bytes);
        }
        Assert.Equal(3, owner.SentCount);
    }

    /// <summary>
    /// 让中间目标的第一块超过积压上限，第二批必须停在该目标。解除背压后，
    /// 已接纳目标不能重复投递，后续目标仍须使用等待前生成的快照。
    /// </summary>
    [Fact]
    public async Task BackpressureResumesAtFirstUnacceptedTarget()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var first = new PluginConfigModel { Type = PluginType.Mq };
        var slow = new PluginConfigModel { Type = PluginType.Mq };
        var last = new PluginConfigModel { Type = PluginType.Mq };
        var point = new AddressModelCore { Address = "D1", Topic = "sensor", SimplifyValue = true, EncodingType = EncodingType.UTF8 };
        var fill = new AddressModelCore { Address = "D0", Topic = "fill", SimplifyValue = true };
        var bindings = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>
        {
            [fill] = [slow],
            [point] = [first, slow, last]
        };
        var graph = new CommunicationGraph("fixture", new() { Name = "driver" }, bindings, false);
        var index = new ForwardingIndex(graph, bindings, false);
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        var connection = DispatchProxy.Create<IMq, ControlledMq>();
        var blocked = (ControlledMq)connection;
        var release = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        blocked.Response = release.Task;
        var left = new SdkByteProducer();
        var right = new SdkByteProducer();
        await using var a = Attach(handlers, first, left);
        await using var b = Attach(handlers, slow, connection);
        await using var c = Attach(handlers, last, right);
        using var gate = new SemaphoreSlim(1, 1);
        var queue = new AcquisitionQueue(new DeviceSettingsSync(gate));
        var sample = new AddressValue { AddressName = point.Address, Quality = QualityType.Normal };
        var table = new ConcurrentDictionary<string, AddressValue> { [point.Address] = sample };
        var data = new EventDataResult(true, "", table);
        var filler = new ConcurrentDictionary<string, AddressValue>
        {
            [fill.Address] = new() { AddressName = fill.Address, Quality = QualityType.Normal, ResultValue = new string('a', 2 * 1024 * 1024) }
        };
        var expected = string.Empty;
        await using (var pipeline = new ForwardingPipeline(graph, handlers, "device", "device", Prefix, false, false,
            static text => text, static (message, _) => throw new InvalidOperationException(message),
            static (_, _, _, _) => Task.CompletedTask, token))
        {
            using var next = await queue.StartAsync(data, token);
            Task<bool> pending;
            try
            {
                using (var large = await queue.StartAsync(new EventDataResult(true, "", filler), token))
                    Assert.True(await pipeline.DispatchAsync(large, index));
                await blocked.Received.Task.WaitAsync(token);
                sample.ResultValue = "original";
                expected = Serialize(point, sample, Prefix);
                pending = pipeline.DispatchAsync(next, index).AsTask();
                Assert.False(pending.IsCompleted);
                sample.ResultValue = "changed";
            }
            finally { release.TrySetResult(OperateResult.CreateSuccessResult("ok")); }
            Assert.True(await pending.WaitAsync(token));
        }
        Assert.Equal(1, a.SentCount);
        Assert.Equal(2, b.SentCount);
        Assert.Equal(1, c.SentCount);
        Assert.Equal(expected, blocked.Messages[1].Content);
        Assert.Equal(left.Bytes, right.Bytes);
        Assert.Equal(blocked.Messages[1].Content, Encoding.UTF8.GetString(left.Bytes!));
        Assert.Equal(0, queue.Metrics.Snapshot().PendingBatches);
    }

    /// <summary>同线程预热后比较正式发送与先生成字符串再编码的分配。插件完成同步，循环内不额外生成任务。</summary>
    /// <param name="simplify">同时验证完整快照及精简快照。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleTargetAvoidsIntermediateMessageString(bool simplify)
    {
        const int count = 2048;
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Topic = "sensor", EncodingType = EncodingType.UTF8, SimplifyValue = simplify };
        var sample = new AddressValue { AddressName = "D0", Time = DateTime.UnixEpoch, ResultValue = 2.75d };
        var target = new PluginConfigModel { Type = PluginType.Mq };
        var sink = new SdkByteProducer();
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var owner = Attach(handlers, target, sink);
        List<PluginConfigModel> targets = [target];

        async Task<(long Allocated, long Length)> MeasureAsync(bool send)
        {
            sample.Time = DateTime.UnixEpoch;
            long length = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                sample.Time = sample.Time.AddTicks(1);
                if (send)
                {
                    await MqHandler.ForwardAsync(handlers, targets, point, sample, Prefix, static (_, _, _, _) => Task.CompletedTask, token);
                    length += sink.Bytes!.Length;
                }
                else length += Encoding.UTF8.GetBytes(Serialize(point, sample, Prefix)).Length;
            }
            return (GC.GetAllocatedBytesForCurrentThread() - start, length);
        }

        await MeasureAsync(true);
        await MeasureAsync(false);
        var baseline = await MeasureAsync(false);
        var current = await MeasureAsync(true);
        Assert.Equal(baseline.Length, current.Length);
        Assert.Equal(count * 2, owner.SentCount);
        TestContext.Current.TestOutputHelper!.WriteLine($"精简={simplify} 字符串再编码={baseline.Allocated / count} B/条，单目标={current.Allocated / count} B/条");
        Assert.True(current.Allocated + count * 256L < baseline.Allocated);
    }

    /// <summary>精简字符串和字节数组无需为内层 JSON 额外创建字符串。用等长字符串核对最终输出的实际成本。</summary>
    [Fact]
    public void SimplifiedStringAndBytesAllocateOnlyTheOutput()
    {
        const int count = 2048;
        var point = new AddressModelCore { SimplifyValue = true };
        var sample = new AddressValue { AddressName = "D0", Time = DateTime.UnixEpoch };
        foreach (var reading in new object[] { "温度\n<>&", new string('温', 128), new byte[64] })
        {
            sample.ResultValue = reading;
            long Measure(bool serialize)
            {
                int length = Serialize(point, sample, Prefix).Length;
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < count; i++)
                {
                    sample.Time = sample.Time.AddTicks(1);
                    GC.KeepAlive(serialize ? Serialize(point, sample, Prefix) : new string('X', length));
                }
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }
            Measure(true);
            Assert.True(Measure(true) <= Measure(false) + count * 4L);
        }
    }
}
