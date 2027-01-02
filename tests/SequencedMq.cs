using Snet.Model.data;
using System.Reflection;

namespace Snet.Iot.Daq.Tests;

/// <summary>在原有模拟插件上为连续发送提供独立回执，测试无需轮询正在写入的报文集合。</summary>
public class SequencedMq : ControlledMq
{
    /// <summary>按调用顺序返回预设结果，后续发送使用模拟插件的默认成功结果。</summary>
    internal Task<OperateResult>[] Replies { get; set; } = [];

    /// <summary>第二批已实际到达插件。</summary>
    internal TaskCompletionSource SecondReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>热更新后的第三批已实际到达插件。</summary>
    internal TaskCompletionSource ThirdReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var result = base.Invoke(targetMethod, args);
        if (targetMethod?.Name != "ProduceAsync") return result;
        var count = Messages.Count;
        if (count == 2) SecondReceived.TrySetResult();
        if (count == 3) ThirdReceived.TrySetResult();
        return count <= Replies.Length ? Replies[count - 1] : result;
    }
}
