using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>
/// 通过现有公开发送入口检查设备独占的连接状态、逐条失败反馈和停止语义。
/// 仅用内存插件，无真实主题、凭据或网络连接。
/// </summary>
public sealed class ForwardingConnectionTests
{
    /// <summary>首次并发发送只允许一次状态检查。每条发送均到达插件，并保留独立结果与计数。</summary>
    [Fact]
    public async Task ConcurrentCallersShareOneProbeAndKeepEverySend()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        await using var handler = MqHandler.CreateScoped(target);
        var mq = Attach(handler, target);
        var initial = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        mq.Status = initial.Task;
        var sends = Enumerable.Range(0, 24).Select(i => handler.ProduceAsync(target.Guid,
            new AddressModelCore { Topic = $"point-{i}" }, new AddressValue { ResultValue = i })).ToArray();
        initial.SetResult(OperateResult.CreateSuccessResult("ready"));
        var results = await Task.WhenAll(sends).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.All(results, result => Assert.True(result.Status));
        Assert.Equal(1, mq.Checks);
        Assert.Equal(0, mq.Opens);
        Assert.Equal(24, mq.Messages.Select(item => item.Topic).Distinct().Count());
        Assert.Equal(24, handler.SentCount);
        Assert.Single(mq.Info!.GetInvocationList());
        await handler.DisposeAsync();
        Assert.Null(mq.Info);
        Assert.Equal(1, mq.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            handler.ProduceAsync(target.Guid, new AddressModelCore(), new AddressValue()));
    }

    /// <summary>故障目标在退避期间逐次报告失败，其他目标仍按顺序收到全部消息。正向事件仅允许提前复查。</summary>
    [Fact]
    public async Task FailedConnectionDoesNotSwallowReportsOrBlockHealthyTargets()
    {
        var failed = new PluginConfigModel { Type = PluginType.Mq };
        var healthy = new PluginConfigModel { Type = PluginType.Mq };
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var first = handlers[failed.Guid] = MqHandler.CreateScoped(failed);
        await using var second = handlers[healthy.Guid] = MqHandler.CreateScoped(healthy);
        var offline = Attach(first, failed);
        var online = Attach(second, healthy);
        offline.Status = Task.FromResult(OperateResult.CreateFailureResult("disconnected"));
        var reports = new List<(string Guid, OperateResult Result)>();
        Task Report(PluginConfigModel plugin, string _, OperateResult result, CancellationToken token)
        {
            reports.Add((plugin.Guid, result));
            return Task.CompletedTask;
        }

        var point = new AddressModelCore { Address = "D0", Topic = "test" };
        ValueTask Send(int i) => MqHandler.ForwardAsync(handlers, [failed, healthy], point, new AddressValue { ResultValue = i },
            "device·", Report, TestContext.Current.CancellationToken);
        await Send(0);
        // 冻结这轮等待时间，避免负载高时短暂的退避先于断言自然到期。
        SetProbeDeadline(first, failed, long.MaxValue);
        await offline.Info!(offline, new EventInfoResult(false, "still down"));
        await Send(1);
        await Send(2);
        Assert.Equal(1, offline.Checks);
        Assert.Equal(1, offline.Opens);
        Assert.Equal(6, reports.Count);
        for (int i = 0; i < reports.Count; ++i)
        {
            Assert.Equal(i % 2 == 0 ? failed.Guid : healthy.Guid, reports[i].Guid);
            Assert.Equal(i % 2 != 0, reports[i].Result.Status);
        }
        Assert.Same(await offline.Open, reports[0].Result);
        Assert.NotSame(reports[2].Result, reports[4].Result);
        Assert.False(string.IsNullOrWhiteSpace(reports[2].Result.Message));
        Assert.False(first.LastSendSucceeded);
        Assert.Empty(offline.Messages);
        Assert.Equal(0, first.SentCount);
        Assert.Equal(3, second.SentCount);

        offline.Status = Task.FromResult(OperateResult.CreateSuccessResult("recovered"));
        await offline.Info!(offline, new EventInfoResult(true, "ready"));
        await Send(3);
        await Send(4);
        Assert.Equal(2, offline.Checks);
        Assert.Equal(1, offline.Opens);
        Assert.Equal(1, online.Checks);
        Assert.Equal(2, first.SentCount);
        Assert.True(first.LastSendSucceeded);
        Assert.Equal(5, second.SentCount);
        Assert.Equal(10, reports.Count);
        Assert.Equal(online.Messages.Skip(3), offline.Messages);
    }

    /// <summary>失败回执与异常均不得盲目重发。下一条先复查，正常状态不再发起打开，失败状态允许重连。</summary>
    [Fact]
    public async Task FailedSendRequiresFreshStatusAndCannotRetryAmbiguousDelivery()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        await using var handler = MqHandler.CreateScoped(target);
        var mq = Attach(handler, target);
        var point = new AddressModelCore { Topic = "test" };
        Task<OperateResult> Send(int i) => handler.ProduceAsync(target.Guid, point, new AddressValue { ResultValue = i });

        mq.Send = Task.FromResult(OperateResult.CreateFailureResult("bad topic"));
        Assert.Same(await mq.Send, await Send(0));
        mq.Send = null;
        Assert.True((await Send(1)).Status);
        Assert.True((await Send(2)).Status);
        Assert.Equal(2, mq.Checks);
        Assert.Equal(0, mq.Opens);
        mq.Send = Task.FromException<OperateResult>(new IOException("transport"));
        await Assert.ThrowsAsync<IOException>(() => Send(3));
        mq.Send = null;
        mq.Status = Task.FromResult(OperateResult.CreateFailureResult("down"));
        mq.Open = Task.FromResult(OperateResult.CreateSuccessResult("reconnected"));
        Assert.True((await Send(4)).Status);
        Assert.True((await Send(5)).Status);
        Assert.Equal(3, mq.Checks);
        Assert.Equal(1, mq.Opens);
        Assert.Equal(6, mq.Messages.Count);
        Assert.Equal(4, handler.SentCount);
    }

    /// <summary>插件的离线事件在迟到的发送完成之前生效，不能被旧的成功回执覆盖。原宿主事件仍保留 GUID。</summary>
    [Fact]
    public async Task DisconnectionDuringInFlightSendSurvivesLateSuccess()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        await using var handler = MqHandler.CreateScoped(target);
        var mq = Attach(handler, target);
        var completion = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        mq.Send = completion.Task;
        object? sender = null;
        EventInfoResult? info = null;
        handler.OnInfoEventAsync += (source, e) =>
        {
            sender = source;
            info = e;
            return Task.CompletedTask;
        };
        var point = new AddressModelCore { Topic = "test" };
        var send = handler.ProduceAsync(target.Guid, point, new AddressValue());
        var lost = new EventInfoResult(false, "lost");
        try { await mq.Info!(mq, lost); }
        finally { completion.TrySetResult(OperateResult.CreateSuccessResult("sent")); }
        Assert.True((await send).Status);
        Assert.Same(lost, info);
        Assert.Equal(target.Guid, sender);
        mq.Send = null;
        mq.Status = Task.FromResult(OperateResult.CreateFailureResult("down"));
        mq.Open = Task.FromResult(OperateResult.CreateSuccessResult("up"));
        Assert.True((await handler.ProduceAsync(target.Guid, point, new AddressValue())).Status);
        Assert.True((await handler.ProduceAsync(target.Guid, point, new AddressValue())).Status);
        Assert.Equal(2, mq.Checks);
        Assert.Equal(1, mq.Opens);
        Assert.Equal(3, handler.SentCount);
    }

    /// <summary>停止令牌可中断正在进行的状态检查。取消不会启动退避，下一次独立调用能够立即重试。</summary>
    [Fact]
    public async Task CancelledProbeIsNotAConnectionFailure()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        var handlers = new ConcurrentDictionary<string, MqHandler>();
        await using var handler = handlers[target.Guid] = MqHandler.CreateScoped(target);
        var mq = Attach(handler, target);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var status = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        mq.Status = status.Task;
        var point = new AddressModelCore { Topic = "test" };
        var pending = MqHandler.ForwardAsync(handlers, [target], point, new AddressValue(), "device·",
            static (_, _, _, _) => throw new InvalidOperationException("取消后不应报告插件错误"), source.Token).AsTask();
        try
        {
            Assert.Equal(1, mq.Checks);
            await source.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally { status.TrySetResult(OperateResult.CreateSuccessResult("ok")); }
        Assert.Empty(mq.Messages);
        Assert.True((await handler.ProduceAsync(target.Guid, point, new AddressValue())).Status);
        Assert.Equal(2, mq.Checks);
        Assert.Equal(1, handler.SentCount);
    }

    /// <summary>状态检查异常和建连失败共同参与退避，达到上限后保持间隔。恢复成功后下一轮从最短间隔开始。</summary>
    [Fact]
    public async Task ProbeExceptionsAndOpenFailuresHaveBoundedBackoffThatResetsAfterRecovery()
    {
        var target = new PluginConfigModel { Type = PluginType.Mq };
        await using var handler = MqHandler.CreateScoped(target);
        var mq = Attach(handler, target);
        var point = new AddressModelCore { Topic = "test" };
        Task<OperateResult> Send() => handler.ProduceAsync(target.Guid, point, new AddressValue());
        mq.Status = Task.FromException<OperateResult>(new IOException("status"));
        await Assert.ThrowsAsync<IOException>(Send);
        Assert.Equal(250, SetProbeDeadline(handler, target, long.MaxValue));
        mq.Status = Task.FromResult(OperateResult.CreateFailureResult("down"));
        foreach (int delay in new[] { 500, 1000, 2000, 4000, 8000, 8000 })
        {
            int before = mq.Checks;
            Assert.False((await Send()).Status);
            Assert.Equal(before, mq.Checks);
            SetProbeDeadline(handler, target, 0);
            Assert.Same(await mq.Open, await Send());
            Assert.Equal(before + 1, mq.Checks);
            Assert.Equal(delay, SetProbeDeadline(handler, target, long.MaxValue));
        }

        SetProbeDeadline(handler, target, 0);
        mq.Status = Task.FromResult(OperateResult.CreateSuccessResult("up"));
        Assert.True((await Send()).Status);
        Assert.Equal(0, SetProbeDeadline(handler, target, 0));
        await mq.Info!(mq, new EventInfoResult(false, "again"));
        mq.Status = Task.FromResult(OperateResult.CreateFailureResult("down"));
        Assert.Same(await mq.Open, await Send());
        Assert.Equal(250, SetProbeDeadline(handler, target, 0));
        Assert.Single(mq.Messages);
    }

    /// <summary>首个目标的连接缓存不能跨标识使用，其他目标重新探测也不能使首个目标断线。</summary>
    [Fact]
    public async Task AlternatingTargetsKeepIndependentReadyState()
    {
        var first = new PluginConfigModel { Type = PluginType.Mq, Guid = "A" };
        var second = new PluginConfigModel { Type = PluginType.Mq, Guid = "a" };
        await using var handler = MqHandler.CreateScoped(first);
        var left = Attach(handler, first);
        var right = Attach(handler, second);
        foreach (var target in new[] { first, second, second, first })
        {
            if (right.Messages.Count == 1 && target == second)
                await right.Info!(right, new EventInfoResult(false, "offline"));
            var result = await handler.ProduceAsync(target.Guid, new AddressModelCore { Topic = target.Guid },
                new AddressValue { ResultValue = 1 });
            Assert.True(result.Status);
        }
        Assert.Equal(1, left.Checks);
        Assert.Equal(2, right.Checks);
        Assert.Equal(["A", "A"], left.Messages.Select(x => x.Topic));
        Assert.Equal(["a", "a"], right.Messages.Select(x => x.Topic));
        Assert.Equal(4, handler.SentCount);
    }

    /// <summary>模拟单调时钟到期或尚未到期。只调整退避截止时刻，探测、倍增和复位均由处理器实际执行。</summary>
    /// <returns>处理器本次选择的退避毫秒数，重新连接成功时为零。</returns>
    private static int SetProbeDeadline(MqHandler handler, PluginConfigModel target, long deadline)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var cache = (System.Collections.IDictionary)typeof(MqHandler).GetField("_states", fields)!.GetValue(handler)!;
        var state = cache[target.Guid]!;
        state.GetType().GetField("_retryAt", fields)!.SetValue(state, deadline);
        return (int)state.GetType().GetField("_delayMs", fields)!.GetValue(state)!;
    }

    /// <summary>只替换插件实例，状态验证、事件注册、消息序列化和连接释放均走真实的 MqHandler 代码。</summary>
    private static ConnectionProbeMq Attach(MqHandler handler, PluginConfigModel target)
    {
        var connection = DispatchProxy.Create<IMq, ConnectionProbeMq>();
        var cache = typeof(MqHandler).GetField("icoMq", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsType<ConcurrentDictionary<string, IMq>>(cache.GetValue(handler))[target.Guid] = connection;
        return (ConnectionProbeMq)(object)connection;
    }
}
