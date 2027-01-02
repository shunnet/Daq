using Snet.Core.extend;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>验证转发热路径的报文、重入隔离和分配量，不启动设备或消息服务。</summary>
public sealed class ForwardingAllocationTests
{
    /// <summary>一次性绑定正式序列化入口。实际测量只调用强类型委托，不把反射开销算进单次报文。</summary>
    private static readonly Func<IAddressModel, AddressValue, string?, string> Serialize =
        typeof(MqHandler).GetMethod("SerializeValue", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<IAddressModel, AddressValue, string?, string>>();

    /// <summary>连续处理不同种类的动态值，逐字符核对字段顺序、缩进、转义、浮点表示和精简值的二次编码。</summary>
    /// <param name="simplify">选择 SDK 的精简消息或完整采样消息。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PayloadMatchesSdkForDynamicValuesAndChangedIdentities(bool simplify)
    {
        var point = new AddressModelCore { Guid = "point-A", SimplifyValue = simplify };
        var value = Sample();
        object?[] results =
        [
            null, true, false, -17, ulong.MaxValue, -0d, 1.2345678901234567, 0.0100m, float.NaN,
            double.PositiveInfinity, double.NegativeInfinity, "温度 \r\n\"<>\\新值", new byte[] { 0, 253, 254 },
            new[] { 1, 2, 3 }, new { Unit = "℃", Values = new[] { 1.23, double.NaN } },
            JsonSerializer.SerializeToElement(new { Valid = true, Count = 7 }), DateTime.UnixEpoch
        ];
        foreach (var prefix in new string?[] { "设备一·", "设备二·", "", null, "设备二·" })
        {
            foreach (var result in results)
            {
                value.ResultValue = result;
                value.Time = value.Time.AddTicks(3);
                var expected = Materialize(point, value, prefix);
                Assert.Equal(expected, Serialize(point, value, prefix));
                Assert.Equal("original", value.SN);
                Assert.Same(result, value.ResultValue);
            }
            // 长度相同但内容不同的标识与路径不能命中旧缓存。
            point.Guid = point.Guid == "point-A" ? "point-B" : "point-A";
        }
    }

    /// <summary>精简值内层仍需逐字符匹配 SDK。覆盖整数边界、保留小数位的 decimal、指数、负零与非有限浮点。</summary>
    [Fact]
    public void SimplifiedScalarValuesKeepSdkRepresentationAcrossCultures()
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            var point = new AddressModelCore { Guid = "number", SimplifyValue = true };
            var value = Sample();
            object[] readings =
            [
                byte.MaxValue, sbyte.MinValue, short.MinValue, ushort.MaxValue, int.MinValue, uint.MaxValue, long.MinValue,
                ulong.MaxValue, decimal.MinValue, 0.0000000000000000000000000001m, -2.0100m, -0.00m, (Half)0.125,
                0f, -0f, float.Epsilon, float.MinValue, float.MaxValue, float.PositiveInfinity, float.NegativeInfinity,
                float.NaN, -0d, 1e-5d, 1e20d, double.Epsilon, double.MaxValue, double.MinValue, double.NaN,
                true, false, "7.03", "负数\\n\\t\\u0000", QualityType.Normal, DateTimeOffset.UnixEpoch
            ];
            foreach (var reading in readings)
            {
                value.ResultValue = reading;
                Assert.Equal(Materialize(point, value, "zone·"), Serialize(point, value, "zone·"));
            }
            // 运行时的浮点格式会按数量级选择定点或科学计数法，额外覆盖跨量级和混合尾数。
            var random = new Random(1979);
            for (int i = 0; i < 512; i++)
            {
                value.ResultValue = BitConverter.Int64BitsToDouble(random.NextInt64()) * (i % 2 == 0 ? -1 : 1);
                Assert.Equal(Materialize(point, value, null), Serialize(point, value, null));
                value.ResultValue = BitConverter.Int32BitsToSingle(random.Next()) * (i % 2 == 0 ? -1 : 1);
                Assert.Equal(Materialize(point, value, null), Serialize(point, value, null));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = original; }
    }

    /// <summary>动态集合可在枚举时补充诊断信息。读取采样字段的先后顺序须保持 SDK GetSimplify 的行为。</summary>
    [Fact]
    public void DynamicValueIsSerializedOnceAtTheSamePositionAsTheSdk()
    {
        var point = new AddressModelCore { Guid = "dynamic", SimplifyValue = true };
        int enumerations = 0;
        AddressValue Create()
        {
            var sample = Sample();
            IEnumerable<int> Read()
            {
                enumerations++;
                sample.Message = "读取完成";
                sample.AddressName = "新地址";
                yield return 42;
            }
            sample.ResultValue = Read();
            return sample;
        }
        var expected = Materialize(point, Create(), "device·");
        Assert.Equal(expected, Serialize(point, Create(), "device·"));
        Assert.Equal(2, enumerations);
    }

    /// <summary>用户自定义集合在 JSON 序列化中可再次发送。内层采样与异常路径不得污染外层或下一条消息。</summary>
    /// <param name="simplify">两种消息格式分别触发同线程嵌套调用。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedAndFailedSerializationCannotLeakIntoTheNextMessage(bool simplify)
    {
        var point = new AddressModelCore { SimplifyValue = simplify };
        var outer = Sample();
        var inner = new AddressValue { SN = "other", AddressName = "D9", ResultValue = -1 };
        var expectedInner = Materialize(point, inner, "inner·");
        var reentered = false;
        IEnumerable<int> DynamicValues()
        {
            yield return 1;
            var nested = Serialize(point, inner, "inner·");
            Assert.Equal(expectedInner, nested);
            reentered = true;
            yield return 2;
        }

        outer.ResultValue = new[] { 1, 2 };
        var expected = Materialize(point, outer, "outer·");
        outer.ResultValue = DynamicValues();
        Assert.Equal(expected, Serialize(point, outer, "outer·"));
        Assert.True(reentered);
        var cycle = new List<object>();
        cycle.Add(cycle);
        outer.ResultValue = cycle;
        Assert.Throws<JsonException>(() => Serialize(point, outer, "fault·"));
        Assert.Equal(expectedInner, Serialize(point, inner, "inner·"));
        Assert.Equal("original", outer.SN);
        Assert.Equal("other", inner.SN);
    }

    /// <summary>同一逻辑点可由不同设备同时使用。各线程的输出必须与独立构造的对应设备报文完全一致。</summary>
    /// <param name="simplify">两种消息格式均验证缓存并发和共享采样不变性。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelDevicesDoNotExchangeSerialNumbersOrValues(bool simplify)
    {
        var point = new AddressModelCore { SimplifyValue = simplify };
        var shared = Sample();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
        {
            var prefix = $"车间·设备{index}·";
            var expected = Materialize(point, shared, prefix);
            for (int i = 0; i < 256; i++)
                Assert.Equal(expected, Serialize(point, shared, prefix));
        }, TestContext.Current.CancellationToken)));
        Assert.Equal("original", shared.SN);
    }

    /// <summary>同线程预热后交替发送数值及时间变化的消息，比较 SDK 逐条创建副本与实际热路径的托管分配。</summary>
    /// <param name="simplify">两种模式均须节省每次构建模型和 SN 产生的分配，不能靠减少输出字节达标。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SerializationReducesTransientAllocationsForChangingSamples(bool simplify)
    {
        const int count = 2048;
        var point = new AddressModelCore { SimplifyValue = simplify };
        var value = new AddressValue { AddressName = "D0", Quality = QualityType.Normal, AddressDataType = DataType.Double };
        object[] readings = [1.25d, -3.5d, 91.25d, 101.5d];
        (long Allocated, long Length) Measure(Func<IAddressModel, AddressValue, string?, string> serialize)
        {
            long length = 0;
            value.Time = DateTime.UnixEpoch;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                value.Time = value.Time.AddTicks(1);
                value.ResultValue = readings[i % readings.Length];
                length += serialize(point, value, "plant·workshop·machine·").Length;
            }
            return (GC.GetAllocatedBytesForCurrentThread() - start, length);
        }

        // 预热 SDK 转换器及线程缓存。只比较同一个测试线程的分配，不依赖机器速度或其他线程的 GC 活动。
        Measure(Materialize);
        Measure(Serialize);
        var baseline = Measure(Materialize);
        var actual = Measure(Serialize);
        Assert.Equal(baseline.Length, actual.Length);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"精简={simplify} SDK 物化={baseline.Allocated / count} B/条，实际={actual.Allocated / count} B/条，字符={actual.Length / count}");
        // 正常浮点采样只保留最终字符串。使用等长新字符串测量本运行时的分配，避免依赖对象头或内存对齐常量。
        long strings = 0;
        value.Time = DateTime.UnixEpoch;
        for (int i = 0; i < count; i++)
        {
            value.Time = value.Time.AddTicks(1);
            value.ResultValue = readings[i % readings.Length];
            int length = Serialize(point, value, "plant·workshop·machine·").Length;
            long before = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new string('X', length));
            strings += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.True(actual.Allocated <= strings + count * 4L,
            $"每条报文字符串分配 {strings / count} B，实际分配 {actual.Allocated / count} B");
        Assert.True(baseline.Allocated - actual.Allocated >= count * 96L,
            $"每条报文原有分配 {baseline.Allocated / count} B，当前分配 {actual.Allocated / count} B");
    }

    /// <summary>同一插件连续处理不同编码，核对真实发送路径的前导字节、非法字符处理和只读属性。</summary>
    [Fact]
    public async Task ForwardingUsesTheSameEncodingAsTheSdk()
    {
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Topic = "temperature", Address = "D0" };
        var value = Sample();
        var target = new PluginConfigModel { Type = PluginType.Mq };
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var handler = handlers[target.Guid] = MqHandler.CreateScoped(target);
        var sink = Attach(handler, target);
        foreach (var type in new[] { EncodingType.UTF8, EncodingType.BigEndianUnicode, EncodingType.ASCII, EncodingType.UTF8 })
        {
            point.EncodingType = type;
            await MqHandler.ForwardAsync(handlers, [target], point, value, "device·",
                static (_, _, _, _) => Task.CompletedTask, token);
            var expected = type.GetEncoding();
            var actual = sink.MessageEncoding;
            Assert.NotNull(actual);
            Assert.Equal(expected.CodePage, actual.CodePage);
            Assert.True(actual.IsReadOnly);
            Assert.Equal(expected.GetPreamble(), actual.GetPreamble());
            Assert.Equal(expected.GetBytes("温度·\ud800"), actual.GetBytes("温度·\ud800"));
            Assert.Equal(expected.GetString([0xff]), actual.GetString([0xff]));
        }
    }

    /// <summary>异步目标结束后公开 Task 仍可重复等待，两个目标的结果对象、状态及原有消息不得被下一次复用覆盖。</summary>
    [Fact]
    public async Task AsyncProducerPreservesActualResultsAndIndependentMessages()
    {
        var token = TestContext.Current.CancellationToken;
        var point = new AddressModelCore { Topic = "temperature", Address = "D0" };
        var value = Sample();
        var first = new PluginConfigModel { Type = PluginType.Mq };
        var second = new PluginConfigModel { Type = PluginType.Mq };
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var firstHandler = handlers[first.Guid] = MqHandler.CreateScoped(first);
        await using var secondHandler = handlers[second.Guid] = MqHandler.CreateScoped(second);
        var left = Attach(firstHandler, first);
        var right = Attach(secondHandler, second);
        var ok = OperateResult.CreateSuccessResult("first");
        var failed = OperateResult.CreateFailureResult("second");
        var completion = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        left.Response = completion.Task;
        right.Response = Task.FromResult(failed);
        var expected = Materialize(point, value, "machine·");
        var pending = firstHandler.ProduceAsync(first.Guid, point, value, "machine·");
        try
        {
            await left.Received.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(pending.IsCompleted);
            value.ResultValue = 128;
        }
        finally { completion.TrySetResult(ok); }
        Assert.Same(ok, await pending);
        Assert.Same(ok, await pending);
        var results = new List<OperateResult>();
        await MqHandler.ForwardAsync(handlers, [first, second], point, value, "machine·",
            (_, _, result, _) => { results.Add(result); return Task.CompletedTask; }, token);
        Assert.Collection(results, result => Assert.Same(ok, result), result => Assert.Same(failed, result));
        Assert.Equal(expected, left.Messages[0].Content);
        Assert.Same(left.Messages[1].Content, Assert.Single(right.Messages).Content);
        Assert.Equal(Materialize(point, value, "machine·"), left.Messages[1].Content);
        Assert.True(firstHandler.LastSendSucceeded);
        Assert.False(secondHandler.LastSendSucceeded);
        Assert.Equal(2, firstHandler.SentCount);
        Assert.Equal(0, secondHandler.SentCount);
    }

    /// <summary>使用现有的 IMq 替身，仅替换底层插件，保留连接管理、序列化、计时、记账和释放流程。</summary>
    private static ControlledMq Attach(MqHandler handler, PluginConfigModel target)
    {
        var connection = DispatchProxy.Create<IMq, ControlledMq>();
        var cache = typeof(MqHandler).GetField("icoMq", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsType<ConcurrentDictionary<string, IMq>>(cache.GetValue(handler))[target.Guid] = connection;
        return (ControlledMq)(object)connection;
    }

    /// <summary>带有完整地址信息及原始字节的样本，便于发现上一条消息中未清理的字段。</summary>
    private static AddressValue Sample() => new()
    {
        SN = "original", AddressName = "D0", AddressAnotherName = "温度", AddressDescribe = "<工位>",
        AddressPropertyName = "Temperature", AddressType = AddressType.VirtualStatic, AddressDataType = DataType.Double,
        IsEnable = false, Length = 3, EncodingType = EncodingType.Unicode, Quality = QualityType.Normal,
        Message = "测试\\信息", AddressExtendParam = new { Offset = 2 }, AddressMqParam = new(), AddressParseParam = new(),
        OriginalValue = new byte[] { 0, 128, 255 }, ResultValue = 42, Time = DateTime.UnixEpoch
    };

    /// <summary>按优化前的实现创建独立模型。精简走 SDK 的 GetSimplify，完整快照使用 SET，作为精确输出基线。</summary>
    private static string Materialize(IAddressModel point, AddressValue value, string? prefix)
    {
        var sn = string.IsNullOrEmpty(prefix) ? value.SN : prefix + point.Guid;
        if (point.SimplifyValue)
        {
            var compact = value.GetSimplify();
            compact.SN = sn;
            return compact.ToJson(true);
        }
        if (string.IsNullOrEmpty(prefix)) return value.ToJson(true);
        var full = new AddressValue
        {
            Quality = value.Quality, Message = value.Message, OriginalValue = value.OriginalValue,
            ResultValue = value.ResultValue, Time = value.Time
        }.SET(value);
        full.SN = sn;
        return full.ToJson(true);
    }
}
