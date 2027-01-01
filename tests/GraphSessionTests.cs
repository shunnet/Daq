using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>按两个宿主共用的实际 JSON 边界核对拓扑、增量及断线恢复，不创建插件或网络连接。</summary>
public sealed class GraphSessionTests
{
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
