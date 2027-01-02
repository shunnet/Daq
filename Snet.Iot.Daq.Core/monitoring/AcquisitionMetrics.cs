using System.Buffers;
using System.Diagnostics;

namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>
/// 每台设备一次采集运行的轻量统计。接纳和完成可以发生在不同线程，使用同一把短锁更新成对计数。
/// 采集线程只记录单调时钟差值，不排序、不保留采样对象，也不主动触发 GC。
/// </summary>
public sealed class AcquisitionMetrics
{
    /// <summary>接纳按接收次序、完成按结束次序分别覆盖最近的批次，避免长时间运行导致历史记录无限增长。</summary>
    public const int WindowCapacity = 256;

    /// <summary>接纳等待、队列等待、分发、目标收尾、端到端，各占一个连续窗口。</summary>
    private const int StorageLength = WindowCapacity * 5;

    /// <summary>只保护计数、时钟基线和窗口复制；排序在锁外执行，避免阻塞高频接纳和并发完成。</summary>
    private readonly Lock _sync = new();

    /// <summary>每个窗口保存 Stopwatch 原始刻度差，负一表示未进入该阶段。首次有数据时才分配。</summary>
    private long[]? _samples;

    /// <summary>读取快照时更新的进程级 GC 暂停基线。每台设备分别计算增量，不能按设备相加。</summary>
    private TimeSpan _lastPause = GC.GetTotalPauseDuration();

    /// <summary>累计接纳的批次及点位，用批次序号定位接纳等待时间的写入位置。</summary>
    private long _acceptedBatches, _acceptedPoints;

    /// <summary>累计结束的批次及点位，包括未完成正常投递的失败或取消批次。</summary>
    private long _finishedBatches, _finishedPoints;

    /// <summary>已接纳而未结束的批次及点位。入队前取消的事件不能扣减其他已接纳的批次。</summary>
    private long _pendingBatches, _pendingPoints;

    /// <summary>两个维度各自的积压峰值，读取快照时不复位。</summary>
    private long _peakPendingBatches, _peakPendingPoints;

    /// <summary>独立累计失败和取消，避免部分目标已失败的批次在停采时掩盖原有错误。</summary>
    private long _failedBatches, _cancelledBatches;

    /// <summary>在批次交给消费者前记录接纳。即使消费者阻塞，也能立刻看到积压和接纳等待。</summary>
    /// <param name="received">收到设备事件时的 Stopwatch 时间戳。</param>
    /// <param name="admitted">完成接纳时的同源时间戳。</param>
    /// <param name="points">当前批次的点位数，不按绑定目标个数放大。</param>
    internal void Accepted(long received, long admitted, int points)
    {
        lock (_sync)
        {
            _samples ??= new long[StorageLength];
            _samples[(int)(_acceptedBatches % WindowCapacity)] = Elapsed(received, admitted);
            _acceptedBatches++;
            _acceptedPoints += points;
            _pendingBatches++;
            _pendingPoints += points;
            _peakPendingBatches = Math.Max(_peakPendingBatches, _pendingBatches);
            _peakPendingPoints = Math.Max(_peakPendingPoints, _pendingPoints);
        }
    }

    /// <summary>批次的所有目标均已退出时只记录一次。保留取消前已经完成的阶段，不将未开始的阶段记作零耗时。</summary>
    /// <param name="received">收到驱动事件的 Stopwatch 时间戳。</param>
    /// <param name="admitted">接纳时间戳。接纳前已取消时为零，此时没有对应的 Accepted 调用。</param>
    /// <param name="started">首次开始消费的时间戳，未开始为零。</param>
    /// <param name="dispatched">完成分发的时间戳，未完成分发为零。</param>
    /// <param name="finished">所有在途工作退出的时间戳。</param>
    /// <param name="points">与本次接纳对应的点位数。</param>
    /// <param name="failed">当前批次是否发生错误。</param>
    /// <param name="cancelled">当前批次是否因停采等原因取消。</param>
    internal void Finished(long received, long admitted, long started, long dispatched, long finished,
        int points, bool failed, bool cancelled)
    {
        lock (_sync)
        {
            _samples ??= new long[StorageLength];
            var index = (int)(_finishedBatches % WindowCapacity);
            _samples[WindowCapacity + index] = Elapsed(admitted, started);
            _samples[2 * WindowCapacity + index] = Elapsed(started, dispatched);
            _samples[3 * WindowCapacity + index] = Elapsed(dispatched, finished);
            _samples[4 * WindowCapacity + index] = Elapsed(received, finished);
            _finishedBatches++;
            _finishedPoints += points;
            if (admitted != 0)
            {
                _pendingBatches--;
                _pendingPoints -= points;
            }
            if (failed) _failedBatches++;
            if (cancelled) _cancelledBatches++;
        }
    }

    /// <summary>缺失或倒序的时间戳不参与统计，起止相等的有效样本保留。</summary>
    private static long Elapsed(long start, long end) => start > 0 && end >= start ? end - start : -1;

    /// <summary>获取一致的计数及近期耗时分布。仅在查询时借用排序空间，完成后立即归还。</summary>
    /// <returns>不引用采集对象或内部缓冲区的独立快照。进程级 GC 暂停增量从上一次查询起算。</returns>
    public AcquisitionMetricsSnapshot Snapshot()
    {
        var buffer = ArrayPool<long>.Shared.Rent(StorageLength);
        try
        {
            AcquisitionMetricsSnapshot result;
            lock (_sync)
            {
                var pause = GC.GetTotalPauseDuration();
                result = new()
                {
                    AcceptedBatches = _acceptedBatches, AcceptedPoints = _acceptedPoints,
                    FinishedBatches = _finishedBatches, FinishedPoints = _finishedPoints,
                    PendingBatches = _pendingBatches, PendingPoints = _pendingPoints,
                    PeakPendingBatches = _peakPendingBatches, PeakPendingPoints = _peakPendingPoints,
                    FailedBatches = _failedBatches, CancelledBatches = _cancelledBatches,
                    GcPauseDeltaMs = (pause - _lastPause).TotalMilliseconds,
                    AdmissionSamples = (int)Math.Min(_acceptedBatches, WindowCapacity),
                    FinishedSamples = (int)Math.Min(_finishedBatches, WindowCapacity)
                };
                _lastPause = pause;
                if (_samples is null) return result;
                _samples.CopyTo(buffer, 0);
            }

            var admission = Percentiles(buffer.AsSpan(0, result.AdmissionSamples));
            var queue = Percentiles(buffer.AsSpan(WindowCapacity, result.FinishedSamples));
            var dispatch = Percentiles(buffer.AsSpan(2 * WindowCapacity, result.FinishedSamples));
            var completion = Percentiles(buffer.AsSpan(3 * WindowCapacity, result.FinishedSamples));
            var endToEnd = Percentiles(buffer.AsSpan(4 * WindowCapacity, result.FinishedSamples));
            return result with
            {
                AdmissionP95Ms = admission.P95, AdmissionP99Ms = admission.P99,
                QueueP95Ms = queue.P95, QueueP99Ms = queue.P99,
                DispatchP95Ms = dispatch.P95, DispatchP99Ms = dispatch.P99,
                CompletionP95Ms = completion.P95, CompletionP99Ms = completion.P99,
                EndToEndP95Ms = endToEnd.P95, EndToEndP99Ms = endToEnd.P99
            };
        }
        finally { ArrayPool<long>.Shared.Return(buffer); }
    }

    /// <summary>剔除缺失阶段，按最近秩法取升序样本中第 ceil(n × p) 项。仅最终两个刻度值转换成毫秒。</summary>
    private static (double? P95, double? P99) Percentiles(Span<long> samples)
    {
        int count = 0;
        foreach (var value in samples)
            if (value >= 0) samples[count++] = value;
        if (count == 0) return (null, null);
        samples[..count].Sort();
        return (samples[(95 * count + 99) / 100 - 1] * 1000d / Stopwatch.Frequency,
                samples[(99 * count + 99) / 100 - 1] * 1000d / Stopwatch.Frequency);
    }
}
