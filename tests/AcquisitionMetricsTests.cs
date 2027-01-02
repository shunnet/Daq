using Snet.Iot.Daq.Core.monitoring;
using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>通过真实接纳和结束入口验证采集统计。不连接设备，不触发系统 GC，也不依赖机器速度。</summary>
public sealed class AcquisitionMetricsTests
{
    /// <summary>一次性绑定生产路径的接纳入口，测量循环中不调用反射。</summary>
    private static readonly Action<AcquisitionMetrics, long, long, int> Accepted =
        typeof(AcquisitionMetrics).GetMethod("Accepted", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<AcquisitionMetrics, long, long, int>>();

    /// <summary>一次性绑定批次完成入口，传入与 Stopwatch 同频的可控时刻。</summary>
    private static readonly Action<AcquisitionMetrics, long, long, long, long, long, int, bool, bool> Finished =
        typeof(AcquisitionMetrics).GetMethod("Finished", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<AcquisitionMetrics, long, long, long, long, long, int, bool, bool>>();

    /// <summary>五段耗时使用互不相同的比例。倒序输入核对最近秩、毫秒换算与端到端独立计算。</summary>
    [Fact]
    public void PercentilesUseTheActualStageBoundariesAndMonotonicClock()
    {
        var before = GC.GetTotalPauseDuration();
        var metrics = new AcquisitionMetrics();
        var empty = metrics.Snapshot();
        Assert.Null(empty.AdmissionP95Ms);
        Assert.Null(empty.EndToEndP99Ms);
        const int count = 100;
        for (int i = count; i >= 1; --i)
        {
            var unit = Stopwatch.Frequency * i;
            Accepted(metrics, 1, 1 + unit, 4);
            Finished(metrics, 1, 1 + unit, 1 + unit * 3, 1 + unit * 6, 1 + unit * 10, 4, false, false);
        }

        var result = metrics.Snapshot();
        Assert.Equal(count, result.AdmissionSamples);
        Assert.Equal(count, result.FinishedSamples);
        Assert.Equal(95000d, result.AdmissionP95Ms);
        Assert.Equal(99000d, result.AdmissionP99Ms);
        Assert.Equal(190000d, result.QueueP95Ms);
        Assert.Equal(198000d, result.QueueP99Ms);
        Assert.Equal(285000d, result.DispatchP95Ms);
        Assert.Equal(297000d, result.DispatchP99Ms);
        Assert.Equal(380000d, result.CompletionP95Ms);
        Assert.Equal(396000d, result.CompletionP99Ms);
        Assert.Equal(950000d, result.EndToEndP95Ms);
        Assert.Equal(990000d, result.EndToEndP99Ms);
        Assert.Equal(400, result.FinishedPoints);
        Assert.Equal(0, result.PendingPoints);
        var again = metrics.Snapshot();
        Assert.Equal(result.EndToEndP99Ms, again.EndToEndP99Ms);
        Assert.True(empty.GcPauseDeltaMs >= 0 && result.GcPauseDeltaMs >= 0 && again.GcPauseDeltaMs >= 0);
        // 查询区间完全包含于进程级计时区间；不要求运行期间一定发生 GC。
        var observed = empty.GcPauseDeltaMs + result.GcPauseDeltaMs + again.GcPauseDeltaMs;
        Assert.InRange(observed, 0, (GC.GetTotalPauseDuration() - before).TotalMilliseconds + 0.0001);
    }

    /// <summary>取消前尚未进入的阶段不应拉低分位数；接纳前取消的批次也不能冲销其他批次的积压。</summary>
    [Fact]
    public void MissingStagesAndOutOfOrderCompletionsKeepBacklogAccurate()
    {
        var metrics = new AcquisitionMetrics();
        var second = Stopwatch.Frequency;
        Accepted(metrics, 1, 1, 20);
        Accepted(metrics, 2, 2 + second, 7);
        Finished(metrics, 3, 0, 0, 0, 3 + second, 5, false, true);
        Finished(metrics, 2, 2 + second, 0, 0, 2 + 2 * second, 7, true, true);
        var waiting = metrics.Snapshot();
        Assert.Equal(1, waiting.PendingBatches);
        Assert.Equal(20, waiting.PendingPoints);
        Assert.Equal(2, waiting.PeakPendingBatches);
        Assert.Equal(27, waiting.PeakPendingPoints);
        Assert.Equal(2, waiting.CancelledBatches);
        Assert.Equal(1, waiting.FailedBatches);
        Assert.Null(waiting.QueueP99Ms);
        Assert.Null(waiting.DispatchP95Ms);
        Assert.Null(waiting.CompletionP95Ms);
        Assert.Equal(2000d, waiting.EndToEndP99Ms);

        Finished(metrics, 1, 1, 1, 1 + second, 1 + second, 20, false, false);
        var completed = metrics.Snapshot();
        Assert.Equal(0, completed.PendingBatches);
        Assert.Equal(0, completed.PendingPoints);
        Assert.Equal(27, completed.PeakPendingPoints);
        Assert.Equal(0d, completed.QueueP99Ms);
        Assert.Equal(1000d, completed.DispatchP95Ms);
        Assert.Equal(0d, completed.CompletionP95Ms);
        Assert.Equal(3, completed.FinishedBatches);
        Assert.Equal(2, completed.AcceptedBatches);
    }

    /// <summary>窗口覆盖历史高耗时，计数和峰值仍覆盖整个运行周期。预热后的记录循环不得逐批次分配。</summary>
    [Fact]
    public void RingOverwriteKeepsTotalsAndRequiresNoPerBatchAllocations()
    {
        var metrics = new AcquisitionMetrics();
        const int count = AcquisitionMetrics.WindowCapacity * 8;
        for (int i = 0; i < count; ++i)
        {
            Accepted(metrics, 1, 2, 9);
            Finished(metrics, 1, 2, 3, 4, 5, 9, true, false);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; ++i)
        {
            Accepted(metrics, 1, 1, 3);
            Finished(metrics, 1, 1, 1, 1, 1, 3, false, false);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        var result = metrics.Snapshot();
        Assert.Equal(AcquisitionMetrics.WindowCapacity, result.FinishedSamples);
        Assert.Equal(AcquisitionMetrics.WindowCapacity, result.AdmissionSamples);
        Assert.Equal(2 * count, result.AcceptedBatches);
        Assert.Equal(12 * count, result.AcceptedPoints);
        Assert.Equal(count, result.FailedBatches);
        Assert.Equal(9, result.PeakPendingPoints);
        Assert.Equal(0d, result.AdmissionP99Ms);
        Assert.Equal(0d, result.EndToEndP95Ms);
    }

    /// <summary>多个消费者同时完成与查询。每张快照的累计接纳减累计结束始终等于当前积压。</summary>
    [Fact]
    public async Task ConcurrentCompletionAndQueriesProduceConsistentSnapshots()
    {
        var metrics = new AcquisitionMetrics();
        const int workers = 8, rounds = 128;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Work(int id)
        {
            Accepted(metrics, 1, 2, id);
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            for (int i = 0; i < rounds; ++i)
            {
                if (i > 0) Accepted(metrics, 1, 2, id);
                Finished(metrics, 1, 2, 3, 4, 5, id, i == 0, false);
                if (i % 16 != 0) continue;
                var snapshot = metrics.Snapshot();
                Assert.Equal(snapshot.AcceptedBatches - snapshot.FinishedBatches, snapshot.PendingBatches);
                Assert.Equal(snapshot.AcceptedPoints - snapshot.FinishedPoints, snapshot.PendingPoints);
                Assert.Equal(workers, snapshot.PeakPendingBatches);
            }
        }

        var all = Enumerable.Range(1, workers).Select(Work).ToArray();
        release.SetResult();
        await Task.WhenAll(all);
        var final = metrics.Snapshot();
        Assert.Equal(workers * rounds, final.FinishedBatches);
        Assert.Equal(36 * rounds, final.FinishedPoints);
        Assert.Equal(36, final.PeakPendingPoints);
        Assert.Equal(workers, final.FailedBatches);
        Assert.Equal(0, final.PendingBatches);
        Assert.Equal(0, final.PendingPoints);
    }
}
