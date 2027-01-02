using Snet.Model.data;
using Snet.Model.@event;
using System.Reflection;

namespace Snet.Iot.Daq.Tests;

/// <summary>
/// 在已有 IMq 替身上记录真实的探测、建连和事件调用。测试可挂起探测或发送，
/// 并按指定顺序发布信息事件，无须外部 Broker 或依赖网络时延。
/// </summary>
public class ConnectionProbeMq : CodeQualityTests.FakeMq
{
    /// <summary>当前插件持有的信息订阅，用于模拟断线、重连和核对最终退订。</summary>
    public EventHandlerAsync<EventInfoResult>? Info { get; private set; }

    /// <summary>控制下一次状态检查的返回。允许模拟检查期间取消或异常。</summary>
    public Task<OperateResult> Status { get; set; } = Task.FromResult(OperateResult.CreateSuccessResult("ready"));

    /// <summary>插件在未连接时执行打开操作的结果。</summary>
    public Task<OperateResult> Open { get; set; } = Task.FromResult(OperateResult.CreateFailureResult("offline"));

    /// <summary>指定后由测试决定本次生产的完成时机与结果。空值沿用现有替身的正常发送。</summary>
    public Task<OperateResult>? Send { get; set; }

    /// <summary>检查状态和执行打开的累计次数。由测试在异步操作已挂起或完成后读取。</summary>
    public int Checks => Volatile.Read(ref _checks);

    /// <summary>只有状态明确未连接时才应调用的打开次数。</summary>
    public int Opens => Volatile.Read(ref _opens);

    /// <summary>允许多个独立调用并发请求状态检查，用原子计数发现重复探测。</summary>
    private int _checks;

    /// <summary>独立累计打开次数，以便区分主动重连与插件自行恢复。</summary>
    private int _opens;

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "add_OnInfoEventAsync":
                Info += (EventHandlerAsync<EventInfoResult>)args![0]!;
                return null;
            case "remove_OnInfoEventAsync":
                Info -= (EventHandlerAsync<EventInfoResult>)args![0]!;
                return null;
            case "GetStatusAsync":
                Interlocked.Increment(ref _checks);
                return Status.WaitAsync((CancellationToken)args![0]!);
            case "OnAsync":
                Interlocked.Increment(ref _opens);
                return Open.WaitAsync((CancellationToken)args![0]!);
            case "ProduceAsync":
                // 首次打开时可能有多个公开调用等待探测，其后可并行到达插件。保护基类的消息列表。
                lock (Messages)
                {
                    var result = base.Invoke(targetMethod, args);
                    return Send ?? result;
                }
            default:
                return base.Invoke(targetMethod, args);
        }
    }
}
