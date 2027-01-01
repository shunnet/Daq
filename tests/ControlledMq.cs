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
    public int? CodePage { get; private set; }

    /// <summary>记录宿主实际传给消息插件的停止令牌，支持验证在途调用的协作取消。</summary>
    public CancellationToken SendToken { get; private set; }

    /// <summary>启用时模拟支持在途取消的插件，关闭时模拟只能等待底层发送返回的插件。</summary>
    public bool ObserveCancellation { get; set; }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var result = base.Invoke(targetMethod, args);
        if (targetMethod?.Name != "ProduceAsync") return result;
        CodePage = ((System.Text.Encoding?)args![2])?.CodePage;
        SendToken = (CancellationToken)args[3]!;
        Received.TrySetResult();
        if (Response is null) return result;
        return ObserveCancellation ? Response.WaitAsync(SendToken) : Response;
    }
}
