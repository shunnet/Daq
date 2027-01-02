using Snet.Model.data;
using System.Diagnostics;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 采集事件的会话凭据。消费者与每个在途发送块各持有一份引用，最后退出的一方完成统计并允许热更新。
/// 仅复制事件外层；目标只接收序列化后的不可变消息，不持有可变地址值。
/// </summary>
public sealed class AcquisitionBatch : EventDataResult, IDisposable
{
    private readonly AcquisitionQueue _queue;
    private readonly long _received, _admitted;
    /// <summary>接纳时统计的原始点位数，用于估计发送块容量。</summary>
    internal int Points { get; }
    private readonly CancellationToken _token;
    private int _references = 1;
    private volatile bool _failed, _cancelled;

    /// <summary>本次订阅使用的单调时钟起点与已预留的原始点数。</summary>
    internal AcquisitionBatch(AcquisitionQueue queue, EventDataResult data, long received, int points, CancellationToken token)
        : base(data)
    {
        _queue = queue;
        _received = received;
        Points = points;
        _token = token;
        _failed = !data.Status;
        _admitted = Stopwatch.GetTimestamp();
        queue.Metrics.Accepted(received, _admitted, points);
    }

    /// <summary>读端取得批次时刻。未消费直接取消时为零。</summary>
    internal long Started { get; set; }

    /// <summary>最后一条消息分发结束时刻。零表示该批次没有完成分发。</summary>
    internal long Dispatched { get; set; }

    /// <summary>在安排异步发送前保留引用，任务退出时必须对称释放。</summary>
    internal void Retain() => Interlocked.Increment(ref _references);

    /// <summary>记录批次内任一错误。其他目标仍独立完成发送。</summary>
    public void Fail() => _failed = true;

    /// <summary>入口关闭或消费者未读取该批次时结束登记，不计为发送故障。</summary>
    internal void Cancel()
    {
        _cancelled = true;
        Dispose();
    }

    /// <summary>每份引用仅归还一次。完成时间包含最后一条消息的插件回执和宿主通知。</summary>
    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) != 0) return;
        _queue.Metrics.Finished(_received, _admitted, Started, Dispatched, Stopwatch.GetTimestamp(), Points,
            _failed, _cancelled || _token.IsCancellationRequested);
        _queue.Finish(Points);
    }
}
