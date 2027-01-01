using System.Diagnostics;
using System.Runtime.Versioning;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 系统 GPU 采样。Windows 以最繁忙的物理引擎为准，Linux 取驱动上报的最高显卡负载。
/// 由监控循环单线程调用，任意时刻最多一个读取任务。驱动初始化或权限检查耗时不会阻塞 CPU 和内存采样。
/// </summary>
internal sealed class GpuUsageSampler : IDisposable
{
    /// <summary>同一轮 GPU 读取结果可供多个高频采样帧复用；驱动卡住时停止展示过期结果。</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Expiration = TimeSpan.FromSeconds(3);

    /// <summary>仅在受支持的平台上创建读取器。Windows 计数器与基线由其独立闭包持有，跨平台循环只处理百分比。</summary>
    private Func<double?>? _read = OperatingSystem.IsWindows() ? CreateWindowsReader()
        : OperatingSystem.IsLinux() ? ReadLinux : null;

    /// <summary>唯一后台读取任务，只在完成后读取结果，不并行访问 Windows 差分基线。</summary>
    private Task<double?>? _pending;
    private long _started;
    private long _received;
    private double? _latest;

    /// <summary>获取最新已完成的测量值。首次读取、驱动不支持或数据过期时返回 null，空闲时返回真实零值。</summary>
    public double? Latest()
    {
        var read = _read;
        if (read is null) return null;
        long now = Stopwatch.GetTimestamp();
        if (_pending is { IsCompletedSuccessfully: true } completed && _received != _started)
        {
            _latest = completed.Result;
            _received = _started;
        }
        if (_pending is null || (_received == _started && Stopwatch.GetElapsedTime(_started, now) >= Interval))
        {
            // 工作项只持有平台读取器，驱动响应迟缓时不会阻塞采样或在释放后写回旧实例。
            _started = now;
            _pending = Task.Run(() => ReadSafely(read));
        }
        return _latest.HasValue && Stopwatch.GetElapsedTime(_received, now) <= Expiration ? _latest : null;
    }

    /// <summary>驱动重启、系统目录临时不可访问或权限不足时，单独将 GPU 标记为缺测。</summary>
    private static double? ReadSafely(Func<double?> read)
    {
        try { return read(); }
        catch (Exception) { return null; }
    }

    /// <summary>仅在 Windows 下构造差分读取器。读取失败时丢弃旧基线，避免跨越不可用的时间段计算使用率。</summary>
    [SupportedOSPlatform("windows")]
    private static Func<double?> CreateWindowsReader()
    {
        InstanceDataCollection? previous = null;
        return () =>
        {
            var baseline = previous;
            previous = null;
            var current = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
            double? usage = ReadWindows(baseline, current);
            previous = current;
            return usage;
        };
    }

    /// <summary>
    /// 一次读取 GPU Engine 的全部实例，按完整实例名匹配两次有效样本。
    /// 同一物理引擎的多个进程用量相加，不同显卡、引擎并行工作，故只取引擎峰值而不累加。
    /// 新出现的进程、驱动重置后的计数器尚无差分基线，不能作为 0% 显示。
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static double? ReadWindows(InstanceDataCollection? previous, InstanceDataCollection? current)
    {
        if (current is null || previous is null) return null;
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        double? peak = null;
        foreach (InstanceData instance in current.Values)
        {
            string name = instance.InstanceName;
            if (previous[name] is not { } prior) continue;
            var before = prior.Sample;
            var after = instance.Sample;
            if (after.RawValue < before.RawValue || after.TimeStamp100nSec <= before.TimeStamp100nSec) continue;
            double usage = CounterSample.Calculate(before, after);
            if (AddEngineUsage(totals, name, usage) is double busy && (peak is null || busy > peak)) peak = busy;
        }
        return peak;
    }

    /// <summary>排除进程 ID 与引擎类型尾部的重复实例编号，保留适配器、物理设备及引擎编号。</summary>
    /// <returns>该物理引擎的累计使用率；忽略不可识别的实例及无效读数。</returns>
    private static double? AddEngineUsage(Dictionary<string, double> totals, string name, double usage)
    {
        if (!double.IsFinite(usage) || usage < 0) return null;
        int adapter = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
        int engineType = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (adapter < 0 || engineType <= adapter) return null;
        // GPU Engine 可能有数百个进程实例。用范围查询字典，仅出现新物理引擎时才为键分配字符串。
        var engines = totals.GetAlternateLookup<ReadOnlySpan<char>>();
        var key = name.AsSpan(adapter, engineType - adapter);
        engines.TryGetValue(key, out double previous);
        double busy = Math.Min(100, previous + usage);
        engines[key] = busy;
        return busy;
    }

    /// <summary>仅访问 DRM 显卡节点，跳过显示输出接口。未提供 gpu_busy_percent 的驱动不需要额外命令或权限。</summary>
    private static double? ReadLinux()
    {
        const string root = "/sys/class/drm";
        if (!Directory.Exists(root)) return null;
        double? peak = null;
        foreach (string card in Directory.EnumerateDirectories(root, "card*"))
        {
            if (!uint.TryParse(Path.GetFileName(card).AsSpan(4), out _)) continue;
            string path = Path.Combine(card, "device", "gpu_busy_percent");
            try
            {
                if (File.Exists(path) && uint.TryParse(File.ReadAllText(path).Trim(), out uint busy)
                    && busy <= 100 && (peak is null || busy > peak)) peak = busy;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 独立显卡可能处于休眠或已热拔出，不影响其他显卡的读取。
            }
        }
        return peak;
    }

    /// <summary>
    /// 停止调度后释放托管快照。本类不持有原生计数器，仍在执行的系统调用结束时由其任务释放最后一个引用。
    /// </summary>
    public void Dispose()
    {
        _read = null;
        _pending = null;
        _latest = null;
    }
}
