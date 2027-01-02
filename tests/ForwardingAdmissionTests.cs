using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.@enum;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>使用真实项目签名和设备操作门，精确控制排队、发布、停采顺序，不借助定时延迟推断并发状态。</summary>
public sealed class ForwardingAdmissionTests : IDisposable
{
    /// <summary>正式接纳入口，只在测试初始化时按内部成员名称绑定一次。</summary>
    private static readonly Func<DeviceSettingsSync, CancellationToken, ValueTask> Admit =
        typeof(DeviceSettingsSync).GetMethod("AdmitAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<DeviceSettingsSync, CancellationToken, ValueTask>>();

    /// <summary>目标工作线程完成时调用的正式归还入口。</summary>
    private static readonly Action<DeviceSettingsSync> Complete =
        typeof(DeviceSettingsSync).GetMethod("CompleteBatch", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<DeviceSettingsSync>>();

    /// <summary>宿主启停与配置修改共用的操作门。</summary>
    private readonly SemaphoreSlim _operation = new(1, 1);

    /// <summary>用于测试转发签名变化的设备节点。</summary>
    private readonly ProjectTreeViewModelCore _device = new(new PluginConfigModel { Name = "driver" }) { Name = "machine" };

    /// <summary>以同一地址切换主题，仅改变转发配置。</summary>
    private readonly AddressModelCore _point = new() { Address = "D0", Length = 1, Topic = "before" };

    /// <summary>记录已发布的实际主题，防止只更新签名却没有发布新绑定。</summary>
    private readonly List<string> _published = [];

    /// <summary>单台模拟设备的配置同步器。</summary>
    private readonly DeviceSettingsSync _sync;

    /// <summary>仅在发生死锁时限制测试等待时间，正常流程不依赖时间推进。</summary>
    private readonly CancellationTokenSource _timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    /// <summary>与宿主相同，创建绑定及操作门后再同步项目快照。</summary>
    public ForwardingAdmissionTests()
    {
        _timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var target = new PluginConfigModel { Name = "sink", Type = PluginType.Mq };
        _device.Details.Add(new ProjectDetailsTreeViewModelCore(_point, [new ProjectDetailsTreeViewModelCore(target)]));
        _sync = new DeviceSettingsSync(_operation);
    }

    /// <summary>测试结束时归还本设备使用的定时器与信号量。</summary>
    public void Dispose()
    {
        _timeout.Dispose();
        _operation.Dispose();
    }

    /// <summary>模拟宿主操作门的归属。同步返回时必须已取回操作门，否则本次释放会暴露门计数错误。</summary>
    private async Task<bool?> ApplyAsync(CancellationToken stopping, Func<Task>? stopAsync = null)
    {
        await _operation.WaitAsync(_timeout.Token);
        try
        {
            return await _sync.ApplyAsync(_device, new HashSet<string>(), () => false, () => _sync.Initialized,
                stopAsync ?? (() => throw new InvalidOperationException("转发变更不应停止采集")),
                (_, bindings, _) => _published.Add(bindings.Keys.Single().Topic), stopping);
        }
        finally { _operation.Release(); }
    }

    /// <summary>两批已接纳消息必须分别退出。变更等待期间不得接纳新批次，也不能阻塞停采操作门。</summary>
    [Fact]
    public async Task RefreshWaitsForEveryAdmittedBatchAndBlocksNewAdmissionsUntilPublication()
    {
        Assert.False(await ApplyAsync(_timeout.Token));
        await Admit(_sync, _timeout.Token);
        await Admit(_sync, _timeout.Token);
        var same = ApplyAsync(_timeout.Token);
        Assert.True(same.IsCompletedSuccessfully);
        Assert.False(await same);
        _point.Topic = "after";
        var change = ApplyAsync(_timeout.Token);
        var next = Admit(_sync, _timeout.Token).AsTask();
        Assert.False(change.IsCompleted);
        Assert.False(next.IsCompleted);
        Assert.Equal(1, _operation.CurrentCount);
        Complete(_sync);
        Assert.False(change.IsCompleted);
        Assert.False(next.IsCompleted);
        Assert.Equal(["before", "before"], _published);
        Complete(_sync);
        await next;
        Assert.Equal(["before", "before", "after"], _published);
        Complete(_sync);
        Assert.False(await change.WaitAsync(_timeout.Token));
        Assert.Equal(1, _operation.CurrentCount);
    }

    /// <summary>全局停止可取消配置等待。回调必须先拿到批次门，再归还被取消的旧批次和发布最终快照。</summary>
    [Fact]
    public async Task ShutdownCancelsTheWaitAndReleasesTheGateBeforeStopping()
    {
        Assert.False(await ApplyAsync(_timeout.Token));
        await Admit(_sync, _timeout.Token);
        _point.Topic = "saved";
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        var stopped = false;
        var change = ApplyAsync(stopping.Token, async () =>
        {
            await _sync.BeginBatchAsync(_timeout.Token);
            _sync.EndBatch();
            Assert.Equal(0, _operation.CurrentCount);
            Complete(_sync);
            stopped = true;
        });
        var cancelled = Admit(_sync, stopping.Token).AsTask();
        Assert.False(change.IsCompleted);
        Assert.False(cancelled.IsCompleted);
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(await change.WaitAsync(_timeout.Token));
        Assert.True(stopped);
        Assert.Equal(["before", "saved"], _published);
        Assert.Equal(1, _operation.CurrentCount);
        Assert.Throws<InvalidOperationException>(() => Complete(_sync));
    }

    /// <summary>重启在归零时已经持有操作门。等待中的配置同步必须先放开批次门，允许新订阅处理第一批数据。</summary>
    [Fact]
    public async Task RestartCanTakeTheBatchGateWhileItOwnsTheOperationGate()
    {
        Assert.False(await ApplyAsync(_timeout.Token));
        await Admit(_sync, _timeout.Token);
        _point.Topic = "after";
        var change = ApplyAsync(_timeout.Token);
        await _operation.WaitAsync(_timeout.Token);
        try
        {
            Complete(_sync);
            await _sync.BeginBatchAsync(_timeout.Token);
            _sync.EndBatch();
            Assert.False(change.IsCompleted);
        }
        finally { _operation.Release(); }
        Assert.False(await change.WaitAsync(_timeout.Token));
        Assert.Equal(["before", "after"], _published);
    }

    /// <summary>归零前的多个刷新命令必须按最新版本重读项目。过期请求只归还门，不发布中间配置。</summary>
    [Fact]
    public async Task LatestRefreshSupersedesAnEarlierWaitForAdmittedBatches()
    {
        Assert.False(await ApplyAsync(_timeout.Token));
        await Admit(_sync, _timeout.Token);
        _point.Topic = "intermediate";
        var earlier = ApplyAsync(_timeout.Token);
        _point.Topic = "latest";
        var latest = ApplyAsync(_timeout.Token);
        Assert.False(earlier.IsCompleted);
        Assert.False(latest.IsCompleted);
        Complete(_sync);
        Assert.Null(await earlier.WaitAsync(_timeout.Token));
        Assert.False(await latest.WaitAsync(_timeout.Token));
        Assert.Equal(["before", "latest"], _published);
    }
}
