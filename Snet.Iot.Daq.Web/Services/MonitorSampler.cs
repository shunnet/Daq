using Snet.Iot.Daq.Core.monitoring;
using System.Runtime.InteropServices;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 统一读取本机 CPU、物理内存与 GPU 负载。Windows 采用系统时间和物理内存快照，Linux 采用 procfs。
/// GPU 在独立工作项中限频读取，不影响高频采样。某项尚未就绪或平台未提供时仅该项为 null。
/// </summary>
public sealed class MonitorSampler : IAsyncDisposable
{
    #region 字段与事件
    private readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(MonitorChart.IntervalMilliseconds));

    /// <summary>所有控制台会话共用一份历史，浏览器按各自的游标读取，不为每个连接重复采样。</summary>
    internal MonitorHistory History { get; } = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly GpuUsageSampler _gpu = new();
    private Task? _loop;
    /// <summary>上一次成功读取的系统累计时间。首帧和系统计数器重置时重新建立差分基线。</summary>
    private (long Total, long Idle)? _previousCpu;
    private int _disposed;
    /// <summary>只保护启动与释放任务发布；等待循环结束在锁外进行。</summary>
    private readonly object _lifecycleGate = new();
    private Task? _disposeTask;

    /// <summary>按原有的一秒节拍通知服务状态、日志和其他订阅者，图表采样不触发设备墙重绘。</summary>
    public event Action<MonitorSample>? Sample;

    /// <summary>系统资源使用情况的不可变采样快照。</summary>
    public sealed record MonitorSample
    {
        /// <summary>为原有调用方保留三参数采样构造方法，缺少 GPU 测量值时不伪造零值。</summary>
        public MonitorSample(double cpu, double ramPercent, double totalRamMb)
            : this(cpu, ramPercent, totalRamMb, null, DateTimeOffset.Now) { }

        /// <summary>创建同一时刻的系统资源快照，区分尚未采集和真实空闲。</summary>
        /// <param name="cpu">CPU 总使用率百分比。</param>
        /// <param name="ramPercent">物理内存使用率百分比。</param>
        /// <param name="totalRamMb">物理内存总量，单位 MB。</param>
        /// <param name="gpu">最繁忙 GPU 引擎或显卡的使用率百分比。</param>
        /// <param name="timestamp">采样时刻，保留本地时区偏移。</param>
        public MonitorSample(double? cpu, double? ramPercent, double totalRamMb, double? gpu, DateTimeOffset timestamp)
        {
            CpuUsage = Percentage(cpu);
            RamUsage = Percentage(ramPercent);
            TotalRamMb = totalRamMb;
            Gpu = Percentage(gpu);
            Timestamp = timestamp;
        }

        /// <summary>获取 CPU 总使用率；无数据时保留旧接口的零值约定。</summary>
        public double Cpu => CpuUsage ?? 0;
        /// <summary>获取物理内存使用率；无数据时保留旧接口的零值约定。</summary>
        public double RamPercent => RamUsage ?? 0;
        /// <summary>获取物理内存总量，单位 MB。</summary>
        public double TotalRamMb { get; }
        /// <summary>CPU 使用率百分比。首帧没有差分基线时为空。</summary>
        public double? CpuUsage { get; }
        /// <summary>物理内存使用率百分比。读取失败时为空。</summary>
        public double? RamUsage { get; }
        /// <summary>GPU 使用率百分比。没有支持的驱动计数器时为空。</summary>
        public double? Gpu { get; }
        /// <summary>本次采样时间；曲线以该时间定位，避免按刷新次数推算时间。</summary>
        public DateTimeOffset Timestamp { get; }

        /// <summary>屏蔽无效浮点数，限制采样误差，避免图表序列化非有限值。</summary>
        private static double? Percentage(double? value) =>
            value is double number && double.IsFinite(number) ? Math.Clamp(number, 0, 100) : null;
    }
    #endregion

    #region 互操作结构体与 P/Invoke
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    /// <summary>读取系统累计的空闲、内核和用户时间。内核时间已包含空闲时间。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
    #endregion

    #region 启动

    /// <summary>启动与 WPF 同周期的系统指标采样循环；重复调用不会创建额外循环。</summary>
    public void Start()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_loop is not null) return;
            _loop = LoopAsync();
        }
    }

    #endregion

    #region 采样循环
    private async Task LoopAsync()
    {
        try
        {
            int elapsed = 0;
            while (await _timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
            {
                // 订阅者（页面电路）异常不能杀死采样循环，否则监控永久停摆
                try
                {
                    var sample = Capture();
                    History.Add(sample);
                    elapsed += MonitorChart.IntervalMilliseconds;
                    if (elapsed >= 1000)
                    {
                        elapsed -= 1000;
                        Sample.Publish(sample);
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[MonitorSampler] 监控采样异常（循环继续）: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
    }

    #endregion

    #region 指标读取
    /// <summary>读取 CPU 和内存并附加最近一次 GPU 测量。各来源分别降级，不因一项故障丢弃整帧。</summary>
    private MonitorSample Capture()
    {
        var timestamp = DateTimeOffset.Now;
        double? cpu = null;
        (double? Usage, double TotalMb) ram = default;
        try { cpu = ReadCpu(); }
        catch (Exception ex) when (IsUnavailable(ex)) { _previousCpu = null; }
        try { ram = ReadMemory(); }
        catch (Exception ex) when (IsUnavailable(ex)) { }
        return new MonitorSample(cpu, ram.Usage, ram.TotalMb, _gpu.Latest(), timestamp);
    }

    /// <summary>系统文件不可读、权限不足、计数器不可用时仅将当前指标记作缺测，下轮自动重试。</summary>
    private static bool IsUnavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException or OverflowException;

    /// <summary>从累计时间计算两次采样间的系统 CPU 占用率。读取失败、时间倒退或尚无间隔时不显示 0%。</summary>
    private double? ReadCpu()
    {
        (long Total, long Idle)? current = null;
        if (OperatingSystem.IsWindows())
        {
            if (GetSystemTimes(out long idle, out long kernel, out long user))
                current = (checked(kernel + user), idle);
        }
        else if (OperatingSystem.IsLinux())
        {
            current = ParseCpu(File.ReadLines("/proc/stat").FirstOrDefault());
        }
        var previous = _previousCpu;
        _previousCpu = current;
        if (previous is not { } old || current is not { } next) return null;
        long elapsed = next.Total - old.Total;
        long idleDelta = next.Idle - old.Idle;
        if (elapsed <= 0 || idleDelta < 0 || idleDelta > elapsed) return null;
        return (elapsed - idleDelta) * 100d / elapsed;
    }

    /// <summary>解析 Linux CPU 总计。idle 与 iowait 计入空闲，guest 和 guest_nice 已包含在 user 和 nice 中。</summary>
    private static (long Total, long Idle)? ParseCpu(string? line)
    {
        if (line is null || !line.StartsWith("cpu ", StringComparison.Ordinal)) return null;
        long total = 0, idle = 0;
        int index = 0;
        var data = line.AsSpan(4);
        foreach (var range in data.Split(' '))
        {
            var part = data[range];
            if (part.IsEmpty) continue;
            if (!long.TryParse(part, out var ticks) || ticks < 0 || ticks > long.MaxValue - total) return null;
            total += ticks;
            if (index is 3 or 4) idle += ticks;
            if (++index == 8) break;
        }
        return index >= 4 ? (total, idle) : null;
    }

    /// <summary>从同一份内存快照取得总量和使用率，避免重复调用操作系统或读取两份不一致的数据。</summary>
    private static (double? Usage, double TotalMb) ReadMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0 && ms.ullAvailPhys <= ms.ullTotalPhys)
                return ((ms.ullTotalPhys - ms.ullAvailPhys) * 100d / ms.ullTotalPhys, ms.ullTotalPhys / 1048576d);
        }
        else if (OperatingSystem.IsLinux())
        {
            return ParseMemory(File.ReadLines("/proc/meminfo"));
        }
        return default;
    }

    /// <summary>缺失 MemAvailable 表示系统未提供占用率，不能当作可用内存为零。找到两个指标后立即结束枚举。</summary>
    private static (double? Usage, double TotalMb) ParseMemory(IEnumerable<string> lines)
    {
        ulong? total = null, available = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = ParseKb(line.AsSpan(9));
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = ParseKb(line.AsSpan(13));
            if (total.HasValue && available.HasValue) break;
        }
        if (total is not > 0) return default;
        double? usage = available is ulong free && free <= total.Value ? (total.Value - free) * 100d / total.Value : null;
        return (usage, total.Value / 1024d);
    }

    /// <summary>只接受内核按 kB 返回的非负整数字段。</summary>
    private static ulong? ParseKb(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        return value.EndsWith("kB", StringComparison.Ordinal) && ulong.TryParse(value[..^2].Trim(), out var kb) ? kb : null;
    }

    #endregion

    #region 释放
    /// <summary>取消采样循环，等待其退出后释放计时器和 GPU 快照。</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            if (_disposeTask is not null) return new(_disposeTask);
            Volatile.Write(ref _disposed, 1);
            return new(_disposeTask = DisposeCoreAsync());
        }
    }

    /// <summary>锁外取消并等待唯一采样循环，失败时也释放计时器、GPU 快照和取消源。</summary>
    private async Task DisposeCoreAsync()
    {
        await Task.Yield();
        try
        {
            _cts.Cancel();
            if (_loop is not null) await _loop.ConfigureAwait(false);
        }
        finally
        {
            _timer.Dispose();
            _gpu.Dispose();
            _cts.Dispose();
            GC.SuppressFinalize(this);
        }
    }
    #endregion
}
