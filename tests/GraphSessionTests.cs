using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.handler;
using Snet.Model.data;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>按两个宿主共用的实际 JSON 边界核对拓扑、增量及断线恢复，不创建插件或网络连接。</summary>
public sealed class GraphSessionTests
{
    /// <summary>两个窗口上次读数不同。复用同一次采样也必须分别产生差量，禁止复用其他人的选择、传输行或序号。</summary>
    [Fact]
    public void SharedSamplingKeepsWindowBaselinesAndResyncIndependent()
    {
        var host = new object();
        using var first = new GraphSession(host);
        using var second = new GraphSession(host);
        var graph = Device("pump");
        GraphSource[] sources = [new(graph, true, new(), 0)];
        var original = JsonSerializer.SerializeToElement(first.NextDelta("first", sources));
        graph.RecordPoint("D0", true);
        var other = JsonSerializer.SerializeToElement(second.NextDelta("second", sources));
        Assert.Equal("first", original.GetProperty("initialId").GetString());
        Assert.Equal("second", other.GetProperty("initialId").GetString());

        // 先完成相邻两次读取再序列化，避免把慢传输计入合并区间。
        var left = first.NextDelta(null, sources);
        var right = second.NextDelta(null, sources);
        var changed = JsonSerializer.SerializeToElement(left);
        var idle = JsonSerializer.SerializeToElement(right);
        Assert.Equal(changed.GetProperty("sampledMs").GetDouble(), idle.GetProperty("sampledMs").GetDouble());
        Assert.Equal("[[0,1036,1,1,1]]", changed.GetProperty("changes").GetRawText());
        Assert.Equal("[]", idle.GetProperty("changes").GetRawText());

        graph.RecordPoint("D0", false);
        first.Resync();
        var full = JsonSerializer.SerializeToElement(first.NextDelta(null, sources));
        Assert.Equal(0, full.GetProperty("devices")[0].GetProperty("valid").GetInt32());
        Assert.Equal(2, full.GetProperty("version").GetInt64());
        Assert.Equal(1, JsonSerializer.SerializeToElement(second.NextDelta(null, sources)).GetProperty("version").GetInt64());
        first.Dispose();
        first.Dispose();
        graph.RecordPoint("D0", true);
        var single = JsonSerializer.SerializeToElement(second.NextDelta(null, sources));
        Assert.Equal(4, single.GetProperty("sequence").GetInt64());
        Assert.Single(single.GetProperty("changes").EnumerateArray());
    }

    /// <summary>即便设备实例相同，不同宿主和不同连接表也不得共享。启停、故障、恢复和质量重置立即让旧副本失效。</summary>
    [Fact]
    public void SharedSamplingChecksHostConnectionAndRuntimeIdentity()
    {
        var host = new object();
        var otherHost = new object();
        using var first = new GraphSession(host);
        using var second = new GraphSession(host);
        using var other = new GraphSession(otherHost);
        using var observer = new GraphSession(otherHost);
        var graph = Device("pump");
        var connections = new ConcurrentDictionary<string, MqHandler>();
        JsonElement Read(GraphSession session, bool running = true, int uptime = 1, bool isolated = false) =>
            JsonSerializer.SerializeToElement(session.NextDelta(null, [new GraphSource(graph, running, isolated ? new() : connections, uptime)]));
        foreach (var session in new[] { first, second, other, observer }) _ = Read(session);
        _ = Read(first);
        graph.RecordPoint("D0", true);
        Assert.Single(Read(other).GetProperty("changes").EnumerateArray());
        Assert.Single(Read(second, isolated: true).GetProperty("changes").EnumerateArray());
        _ = Read(first);
        graph.Reset();
        Assert.Single(Read(second).GetProperty("changes").EnumerateArray());
        _ = Read(first);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("重连中"));
        Assert.Single(Read(second).GetProperty("changes").EnumerateArray());
        _ = Read(first);
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("重连成功"));
        Assert.Single(Read(second).GetProperty("changes").EnumerateArray());
        _ = Read(first);
        Assert.Single(Read(second, running: false).GetProperty("changes").EnumerateArray());
        _ = Read(first);
        Assert.Equal(15, Read(second, uptime: 15).GetProperty("changes")[0][2].GetInt32());
    }

    /// <summary>旧窗口在发布后离开，剩余窗口恢复单独读取。相同窗口连续取帧和超时后的其他窗口都不能读旧值。</summary>
    [Fact]
    public async Task SharedSampleExpiresAndCannotBeReusedByItsPublisher()
    {
        var host = new object();
        using var first = new GraphSession(host);
        using var second = new GraphSession(host);
        var graph = Device("pump");
        GraphSource[] sources = [new(graph, true, new(), 1)];
        JsonElement Read(GraphSession session) => JsonSerializer.SerializeToElement(session.NextDelta(null, sources));
        _ = Read(first);
        _ = Read(second);
        _ = Read(first);
        graph.RecordPoint("D0", true);
        Assert.Single(Read(first).GetProperty("changes").EnumerateArray());
        graph.RecordPoint("D0", false);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(0, Read(second).GetProperty("changes")[0][3].GetInt32());
    }

    /// <summary>两种传输协议的宿主采样时刻共用同一毫秒时间轴。重排与重同步均发全量，只有重同步中断连续速率。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryFrameCarriesMonotonicSamplingTime(bool compact)
    {
        var session = new GraphSession();
        GraphSource[] sources = [new(Device("a"), true, new(), 1), new(Device("b"), true, new(), 1)];
        JsonElement Read() => JsonSerializer.SerializeToElement(compact ? session.NextDelta(null, sources) : session.Next(null, sources));
        var first = Read();
        var idle = Read();
        Array.Reverse(sources);
        var reordered = Read();
        session.Resync();
        var resumed = Read();
        double last = -1;
        foreach (var frame in new[] { first, idle, reordered, resumed })
        {
            var current = frame.GetProperty("sampledMs").GetDouble();
            Assert.True(double.IsFinite(current) && current >= 0 && current >= last);
            last = current;
        }
        Assert.True(last > first.GetProperty("sampledMs").GetDouble());
        Assert.True(idle.TryGetProperty(compact ? "changes" : "updates", out _));
        Assert.False(reordered.GetProperty("reset").GetBoolean());
        Assert.True(resumed.GetProperty("reset").GetBoolean());
    }

    /// <summary>相同设备在不同窗口中独立比较。明确传输空值，序号随空变化帧递增，切换协议须重置拓扑。</summary>
    [Fact]
    public void CompactChangesAreSparseAndResyncPreservesSequence()
    {
        var session = new GraphSession();
        var first = Device("first");
        var changed = Device("second");
        var sources = new GraphSource[] { new(first, true, new(), 1), new(changed, true, new(), 1) };
        JsonElement Read() => JsonSerializer.SerializeToElement(session.NextDelta(changed.Id, sources));

        var initial = Read();
        Assert.Equal(changed.Id, initial.GetProperty("initialId").GetString());
        Assert.Equal(1L, initial.GetProperty("sequence").GetInt64());
        Assert.Equal(2, initial.GetProperty("devices").GetArrayLength());
        Assert.DoesNotContain("private", initial.GetRawText());
        Assert.Equal(0, Read().GetProperty("changes").GetArrayLength());
        var other = new GraphSession();
        _ = other.NextDelta(null, sources);
        changed.RecordPoint("D0", true);
        var captured = session.NextDelta(null, sources);
        changed.Reset();
        var cleared = Read();
        // 三个位依次为已采样、有效数、最高质量档，只有第二台设备发生变化。
        Assert.Equal("[[1,1036,1,1,1]]", JsonSerializer.SerializeToElement(captured).GetProperty("changes").GetRawText());
        Assert.Equal("[[1,1036,0,null,0]]", cleared.GetProperty("changes").GetRawText());
        Assert.Equal(4L, cleared.GetProperty("sequence").GetInt64());
        Assert.Equal(0, JsonSerializer.SerializeToElement(other.NextDelta(null, sources)).GetProperty("changes").GetArrayLength());
        session.Resync();
        Assert.Equal(2L, Read().GetProperty("version").GetInt64());
        Assert.Equal(5L, session.Sequence);
        Array.Reverse(sources);
        Assert.Equal(changed.Id, Read().GetProperty("devices")[0].GetProperty("id").GetString());
        Assert.True(JsonSerializer.SerializeToElement(session.Next(null, sources)).TryGetProperty("devices", out _));
        Assert.True(Read().TryGetProperty("devices", out _));
    }

    /// <summary>转发连接断开或重建只更新对应分支的会话序号，移除目标则重发完整拓扑。</summary>
    [Fact]
    public async Task CompactTargetChangesUseExistingBranchOrder()
    {
        var point = new AddressModelCore { Address = "D0" };
        var first = new PluginConfigModel { Name = "MQ", Index = 1, Type = PluginType.Mq };
        var second = new PluginConfigModel { Name = "MQ", Index = 2, Type = PluginType.Mq };
        var graph = new CommunicationGraph("pump", new() { Name = "fixture" }, new() { [point] = [first, second] }, false);
        await using var handler = MqHandler.CreateScoped(second);
        var connections = new ConcurrentDictionary<string, MqHandler>();
        var session = new GraphSession();
        JsonElement Read() => JsonSerializer.SerializeToElement(session.NextDelta(null, [new GraphSource(graph, true, connections, 0)]));
        Assert.Equal(2, Read().GetProperty("devices")[0].GetProperty("targets").GetArrayLength());
        connections[second.Guid] = handler;
        var update = Read().GetProperty("changes")[0];
        Assert.Equal(5, update.GetArrayLength());
        Assert.Equal(1, update[2].GetInt32());
        Assert.True(update[4].GetInt64() > 0);
        connections.Clear();
        Assert.Equal("[[0,0,1,1,0]]", Read().GetProperty("changes").GetRawText());
        graph.UpdateTargets(new() { [point] = [first] });
        Assert.Equal(1, Read().GetProperty("devices")[0].GetProperty("targets").GetArrayLength());
    }

    /// <summary>浏览器迟到确认不得解锁新帧，超时期间允许探测但不允许继续排入整帧。</summary>
    [Fact]
    public void DesktopDeliveryWaitsForMatchingAcknowledgement()
    {
        var gate = new GraphDelivery();
        gate.Sent(1, 200);
        Assert.False(gate.ProbeDue(5199));
        Assert.True(gate.ProbeDue(5200));
        Assert.False(gate.ProbeDue(5201));
        Assert.Equal(1L, gate.Pending);
        gate.Acknowledge(1);
        Assert.Equal(0L, gate.Pending);
        gate.Sent(2, 6000);
        gate.Acknowledge(1);
        Assert.Equal(2L, gate.Pending);
        gate.Acknowledge(2);
        Assert.False(gate.ProbeDue(20000));
    }

    /// <summary>首帧完整，之后仅传指标。采样变化和启停不会携带静态标识或插件参数。</summary>
    [Fact]
    public void UnchangedTopologyOnlySendsDynamicMetrics()
    {
        var session = new GraphSession();
        var graph = Device("source");
        var full = Frame(session, graph);
        var device = full.GetProperty("devices")[0];
        Assert.Equal("source", device.GetProperty("name").GetString());
        Assert.Equal("bus", device.GetProperty("targets")[0].GetProperty("name").GetString());
        Assert.DoesNotContain("private", full.GetRawText());
        graph.RecordPoint("D0", true);
        var next = Frame(session, graph);
        Assert.Equal(full.GetProperty("version").GetInt64(), next.GetProperty("version").GetInt64());
        Assert.False(next.TryGetProperty("devices", out _));
        var update = next.GetProperty("updates")[0];
        Assert.Equal(1, update.GetProperty("valid").GetInt32());
        Assert.False(update.TryGetProperty("id", out _));
        Assert.False(update.TryGetProperty("points", out _));
        Assert.False(update.GetProperty("targets")[0].TryGetProperty("name", out _));
        Assert.True(update.GetProperty("targets")[0].TryGetProperty("sent", out _));
        Assert.True(next.GetRawText().Length < full.GetRawText().Length);
        graph.Reset();
        Assert.Equal(JsonValueKind.Null, Frame(session, graph).GetProperty("updates")[0].GetProperty("valid").ValueKind);
    }

    /// <summary>更换、排序、删除以及浏览器请求重同步必须发送全量，两个窗口的基线互不干扰。</summary>
    [Fact]
    public void ReorderReplacementAndResyncRebuildOnlyTheAffectedWindow()
    {
        var a = Device("pump");
        var b = Device("pump");
        var first = new GraphSession();
        var second = new GraphSession();
        Assert.Equal(2, Frame(first, a, b).GetProperty("devices").GetArrayLength());
        Assert.Equal(2, Frame(second, a, b).GetProperty("devices").GetArrayLength());
        Assert.Equal(2, Frame(first, b, a).GetProperty("devices").GetArrayLength());
        Assert.Equal(2, Frame(second, a, b).GetProperty("updates").GetArrayLength());
        first.Resync();
        Assert.Equal(2, Frame(first, b, a).GetProperty("devices").GetArrayLength());
        Assert.Equal(2, Frame(first, b, Device("pump")).GetProperty("devices").GetArrayLength());
        Assert.Equal(0, Frame(first).GetProperty("devices").GetArrayLength());
        Assert.Equal(0, Frame(first).GetProperty("updates").GetArrayLength());
    }

    /// <summary>采样线程恰在窗口读取期间替换单个目标时，旧快照仍引用旧结构，下次刷新自动携带新结构。</summary>
    [Fact]
    public void HotSwapKeepsCapturedTargetsAndPublishesNewTopologyWithoutLosingQuality()
    {
        var session = new GraphSession();
        var point = new AddressModelCore { Address = "D0" };
        var graph = new CommunicationGraph("pump", new() { Name = "fixture" }, new()
        {
            [point] = [new PluginConfigModel { Name = "fixture", SN = "before", Type = PluginType.Mq }]
        }, false);
        graph.RecordPoint("D0", true);
        var captured = new GraphSource(graph, true, new(), 12);
        graph.UpdateTargets(new()
        {
            [point] = [new PluginConfigModel { Name = "fixture", SN = "after", Type = PluginType.Mq }]
        });

        var old = JsonSerializer.SerializeToElement(session.Next(null, [captured]));
        Assert.Equal("before", old.GetProperty("devices")[0].GetProperty("targets")[0].GetProperty("name").GetString());
        var changed = Frame(session, graph);
        var device = changed.GetProperty("devices")[0];
        Assert.Equal("after", device.GetProperty("targets")[0].GetProperty("name").GetString());
        Assert.Equal(1, device.GetProperty("valid").GetInt32());
        Assert.NotEqual(old.GetProperty("version").GetInt64(), changed.GetProperty("version").GetInt64());
        Assert.Equal(1, Frame(session, graph).GetProperty("updates")[0].GetProperty("targets").GetArrayLength());
        graph.UpdateTargets(new() { [point] = [] });
        Assert.Equal(0, Frame(session, graph).GetProperty("devices")[0].GetProperty("targets").GetArrayLength());
    }

    /// <summary>热更新与两个窗口并发取帧。每个窗口的增量必须匹配它最后一张完整帧，即使更新同时增删分支。</summary>
    [Fact]
    public async Task ConcurrentTargetReplacementCannotMixVersionAndTargetArray()
    {
        var point = new AddressModelCore { Address = "D0" };
        var graph = new CommunicationGraph("pump", new() { Name = "fixture" }, new() { [point] = [] }, false);
        var targets = Enumerable.Range(1, 8).Select(i => new PluginConfigModel
        {
            Index = i, Name = "fixture", Type = PluginType.Mq, SN = $"bus{i}"
        }).ToList();
        var cancellation = TestContext.Current.CancellationToken;
        Task WindowAsync() => Task.Run(() =>
        {
            var session = new GraphSession();
            long version = 0;
            int count = -1;
            for (int i = 0; i < 256; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (i % 29 == 0) session.Resync();
                var frame = Frame(session, graph);
                if (frame.TryGetProperty("devices", out var devices))
                {
                    Assert.Equal(++version, frame.GetProperty("version").GetInt64());
                    var branches = devices[0].GetProperty("targets");
                    count = branches.GetArrayLength();
                    for (int j = 0; j < count; j++)
                        Assert.Equal(targets[j].Guid, branches[j].GetProperty("id").GetString());
                }
                else
                {
                    Assert.Equal(version, frame.GetProperty("version").GetInt64());
                    Assert.Equal(count, frame.GetProperty("updates")[0].GetProperty("targets").GetArrayLength());
                }
            }
        }, cancellation);

        var first = WindowAsync();
        var second = WindowAsync();
        for (int i = 0; i < 512; i++)
            graph.UpdateTargets(new() { [point] = targets.Take(i % (targets.Count + 1)).ToList() });
        await Task.WhenAll(first, second);
    }

    /// <summary>同标识的转发参数发生改变时，仅被替换的处理器重置速率基线；另一条连接与采集质量保持原值。</summary>
    [Fact]
    public async Task ForwardingChangeTracksConnectionIdentityWithoutResettingOtherSessions()
    {
        var point = new AddressModelCore { Address = "D0" };
        var keep = new PluginConfigModel { Name = "MQ", Type = PluginType.Mq, Index = 1 };
        var old = new PluginConfigModel { Name = "MQ", Type = PluginType.Mq, Index = 2, Param = "private-before" };
        var next = new PluginConfigModel { Guid = old.Guid, Name = old.Name, Type = old.Type, Index = old.Index, Param = "private-after" };
        var graph = new CommunicationGraph("pump", new() { Name = "fixture" }, new() { [point] = [keep, old] }, false);
        graph.RecordPoint("D0", true);
        await using var unchanged = MqHandler.CreateScoped(keep);
        await using var original = MqHandler.CreateScoped(old);
        await using var replacement = MqHandler.CreateScoped(next);
        var connections = new ConcurrentDictionary<string, MqHandler> { [keep.Guid] = unchanged, [old.Guid] = original };
        var session = new GraphSession();
        JsonElement FullDevice() => JsonSerializer.SerializeToElement(session.Next(null,
            [new GraphSource(graph, true, connections, 12)])).GetProperty("devices")[0];

        var before = FullDevice().GetProperty("targets");
        connections[next.Guid] = replacement;
        graph.UpdateTargets(new() { [point] = [keep, next] });
        var changed = FullDevice();
        var after = changed.GetProperty("targets");
        Assert.Equal(1, changed.GetProperty("valid").GetInt32());
        Assert.DoesNotContain("private", changed.GetRawText());
        Assert.NotEqual(0L, before[0].GetProperty("session").GetInt64());
        Assert.Equal(before[0].GetProperty("session").GetInt64(), after[0].GetProperty("session").GetInt64());
        Assert.NotEqual(before[1].GetProperty("session").GetInt64(), after[1].GetProperty("session").GetInt64());
    }

    /// <summary>每个测试帧来自当前运行时快照。</summary>
    private static JsonElement Frame(GraphSession session, params CommunicationGraph[] graphs) =>
        JsonSerializer.SerializeToElement(session.Next(null, graphs.Select(graph => new GraphSource(graph, true, new(), 12))));

    /// <summary>插件配置包含不可展示的测试字段，便于验证快照边界。</summary>
    private static CommunicationGraph Device(string name) => new(name, new() { Name = "fixture", Param = "private" }, new()
    {
        [new AddressModelCore { Address = "D0" }] = [new PluginConfigModel { Name = "fixture", SN = "bus", Type = PluginType.Mq, Param = "private" }]
    }, false);
}
