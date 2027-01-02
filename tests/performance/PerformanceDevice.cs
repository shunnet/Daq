using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.viewModel;
using Snet.Iot.Daq.Web.Services;
using Snet.Model.@enum;
using Snet.Model.@interface;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>通过宿主真实订阅、入队与转发流程执行批次。只替换设备和消息插件，不加载外部配置。</summary>
internal sealed class PerformanceDevice : IAsyncDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly FakeDaq driver = new();
    private readonly List<PerformanceMq> sinks = [];
    private readonly ProjectTreeViewModelCore node;
    private readonly IAsyncDisposable host;
    private readonly Func<Task> apply;
    private DqaHandler? handler;
    private string topic = "before";

    /// <summary>创建独立的设备树。不同设备可绑定同一组配置，每个点位拥有自己的树节点。</summary>
    internal PerformanceDevice(string kind, int index, int points, PluginConfigModel[] targets)
    {
        node = new(new PluginConfigModel { Name = "fixture" }) { Name = $"device-{index}" };
        for (int i = 0; i < points; i++)
        {
            var point = new AddressModelCore { Address = $"D{i}", Length = 1, Topic = topic };
            driver.Values[point.Address] = i;
            node.Details.Add(new ProjectDetailsTreeViewModelCore(point,
                [.. targets.Select(target => new ProjectDetailsTreeViewModelCore(target))]));
        }
        if (kind == "Web")
        {
            var web = new DeviceRuntime(node, () => null, _ => { }, _ => { }, new LocalizationService(), new object());
            host = web;
            var change = typeof(DeviceRuntime).GetMethod("ApplySettingsAsync", Private)!
                .CreateDelegate<Func<IProjectTreeViewModel, IReadOnlySet<string>, IReadOnlyDictionary<string, string>, Task>>(web);
            apply = () => change(node, new HashSet<string>(), new Dictionary<string, string>());
        }
        else
        {
            var wpf = new ConsoleDeviceModel(_ => "fixture", () => null);
            host = wpf;
            apply = () => wpf.SettingsAsync(node, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, new HashSet<string>());
        }
    }

    /// <summary>按实际设备快照预装测试插件，再由宿主建立有界通道、消费者和订阅。</summary>
    internal async Task StartAsync(PluginConfigModel[] targets)
    {
        await apply();
        var config = host is DeviceRuntime ? Field<PluginConfigModel>(host, "_daqConfig")
            : (PluginConfigModel)typeof(ConsoleDeviceModel).GetProperty("DaqData", Private)!.GetValue(host)!;
        handler = await DqaHandler.InstanceAsync(config);
        Field<ConcurrentDictionary<string, IDaq>>(handler, "icoDaq")[config.Guid] = driver;
        var cache = Field<ConcurrentDictionary<string, MqHandler>>(host, host is DeviceRuntime ? "_mqHandlers" : "mqHandlers");
        foreach (var target in targets)
        {
            var plugin = DispatchProxy.Create<IMq, PerformanceMq>();
            var sink = (PerformanceMq)(object)plugin;
            sink.Handler = cache[target.Guid] = MqHandler.CreateScoped(target);
            Field<ConcurrentDictionary<string, IMq>>(sink.Handler, "icoMq")[target.Guid] = plugin;
            sinks.Add(sink);
        }
        if (host is DeviceRuntime web) await web.CollectAsync();
        else await ((ConsoleDeviceModel)host).Collect.ExecuteAsync(null);
        Assert.Equal(1, driver.Subscriptions);
    }

    /// <summary>仅修改转发主题，验证刷新后继续沿用原驱动及连接。</summary>
    internal async Task ChangeAsync()
    {
        topic = "after";
        foreach (var point in node.Details) point.AddressDetails.Topic = topic;
        await apply();
        Assert.Equal(1, driver.Subscriptions);
        Assert.Equal(0, driver.Disposals);
    }

    /// <summary>每个目标均应收到所有点位。收到最后一条后还需等待宿主完成异步记账。</summary>
    internal async Task PublishAsync(string phase, int delayMs, CancellationToken token)
    {
        var received = Task.WhenAll(sinks.Select((sink, i) => sink.Prepare(node.Details.Count, topic,
            i == 0 && phase == "slow" ? delayMs : 0, i == 0 && phase == "failure")));
        await driver.PublishAsync();
        await received.WaitAsync(token);
        for (int attempt = 0; !sinks.TrueForAll(sink => sink.Reported); attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempt < 4) await Task.Yield();
            else await Task.Delay(1, token);
        }
        foreach (var sink in sinks) sink.Verify();
    }

    /// <summary>仅测试装配访问私有缓存，不为压测改变正式公共契约。</summary>
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;

    /// <summary>启动失败也要释放已注册的设备。正常停采时验证宿主已完整回收所有插件。</summary>
    public async ValueTask DisposeAsync()
    {
        try { await host.DisposeAsync(); }
        finally
        {
            if (handler is not null) await handler.DisposeAsync();
            else await driver.DisposeAsync();
        }
        Assert.Equal(1, driver.Disposals);
        foreach (var sink in sinks) Assert.Equal(1, sink.DisposeCount);
    }
}
