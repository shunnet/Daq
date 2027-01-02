using Snet.Iot.Daq.Core.handler;
using Snet.Model.data;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>每个目标独占一个代理。只核对主题、非空报文和计数，不保留消息正文，避免长测本身占满内存。</summary>
public class PerformanceMq : CodeQualityTests.FakeMq
{
    private static readonly Task<OperateResult> Ok = Task.FromResult(OperateResult.CreateSuccessResult("ok"));
    private static readonly Task<OperateResult> Failure = Task.FromResult(OperateResult.CreateFailureResult("injected"));
    private TaskCompletionSource received = null!;
    private string topic = "";
    private int remaining;
    private int delay;
    private bool fail;
    private long expected;

    /// <summary>装配时绑定宿主计数器，批次结束后核实成功数与最新状态。</summary>
    internal MqHandler Handler { get; set; } = null!;

    /// <summary>前一批全部结束后才能重新装填。故障覆盖整批，慢速只延迟本批第一条。</summary>
    internal Task Prepare(int count, string nextTopic, int delayMs, bool failed)
    {
        remaining = count;
        topic = nextTopic;
        delay = delayMs;
        fail = failed;
        if (!failed) expected += count;
        received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return received.Task;
    }

    /// <summary>插件回执早于宿主记账。失败时成功数保持不变，需同时核对最后状态。</summary>
    internal bool Reported => Handler.SentCount >= expected && Handler.LastSendSucceeded == !fail;

    /// <summary>失败目标不得计入成功数，成功目标必须全部计入。</summary>
    internal void Verify()
    {
        Assert.Equal(0, remaining);
        Assert.Equal(expected, Handler.SentCount);
        Assert.Equal(!fail, Handler.LastSendSucceeded);
        Assert.Equal(0, DisposeCount);
    }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "GetStatusAsync") return Ok;
        if (method?.Name != "ProduceAsync") return base.Invoke(method, args);
        if ((string?)args![0] != topic || args[1] is not string { Length: > 0 })
            received.TrySetException(new InvalidOperationException("转发主题不匹配或消息为空"));
        if (delay == 0) return Acknowledge();
        var ms = delay;
        delay = 0;
        return DelayAsync(ms, (CancellationToken)args[3]!);
    }

    /// <summary>慢速目标在停采时遵循宿主的取消令牌。</summary>
    private async Task<OperateResult> DelayAsync(int ms, CancellationToken token)
    {
        await Task.Delay(ms, token);
        return await Acknowledge();
    }

    /// <summary>同一目标按序发送，最后一条才唤醒等待该设备的测试线程。</summary>
    private Task<OperateResult> Acknowledge()
    {
        if (--remaining == 0) received.TrySetResult();
        return fail ? Failure : Ok;
    }
}
