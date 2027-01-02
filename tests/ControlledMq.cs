using Snet.Model.data;
using System.Reflection;

namespace Snet.Iot.Daq.Tests;

/// <summary>沿用现有 IMq 替身，允许测试在插件收到报文后精确控制返回或异常，不用固定延迟推断执行顺序。</summary>
public class ControlledMq : CodeQualityTests.FakeMq
{
    /// <summary>第一条报文已交给插件。</summary>
    public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>指定任务时挂起当前发送，供测试确认切换期间没有提前关闭连接。</summary>
    public Task<OperateResult>? Response { get; set; }

    /// <summary>最后一次发送传入插件的代码页，用于区分直采点与解包子点的编码来源。</summary>
    public int? CodePage => MessageEncoding?.CodePage;

    /// <summary>保留插件实际收到的编码，验证字节序标记和编码回退规则。</summary>
    public System.Text.Encoding? MessageEncoding { get; private set; }

    /// <summary>记录宿主实际传给消息插件的停止令牌，支持验证在途调用的协作取消。</summary>
    public CancellationToken SendToken { get; private set; }

    /// <summary>启用时模拟支持在途取消的插件，关闭时模拟只能等待底层发送返回的插件。</summary>
    public bool ObserveCancellation { get; set; }

    /// <summary>为在途发送注册会抛错的取消回调，模拟故障插件在停采时破坏取消流程。</summary>
    public bool ThrowOnCancellation { get; set; }

    /// <summary>取消回调实际抛错的次数，避免未触发故障就误判清理动作通过。</summary>
    public int CancellationFailures { get; private set; }

    /// <summary>先建立可取消的等待，再注册故障回调。宿主收到就绪通知时两者均已生效。</summary>
    private async Task<OperateResult> WaitWithFailureAsync(Task<OperateResult> response, CancellationToken token)
    {
        var waiting = response.WaitAsync(token);
        using var registration = token.Register(() =>
        {
            CancellationFailures++;
            throw new InvalidOperationException("模拟插件取消回调失败");
        });
        Received.TrySetResult();
        return await waiting;
    }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var result = base.Invoke(targetMethod, args);
        if (targetMethod?.Name != "ProduceAsync") return result;
        MessageEncoding = (System.Text.Encoding?)args![2];
        SendToken = (CancellationToken)args[3]!;
        if (ThrowOnCancellation && ObserveCancellation && Response is { } response)
            return WaitWithFailureAsync(response, SendToken);
        Received.TrySetResult();
        if (Response is null) return result;
        return ObserveCancellation ? Response.WaitAsync(SendToken) : Response;
    }
}
