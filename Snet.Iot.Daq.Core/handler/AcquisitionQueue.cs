using Snet.Iot.Daq.Core.monitoring;
using Snet.Model.data;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 单次订阅的接纳边界。容量覆盖已入队、正在解包和等待最后一个目标回执的批次，
/// 避免只限制入口通道却把积压转移到发送任务。达到预算时异步等待，不丢弃旧批次。
/// </summary>
/// <param name="settings">所属设备的配置同步器，重启前后沿用同一个批次门。</param>
public sealed class AcquisitionQueue(DeviceSettingsSync settings)
{
    /// <summary>小批次按次数限流，大批次按原始点数限流。超大单批允许独占，不能等待自身释放容量。</summary>
    private const int MaxBatches = 64, MaxPoints = 16384;

    /// <summary>按每个原始点约 1 KiB 对跨设备积压做软限制，实际序列化长度由每条发送通路另计。</summary>
    private const int SharedPoints = 131072;

    /// <summary>全局点数与设备计数一起变更。锁内不调用插件、不发送通知、不等待任务。</summary>
    private static readonly Lock Gate = new();
    private static long _allPoints;

    /// <summary>只有受全局点位额度限制时才使用。其他设备释放点位时也必须唤醒等待者。</summary>
    private static TaskCompletionSource? _sharedSpace;
    private int _batches;
    private long _points;

    /// <summary>本机仍有未完成批次时才可能等待。全局拥塞仍给每台空闲设备保留首批，防止故障扩散。</summary>
    private TaskCompletionSource? _space;

    /// <summary>当前订阅的阶段耗时和积压计数，停止后仍可查询，重启时使用新的统计窗口。</summary>
    public AcquisitionMetrics Metrics { get; } = new();

    /// <summary>两端共用相同的等待模式，禁止同步回调到采集线程执行解包和发送。</summary>
    public static Channel<EventDataResult> CreateChannel() => Channel.CreateBounded<EventDataResult>(MaxBatches);

    /// <summary>按驱动的实际返回形态计算原始点位数，列表中的表仍共享一个配置版本。</summary>
    private static int CountPoints(object? data)
    {
        if (data is ConcurrentDictionary<string, AddressValue> map) return map.Count;
        if (data is not List<ConcurrentDictionary<string, AddressValue>> tables) return 0;
        long count = 0;
        foreach (var table in tables) count += table?.Count ?? 0;
        return (int)Math.Min(int.MaxValue, count);
    }

    /// <summary>为通道和目标共用的在途工作预留容量。只在拥塞期间建立等待信号。</summary>
    private async ValueTask ReserveAsync(int points, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task wait;
            lock (Gate)
            {
                if (_batches == 0 || (_batches < MaxBatches && _points + points <= MaxPoints &&
                    _allPoints + points <= SharedPoints))
                {
                    _batches++;
                    _points += points;
                    _allPoints += points;
                    return;
                }
                wait = _batches >= MaxBatches || _points + points > MaxPoints
                    ? (_space ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task
                    : (_sharedSpace ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }

    /// <summary>释放当前设备额度，等待者被唤醒后重新判断点位预算，避免并发写入时超额。</summary>
    private void Release(int points)
    {
        TaskCompletionSource? space, shared;
        lock (Gate)
        {
            _batches--;
            _points -= points;
            _allPoints -= points;
            space = _space;
            _space = null;
            shared = _sharedSpace;
            _sharedSpace = null;
        }
        space?.TrySetResult();
        shared?.TrySetResult();
    }

    /// <summary>接纳成功后持有当前配置，直到所有目标完成；等待接纳期间停采则仅退回已取得的资源。</summary>
    private async ValueTask<AcquisitionBatch> AcceptAsync(EventDataResult data, CancellationToken token)
    {
        var received = Stopwatch.GetTimestamp();
        var points = CountPoints(data.ResultData);
        var reserved = false;
        try
        {
            await ReserveAsync(points, token).ConfigureAwait(false);
            reserved = true;
            await settings.AdmitAsync(token).ConfigureAwait(false);
        }
        catch
        {
            if (reserved) Release(points);
            Metrics.Finished(received, 0, 0, 0, Stopwatch.GetTimestamp(), points, !token.IsCancellationRequested, token.IsCancellationRequested);
            throw;
        }
        return new AcquisitionBatch(this, data, received, points, token);
    }

    /// <summary>在写入通道前登记配置版本。写入失败由生产者收尾，成功后所有权转交读端。</summary>
    public async ValueTask WriteAsync(ChannelWriter<EventDataResult> writer, EventDataResult data, CancellationToken token)
    {
        var batch = await AcceptAsync(data, token).ConfigureAwait(false);
        try { await writer.WriteAsync(batch, token).ConfigureAwait(false); }
        catch
        {
            batch.Cancel();
            throw;
        }
    }

    /// <summary>领取批次。外部直接写入通道的原始事件在首次读取时完成登记，调用方需释放消费引用。</summary>
    public async ValueTask<AcquisitionBatch> StartAsync(EventDataResult data, CancellationToken token)
    {
        var batch = data as AcquisitionBatch ?? await AcceptAsync(data, token).ConfigureAwait(false);
        batch.Started = Stopwatch.GetTimestamp();
        return batch;
    }

    /// <summary>写端关闭且消费者退出后，归还停留在队列中的配置引用和点位预算。</summary>
    public static void CancelPending(ChannelReader<EventDataResult>? reader)
    {
        if (reader is null) return;
        while (reader.TryRead(out var pending)) (pending as AcquisitionBatch)?.Cancel();
    }

    /// <summary>最后一个使用者归还配置和接纳额度。此时消息与连接均不再被该批次访问。</summary>
    internal void Finish(int points)
    {
        settings.CompleteBatch();
        Release(points);
    }
}
