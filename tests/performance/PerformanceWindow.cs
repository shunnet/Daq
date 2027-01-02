using System.Diagnostics;
using System.Runtime;
using System.Text.Json;

namespace Snet.Iot.Daq.Tests;

/// <summary>统计一段连续完整批次，分配及回收按整个测试进程取差值，包含异步消费者与模拟插件。</summary>
internal sealed class PerformanceWindow
{
    private readonly List<double> times = [];
    private readonly long allocated = GC.GetTotalAllocatedBytes(true);
    private readonly int gen0 = GC.CollectionCount(0);
    private readonly int gen1 = GC.CollectionCount(1);
    private readonly int gen2 = GC.CollectionCount(2);
    private readonly TimeSpan pauses = GC.GetTotalPauseDuration();
    private readonly TimeSpan cpu = Environment.CpuUsage.TotalTime;
    private readonly long started = Stopwatch.GetTimestamp();

    /// <summary>仅在批次完成后切换窗口。</summary>
    internal double ElapsedSeconds => Stopwatch.GetElapsedTime(started).TotalSeconds;

    /// <summary>每轮以最晚完成的设备为准，包含慢速目标的等待时间。</summary>
    internal void Record(double milliseconds) => times.Add(milliseconds);

    /// <summary>取样后再排序及序列化，避免统计输出计入下一个窗口。整个过程不强制 GC。</summary>
    internal string Summary(string phase, PerformanceCase config)
    {
        double seconds = ElapsedSeconds;
        long bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        long points = (long)config.Devices * config.PointsPerDevice * times.Count;
        long failed = phase == "failure" ? points : 0;
        using var process = Process.GetCurrentProcess();
        times.Sort();
        double Percentile(double quantile) => times[(int)Math.Ceiling(quantile * times.Count) - 1];
        return JsonSerializer.Serialize(new
        {
            Phase = phase, Batches = times.Count, Seconds = seconds, Points = points,
            Succeeded = points * config.Targets - failed, Failed = failed, AllocatedBytes = bytes,
            Gen0 = GC.CollectionCount(0) - gen0, Gen1 = GC.CollectionCount(1) - gen1, Gen2 = GC.CollectionCount(2) - gen2,
            PauseMs = (GC.GetTotalPauseDuration() - pauses).TotalMilliseconds,
            CpuMs = (Environment.CpuUsage.TotalTime - cpu).TotalMilliseconds,
            P50Ms = Percentile(.5), P95Ms = Percentile(.95), P99Ms = Percentile(.99), MaxMs = times[^1],
            ManagedBytes = GC.GetTotalMemory(false), process.WorkingSet64, process.PeakWorkingSet64, process.PrivateMemorySize64,
            Utc = DateTime.UtcNow, Runtime = Environment.Version.ToString(), Environment.ProcessorCount, GCSettings.IsServerGC
        });
    }
}
