using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.services;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Opc.ua.service;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>用两端真实共享的采集、解包及观测入口核对状态，不打开网络端口或访问用户配置。</summary>
public sealed class CoreSynchronizationTests
{
    /// <summary>同名消息插件不应占用控制台的采集版本，重复采集条目保持清单顺序。</summary>
    [Fact]
    public void DeviceVersionOnlyUsesCollectionPlugins()
    {
        var versions = PluginHandlerCore.CreateDaqVersionIndex([
            new() { Name = "Same", Type = PluginType.Mq, Version = "1" },
            new() { Name = "Same", Type = PluginType.Daq, Version = "2" },
            new() { Name = "Same", Type = PluginType.Daq, Version = "3" }
        ]);
        Assert.Equal("2", Assert.Single(versions).Value);
    }

    /// <summary>名称、说明、子对象中出现所有权字段不代表用户允许停止服务时关闭设备。</summary>
    [Theory]
    [InlineData("""{"Tag":"CloseDaqOnStop"}""", false)]
    [InlineData("""{"other":{"CloseDaqOnStop":true}}""", false)]
    [InlineData("""{"CloseDaqOnStop":false}""", false)]
    [InlineData("""{"CloseDaqOn\u0053top":true}""", true)]
    public void UaOwnershipRequiresExplicitRootProperty(string json, bool expected)
    {
        Assert.Equal(expected, Assert.IsType<OpcUaServiceData.Basics>(BuiltInServiceSettings.Read(false, json)).CloseDaqOnStop);
    }

    /// <summary>驱动语言和浏览器会话语言可以不同，普通成功事件不能使重连指示提前消失。</summary>
    [Theory]
    [InlineData("断线重连失败，连接超时，重连2次", "断线重连成功")]
    [InlineData("断线重连异常", "Disconnected and reconnected successfully")]
    [InlineData("Failed to reconnect after disconnection, connection timeout, reconnection 1 times", "重连成功")]
    [InlineData("Disconnected and reconnected abnormally", "Disconnected and reconnected successfully")]
    public void ReconnectSurvivesUnrelatedSuccessInBothLanguages(string failure, string recovered)
    {
        var graph = new CommunicationGraph("a", new(), new(), false);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("[tcp]" + failure));
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("普通事件"));
        Assert.Equal("重连中", graph.CollectionStatus);
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("[tcp]" + recovered));
        Assert.Equal("正常", graph.CollectionStatus);
    }

    /// <summary>托盘与图谱共同识别上游重连、恢复及相同配置下的处理器替换，不保留引用或历史在线假象。</summary>
    [Fact]
    public async Task ReconnectionAndReplacementAffectTrayAndGraphTogether()
    {
        var target = new PluginConfigModel { Name = "fixture", Type = PluginType.Mq };
        var point = new AddressModelCore { Address = "D0", Topic = "fixture" };
        var graph = new CommunicationGraph("source", new(), new() { [point] = [target] }, false);
        await using var first = MqHandler.CreateScoped(target);
        await using var second = MqHandler.CreateScoped(target);
        var cache = typeof(MqHandler).GetField("icoMq", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var connections = new ConcurrentDictionary<string, MqHandler>();
        TraySource Source() => Assert.Single(graph.TraySnapshot(true, connections, 2, ["source"]).Sources);
        JsonElement Edge() => JsonSerializer.SerializeToElement(graph.Snapshot(true, connections)).GetProperty("targets")[0];
        foreach (var handler in new[] { first, second })
        {
            var drivers = (ConcurrentDictionary<string, IMq>)cache.GetValue(handler)!;
            drivers[target.Guid] = DispatchProxy.Create<IMq, CodeQualityTests.FakeMq>();
            Assert.True((await handler.ProduceAsync(target.Guid, point, new AddressValue
                { AddressName = point.Address, Quality = QualityType.Normal, ResultValue = 1 })).Status);
        }
        connections[target.Guid] = first;
        Assert.Equal(TrayLinkState.Online, Source().State);
        var session = Edge().GetProperty("session").GetInt64();
        Assert.Equal(session, Edge().GetProperty("session").GetInt64());
        graph.RecordInfo(EventInfoResult.CreateFailureResult("[ 重连中 ]"));
        Assert.Equal(TrayLinkState.Pending, Source().State);
        Assert.Equal(1, Source().Sent);
        Assert.Equal(0, Source().OnlineSeconds);
        Assert.Equal(JsonValueKind.Null, Edge().GetProperty("success").ValueKind);
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("重连成功"));
        Assert.Equal(TrayLinkState.Online, Source().State);
        connections[target.Guid] = second;
        Assert.NotEqual(session, Edge().GetProperty("session").GetInt64());
        var replaced = Edge().GetProperty("session").GetInt64();
        graph.Reset();
        Assert.NotEqual(replaced, Edge().GetProperty("session").GetInt64());
    }

    /// <summary>两端复用等值的 JSON；更换参数、损坏配置、停机重启及驱动直接给出模型时不能误用旧值。</summary>
    [Fact]
    public void MappingCacheFollowsActualParameter()
    {
        var cache = new BytesModelCache();
        var source = new AddressValue { AddressName = "D0", AddressExtendParam = """[{"Address":"D1"}]""" };
        var parsed = cache.Resolve(source);
        Assert.Equal("D1", Assert.Single(parsed!).Address);
        source.AddressExtendParam = new string(((string)source.AddressExtendParam).ToCharArray());
        Assert.Same(parsed, cache.Resolve(source));
        cache.Clear();
        Assert.NotSame(parsed, cache.Resolve(source));
        source.AddressExtendParam = """[{"Address":"D2"}]""";
        Assert.Equal("D2", Assert.Single(cache.Resolve(source)!).Address);
        source.AddressExtendParam = "invalid mapping";
        Assert.Null(cache.Resolve(source));
        source.AddressExtendParam = parsed;
        Assert.Same(parsed, cache.Resolve(source));
        source.AddressExtendParam = null;
        Assert.Null(cache.Resolve(source));
    }

    /// <summary>手动映射的子项名称可能与另一个项目点位相同，此时质量只归属手动映射的源地址。</summary>
    [Fact]
    public void ManualMappingsOnlyUpdateTheConfiguredPoint()
    {
        var graph = new CommunicationGraph("source", new(), new()
        {
            [new AddressModelCore { Address = "D0" }] = [],
            [new AddressModelCore { Address = "D1" }] = []
        }, false);
        var source = new AddressValue { AddressName = "D0", AddressExtendParam = "[]" };
        List<BytesModel> models = [new() { Address = "D1" }, new() { Address = "D2" }];
        var values = new ConcurrentDictionary<string, AddressValue>
        {
            ["D1"] = new() { Quality = QualityType.Normal },
            ["D2"] = new() { Quality = QualityType.Normal }
        };
        var result = new OperateResult(true, "ok", 0, values);
        graph.RecordPoint("D1", false);
        Assert.Same(values, graph.RecordUnpacked(source, models, result));
        var frame = graph.TraySnapshot(true, new(), 0, []);
        Assert.Equal(2, frame.Sampled);
        Assert.Equal(1, frame.Valid);
        values["D2"].Quality = QualityType.Exception;
        graph.RecordUnpacked(source, models, result);
        Assert.Equal("异常", graph.CollectionStatus);
        values.TryRemove("D2", out _);
        graph.RecordUnpacked(source, models, result);
        Assert.Equal("异常", graph.CollectionStatus);
        Assert.Null(graph.RecordUnpacked(source, models, null));
    }

    /// <summary>真实字节解包器部分失败时，正常逻辑点仍可发送，缺失子项和整个字节块失败都不能沿用旧质量。</summary>
    [Fact]
    public async Task PackedQualityTracksMissingAndPartialResults()
    {
        var graph = new CommunicationGraph("source", new(), new()
        {
            [new AddressModelCore { Address = "D0" }] = [],
            [new AddressModelCore { Address = "D1" }] = []
        }, false);
        List<BytesModel> models = [new("D0", "", 0, 2, DataType.Short), new("D1", "", 2, 2, DataType.Short)];
        var source = new AddressValue { AddressName = "D0", AddressExtendParam = models };
        await using var handler = new Snet.Core.handler.BytesHandler("sync");
        var result = await handler.TransformAsync([1, 2], DateTime.UtcNow, models, token: TestContext.Current.CancellationToken);
        Assert.False(result.Status);
        var values = Assert.IsType<ConcurrentDictionary<string, AddressValue>>(graph.RecordUnpacked(source, models, result));
        Assert.Equal(QualityType.Normal, values["D0"].Quality);
        Assert.Equal("告警", graph.CollectionStatus);
        graph.RecordPoint("D1", true);
        values.TryRemove("D1", out _);
        graph.RecordUnpacked(source, models, result);
        Assert.Equal("告警", graph.CollectionStatus);
        graph.RecordUnpacked(source, models, null);
        Assert.Equal("异常", graph.CollectionStatus);
    }

    /// <summary>同一配置已由新设备接管时，上一代的延迟回调既不得覆盖新登记，也不得重新创建已撤销的登记。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateUaResultCannotReplaceCurrentRegistration(bool success)
    {
        var registry = new UaDeviceRegistry();
        var previous = new object();
        var current = new object();
        Assert.Equal(UaDeviceRegistry.Decision.Attempt, registry.Begin("key", previous));
        Assert.False(registry.Release("key", previous));
        Assert.Equal(UaDeviceRegistry.Decision.Attempt, registry.Begin("key", current));
        registry.Succeeded("key", current);
        if (success) registry.Succeeded("key", previous);
        else registry.Failed("key", previous, permanent: true);
        Assert.False(registry.IsSettled("key", previous));
        Assert.True(registry.Release("key", current));
        registry.Succeeded("key", previous);
        Assert.False(registry.IsSettled("key", previous));
    }

    /// <summary>在真实 UA 桥接上交错旧注册、注销和新注册。服务只做内存登记，不创建监听端口。</summary>
    [Fact]
    public async Task LateUaRegistrationDetachesOnlyTheOldInstance()
    {
        var token = TestContext.Current.CancellationToken;
        await using var service = new OpcUaServiceOperate(new OpcUaServiceData.Basics { CloseDaqOnStop = false });
        await using var previous = new FakeDaq();
        await using var current = new FakeDaq();
        var plugin = new PluginConfigModel { Name = "same-config" };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        IReadOnlyCollection<Snet.Iot.Daq.Core.@interface.IAddressModel> Models() =>
            [new AddressModelCore { Address = "DB5.DBW0", Type = DataType.Short, Length = 1 }];
        // 让旧设备停在已经取得登记权但尚未调用真实桥接的阶段，精确复现设备切换时的次序。
        var late = Task.Run(() => UaForwarding.EnsureRegisteredAsync(service, plugin, previous, () =>
        {
            entered.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10), token)) throw new TimeoutException();
            return Models();
        }, false, token), token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Null(await UaForwarding.UnregisterAsync(service, plugin.Guid, previous, token));
            var registration = await UaForwarding.EnsureRegisteredAsync(service, plugin, current, Models, false, token);
            Assert.True(registration?.Status, registration?.Message);
        }
        finally
        {
            resume.Set();
            await late;
        }
        Assert.Null(await late);
        Assert.False(UaForwarding.IsUpToDate(service, plugin.Guid, previous));
        Assert.True(UaForwarding.IsUpToDate(service, plugin.Guid, current));
        Assert.True((await UaForwarding.UnregisterAsync(service, plugin.Guid, current, token))?.Status);
        // 旧对象可以重新登记，说明取消的是旧绑定且借用期间没有被关闭或释放。
        Assert.True((await UaForwarding.EnsureRegisteredAsync(service, plugin, previous, Models, false, token))?.Status);
        Assert.True((await UaForwarding.UnregisterAsync(service, plugin.Guid, previous, token))?.Status);
        Assert.Equal(0, previous.Closes + current.Closes + previous.Disposals + current.Disposals);
    }
}
