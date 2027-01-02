using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>只测内存中的实际图谱及帧传输，不启动插件、网络和计时器。可设置 SNET_DAQ_GRAPH_SCALE=1 运行十万点版本。</summary>
public sealed class GraphScaleTests(ITestOutputHelper output)
{
    /// <summary>
    /// 同一宿主四个窗口相邻刷新。直接读取和共享读取使用相同设备、连接、查询顺序与次数，
    /// 仅计取帧热路径，不含设备构建、序列化、浏览器和网络。墙钟数据只报告，不作为环境相关的硬断言。
    /// </summary>
    [Fact]
    public async Task NeighboringWindowsCompareTheSameCountersWithBoundedAllocation()
    {
        const int windows = 4;
        const int rounds = 120;
        var count = Environment.GetEnvironmentVariable("SNET_DAQ_GRAPH_SCALE") == "1" ? 128 : 8;
        var targets = Enumerable.Range(0, 8).Select(i => new PluginConfigModel
        {
            Name = "fixture", Index = i, Type = PluginType.Mq
        }).ToList();
        var sources = new GraphSource[count];
        var handlers = new List<MqHandler>();
        var host = new object();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var graph = new CommunicationGraph($"fixture{i}", new() { Name = "fixture" }, new()
                {
                    [new AddressModelCore { Address = "D0" }] = targets
                }, false);
                var connections = new ConcurrentDictionary<string, MqHandler>();
                foreach (var target in targets)
                {
                    var handler = MqHandler.CreateScoped(target);
                    handlers.Add(handler);
                    connections[target.Guid] = handler;
                }
                sources[i] = new GraphSource(graph, true, connections, 10);
            }

            foreach (bool share in new[] { false, true })
            {
                var sessions = Enumerable.Range(0, windows)
                    .Select(_ => share ? new GraphSession(host) : new GraphSession()).ToArray();
                try
                {
                    for (int i = 0; i < 8; i++)
                        foreach (var session in sessions) _ = session.NextDelta(null, sources);
                    var started = Stopwatch.GetTimestamp();
                    var allocated = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < rounds; i++)
                        foreach (var session in sessions) _ = session.NextDelta(null, sources);
                    var bytes = Report($"shared={share} windows={windows} devices={count} branches={targets.Count} rounds={rounds}",
                        started, allocated);
                    Assert.InRange(bytes / (rounds * windows), 1L, 1024L);
                    foreach (var session in sessions)
                    {
                        Assert.Equal(rounds + 8, session.Sequence);
                        var last = JsonSerializer.SerializeToElement(session.NextDelta(null, sources));
                        Assert.Empty(last.GetProperty("changes").EnumerateArray());
                    }
                }
                finally
                {
                    foreach (var session in sessions) session.Dispose();
                }
            }
        }
        finally
        {
            foreach (var handler in handlers) await handler.DisposeAsync();
        }
    }

    /// <summary>同一设备的全部点绑定同一组二十个目标。量化数据只上报，断言约束帧结构、分配上界与快照行为。</summary>
    [Fact]
    public void SharedTargetsUseBoundedFramesAndPreserveQuality()
    {
        const int frames = 120;
        int count = Environment.GetEnvironmentVariable("SNET_DAQ_GRAPH_SCALE") == "1" ? 100_000 : 1_000;
        var shared = Enumerable.Range(1, 20).Select(i => new PluginConfigModel
        {
            Name = "fixture", SN = $"fixture.bus{i:D2}.Mq.Config.json", Type = PluginType.Mq, Index = i
        }).ToList();
        var addresses = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>(1, count);
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            names[i] = $"D{i:D6}";
            addresses[new AddressModelCore { Address = names[i] }] = shared;
        }
        var started = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var graph = new CommunicationGraph("fixture", new() { Name = "fixture" }, addresses, false);
        long buildBytes = Report($"build points={count} targets={shared.Count}", started, allocated);
        // 包含图谱索引、二十个目标的独立状态及 JIT 首次使用余量，不允许为每次关联重新创建属性表达式。
        Assert.InRange(buildBytes, 1L, 2_000_000L + 2048L * count);

        // 复用输入和装箱后的值，测量下游记录路径本身，不计驱动生成点值的成本。
        var sample = new AddressValue { Time = DateTime.Now, Quality = QualityType.Normal, ResultValue = 42 };
        started = Stopwatch.GetTimestamp();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        foreach (var name in names) graph.RecordSample(name, sample);
        Report("record all", started, allocated);

        var session = new GraphSession();
        var connections = new ConcurrentDictionary<string, MqHandler>();
        byte[] Frame() => JsonSerializer.SerializeToUtf8Bytes(session.Next(null, [new GraphSource(graph, true, connections, 60)]));
        var full = Frame();
        using var document = JsonDocument.Parse(full);
        var device = document.RootElement.GetProperty("devices")[0];
        Assert.Equal(count, device.GetProperty("points").GetInt32());
        Assert.Equal(count, device.GetProperty("valid").GetInt32());
        Assert.Equal(shared.Count, device.GetProperty("targets").GetArrayLength());
        Assert.Equal("bus01", device.GetProperty("targets")[0].GetProperty("name").GetString());

        // 先完成一次增量帧序列化预热。每秒一次、连续两分钟，点位数量不应影响帧内分支数量。
        var delta = Frame();
        using var metrics = JsonDocument.Parse(delta);
        Assert.Equal(shared.Count, metrics.RootElement.GetProperty("updates")[0].GetProperty("targets").GetArrayLength());
        Assert.True(delta.Length < full.Length);
        started = Stopwatch.GetTimestamp();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < frames; i++) delta = Frame();
        long frameBytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / frames;
        Report($"frames={frames} fullBytes={full.Length} deltaBytes={delta.Length} bytesPerFrame={frameBytes}", started, allocated);
        Assert.InRange(frameBytes, 1L, 64L * 1024);

        graph.RecordPoint(names[0], false);

        // 配置同步时只变更一个目标，其余十九个绑定保留，旧窗口须得到完整拓扑后再恢复增量。
        var replacement = new PluginConfigModel { Name = "fixture", SN = "fixture.new.Mq.Config.json", Type = PluginType.Mq, Index = 1 };
        var next = shared.ToList();
        next[0] = replacement;
        var changed = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>(1, count);
        foreach (var point in addresses.Keys) changed[point] = next;
        started = Stopwatch.GetTimestamp();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        graph.UpdateTargets(changed);
        long swapBytes = Report("swap one target", started, allocated);
        // 仅替换转发目标时保留原始索引和质量数组，分配量不应随绑定数量增长。
        Assert.InRange(swapBytes, 1L, 1_000_000L);
        using var after = JsonDocument.Parse(Frame());
        var updated = after.RootElement.GetProperty("devices")[0];
        Assert.Equal(count - 1, updated.GetProperty("valid").GetInt32());
        Assert.Equal("new", updated.GetProperty("targets")[0].GetProperty("name").GetString());
        using var resumed = JsonDocument.Parse(Frame());
        Assert.Equal(shared.Count, resumed.RootElement.GetProperty("updates")[0].GetProperty("targets").GetArrayLength());
    }

    /// <summary>报告同步路径的墙钟耗时及本线程累计分配，排除测试框架输出自身的分配。</summary>
    private long Report(string stage, long started, long allocated)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        output.WriteLine($"[GraphScale] {stage} elapsedMs={elapsed.TotalMilliseconds:F2} allocatedBytes={bytes}");
        return bytes;
    }
}
