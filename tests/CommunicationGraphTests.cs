using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.view;
using Snet.Iot.Daq.viewModel;
using Snet.Model.data;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>通过两端共用的序列化边界检查图谱，不加载任何真实插件或建立网络连接。</summary>
public sealed class CommunicationGraphTests
{
    /// <summary>
    /// 在独立 STA 线程创建实际图谱窗口，验证构造时不重新广播语言设置。
    /// 模拟控制台的异步订阅者需回到界面线程才能完成，阻塞式初始化会导致超时。
    /// 不显示窗口，不启动 WebView2 或连接任何设备。
    /// </summary>
    [Fact]
    public async Task OpeningGraphDoesNotResetGlobalLanguage()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var device = new ConsoleDeviceModel { DeviceName = "opc" };
        var thread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var changed = false;
            async Task OnLanguageChanged(object? sender, EventLanguageResult args)
            {
                if (!dispatcher.CheckAccess()) return;
                changed = true;
                await System.Windows.Threading.Dispatcher.Yield();
            }

            Snet.Core.handler.LanguageHandler.OnLanguageEventAsync += OnLanguageChanged;
            try
            {
                var window = new DeviceGraphWindow(device);
                window.Close();
                Assert.False(changed);
                completed.TrySetResult();
            }
            catch (Exception error) { completed.TrySetException(error); }
            finally
            {
                Snet.Core.handler.LanguageHandler.OnLanguageEventAsync -= OnLanguageChanged;
                dispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>模拟宿主向客户端发送快照，检查最终可见字段和类型。</summary>
    private static JsonElement Snapshot(CommunicationGraph graph, bool running = true)
        => JsonSerializer.SerializeToElement(graph.Snapshot(running, new()));

    /// <summary>设备名来自卡片。多个点复用同一配置只产生一个分支，同类不同实例均保留，参数不进入页面。</summary>
    [Fact]
    public void UsesSelectedDeviceAndDistinctBindingsWithoutExposingParameters()
    {
        var source = new PluginConfigModel { Name = "Driver", SN = "Driver.shared.Daq.Config.json", Param = """{"Password":"secret"}""" };
        var first = new PluginConfigModel { Type = PluginType.Mq, Name = "Mq", SN = "Mq.one.Mq.Config.json", Index = 1 };
        var second = new PluginConfigModel { Type = PluginType.Mq, Name = "Mq", SN = "Mq.two.Mq.Config.json", Index = 2, Param = "token" };
        var graph = new CommunicationGraph("设备二", source, new()
        {
            [new AddressModelCore { Address = "D0" }] = [second, first],
            [new AddressModelCore { Address = "D1" }] = [new PluginConfigModel { Guid = first.Guid, SN = first.SN, Name = first.Name, Type = first.Type }],
            [new AddressModelCore { Address = "D2" }] = []
        }, true);
        var data = Snapshot(graph);
        Assert.Equal("设备二", data.GetProperty("name").GetString());
        Assert.Equal(3, data.GetProperty("points").GetInt32());
        Assert.True(data.GetProperty("blocked").GetBoolean());
        Assert.Equal(new[] { "one", "two" }, data.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.DoesNotContain("secret", data.GetRawText());
        Assert.DoesNotContain("token", data.GetRawText());
        Assert.False(data.TryGetProperty("param", out _));
    }

    /// <summary>采样和轮询周期使用毫秒，停止后保留布局，清零频率，不伪造首个采样。</summary>
    [Theory]
    [InlineData("""{"SamplingInterval":250,"HandleInterval":1000}""", 4)]
    [InlineData("""{"HandleInterval":"2000"}""", 0.5)]
    [InlineData("""{"SamplingInterval":0,"HandleInterval":200}""", 5)]
    [InlineData("custom", 0)]
    public void ReadsFrequencyAndStopsWithoutFabricatedValues(string param, double expected)
    {
        var graph = new CommunicationGraph("A", new PluginConfigModel { Param = param }, new(), false);
        var data = Snapshot(graph);
        Assert.Equal(expected, data.GetProperty("frequency").GetDouble());
        Assert.Equal(0, data.GetProperty("targets").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("valid").ValueKind);
        Assert.Equal(0, Snapshot(graph, false).GetProperty("frequency").GetDouble());
    }

    /// <summary>订阅型驱动未配置周期时按回调间隔估算，重启后必须重新观察两批数据。</summary>
    [Fact]
    public async Task ObservesCallbackCadenceWhenNoPeriodIsConfigured()
    {
        var graph = new CommunicationGraph("A", new PluginConfigModel(), new(), false);
        graph.RecordBatch();
        Assert.Equal(0, Snapshot(graph).GetProperty("frequency").GetDouble());
        await Task.Delay(10, TestContext.Current.CancellationToken);
        graph.RecordBatch();
        Assert.True(Snapshot(graph).GetProperty("frequency").GetDouble() > 0);
        graph.Reset();
        graph.RecordBatch();
        Assert.Equal(0, Snapshot(graph).GetProperty("frequency").GetDouble());
    }

    /// <summary>同一点重复上报、组包解包失败、停止重启均不能导致有效数累加或沿用旧值。</summary>
    [Fact]
    public void CountsLatestLogicalQualityAndClearsOldRun()
    {
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> points = new()
        {
            [new AddressModelCore { Address = "D0" }] = [],
            [new AddressModelCore { Address = "D1" }] = []
        };
        var graph = new CommunicationGraph("A", new PluginConfigModel(), points, false);
        List<BytesModel> batch = [new() { Address = "D0" }, new() { Address = "D1" }];
        graph.RecordSample("D0", batch, true);
        graph.RecordSample("D1", "[]", true);
        Assert.Equal(JsonValueKind.Null, Snapshot(graph).GetProperty("valid").ValueKind);
        graph.RecordPoint("D0", true);
        graph.RecordPoint("D0", true);
        graph.RecordPoint("other", true);
        Assert.Equal(1, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordPoint("D1", true);
        Assert.Equal(2, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordSample("D0", batch, false);
        Assert.Equal(0, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordSample("D1", null, true);
        Assert.Equal(1, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordFailure();
        Assert.Equal(0, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordPoint("D1", true);
        Assert.Equal(1, Snapshot(graph).GetProperty("valid").GetInt32());
        graph.RecordPoint("D1", false);
        graph.Reset();
        Assert.Equal(JsonValueKind.Null, Snapshot(graph).GetProperty("valid").ValueKind);
        graph.RecordPoint("D1", false);
        Assert.Equal(0, Snapshot(graph).GetProperty("valid").GetInt32());
    }

    /// <summary>分档以每个点在本次运行中的累计成功率为准。尚未采集的点不计入失败，重启后清空各档。</summary>
    [Fact]
    public void QualityBandsRespectThresholdsAndReset()
    {
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses = new();
        for (var i = 0; i < 5; i++) addresses[new AddressModelCore { Address = $"D{i}" }] = [];
        var graph = new CommunicationGraph("设备", new PluginConfigModel(), addresses, false);
        var good = new[] { 999, 990, 950, 949 };
        for (var point = 0; point < good.Length; point++)
            for (var sample = 0; sample < 1000; sample++)
                graph.RecordPoint($"D{point}", sample < good[point]);

        var data = Snapshot(graph);
        Assert.Equal(4, data.GetProperty("sampled").GetInt32());
        Assert.Equal(new[] { 1, 1, 1, 1 }, data.GetProperty("bands").EnumerateArray().Select(b => b.GetInt32()));
        graph.RecordFailure();
        Assert.Equal(new[] { 0, 1, 1, 3 }, Snapshot(graph).GetProperty("bands").EnumerateArray().Select(b => b.GetInt32()));
        graph.Reset();
        Assert.Equal(0, Snapshot(graph).GetProperty("sampled").GetInt32());
        Assert.All(Snapshot(graph).GetProperty("bands").EnumerateArray(), b => Assert.Equal(0, b.GetInt32()));
    }

    /// <summary>同名采集设备按运行标识区分，共用转发目标保留同一个标识，便于总览合并、单机拆分。</summary>
    [Fact]
    public void SnapshotsIdentifySharedTargetsAndIndependentCollectors()
    {
        var target = new PluginConfigModel { Name = "MQTT", Type = PluginType.Mq };
        var sources = Enumerable.Range(0, 2).Select(_ => new CommunicationGraph("同名", new PluginConfigModel(),
            new() { [new AddressModelCore { Address = "D0" }] = [target] }, false)).ToArray();
        Assert.NotEqual(sources[0].Id, sources[1].Id);
        foreach (var source in sources)
        {
            source.RecordBatch();
            var data = JsonSerializer.SerializeToElement(source.Snapshot(true, new(), 42));
            Assert.Equal(source.Id, data.GetProperty("id").GetString());
            Assert.Equal(target.Guid, data.GetProperty("targets")[0].GetProperty("id").GetString());
            Assert.Equal(42, data.GetProperty("uptime").GetInt32());
            Assert.True(data.GetProperty("updated").GetInt64() > 0);
            Assert.Equal(0, Snapshot(source, false).GetProperty("updated").GetInt64());
        }
    }

    /// <summary>插件故障按连续区间计数；普通信息、插件恢复和转发均不得修改点位质量。</summary>
    [Fact]
    public void PluginRecoveryPreservesPointFailures()
    {
        var graph = new CommunicationGraph("opc2", new PluginConfigModel(), new()
        {
            [new AddressModelCore { Address = "D0" }] = [],
            [new AddressModelCore { Address = "D1" }] = []
        }, false);
        Assert.Equal("未采集", graph.CollectionStatus);
        Assert.True(graph.RecordSample("D0", new AddressValue { Quality = QualityType.Normal }));
        Assert.False(graph.RecordSample("D1", new AddressValue { Quality = QualityType.ParseError }));
        Assert.Equal("告警", graph.CollectionStatus);
        var retry = EventInfoResult.CreateFailureResult("[ 重连中 ] private endpoint");
        graph.RecordInfo(retry);
        graph.RecordInfo(retry);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("读操作失败"));
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("普通通知"));
        Assert.Equal("重连中", graph.CollectionStatus);
        var snapshot = Snapshot(graph);
        Assert.True(snapshot.GetProperty("reconnecting").GetBoolean());
        Assert.Equal(1, snapshot.GetProperty("incidents").GetInt32());
        Assert.DoesNotContain("private endpoint", snapshot.ToString());
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("重连成功"));
        Assert.Equal("告警", graph.CollectionStatus);
        graph.RecordFailure();
        graph.RecordInfo(EventInfoResult.CreateFailureResult("插件内部异常"));
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("恢复"));
        Assert.Equal("异常", graph.CollectionStatus);
        Assert.Equal(2, Snapshot(graph).GetProperty("incidents").GetInt32());
        graph.RecordPoint("D0", true);
        graph.RecordPoint("D1", true);
        Assert.Equal("正常", graph.CollectionStatus);
        graph.Reset();
        Assert.Equal(0, Snapshot(graph).GetProperty("incidents").GetInt32());
        Assert.Equal("未采集", graph.CollectionStatus);
    }

    /// <summary>重连成功时仍有坏点，须等质量恢复才写一次日志；停机重置不算恢复。</summary>
    [Fact]
    public void RecoveryRequiresHealthyPluginAndPoints()
    {
        var graph = new CommunicationGraph("opc", new PluginConfigModel(), new()
        {
            [new AddressModelCore { Address = "D0" }] = []
        }, false);
        graph.RecordPoint("D0", true);
        graph.ObserveStatus(out var elapsed);
        Assert.Null(elapsed);
        graph.RecordInfo(EventInfoResult.CreateFailureResult("[ 重连中 ]"));
        Assert.Equal("重连中", graph.ObserveStatus(out elapsed));
        graph.RecordFailure();
        graph.RecordInfo(EventInfoResult.CreateSuccessResult("重连成功"));
        Assert.Equal("异常", graph.ObserveStatus(out elapsed));
        Assert.Null(elapsed);
        graph.RecordPoint("D0", true);
        Assert.Equal("正常", graph.ObserveStatus(out elapsed));
        Assert.NotNull(elapsed);
        graph.ObserveStatus(out elapsed);
        Assert.Null(elapsed);
        graph.RecordFailure();
        graph.ObserveStatus(out _);
        graph.Reset();
        graph.RecordPoint("D0", true);
        graph.ObserveStatus(out elapsed);
        Assert.Null(elapsed);
        Assert.EndsWith("25:00:00.000", CommunicationGraph.RecoveryMessage("opc", "恢复", TimeSpan.FromHours(25)));
    }
}
