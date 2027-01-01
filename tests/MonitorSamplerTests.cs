using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Web.Services;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>仅使用固定输入验证监控采样的跨平台转换和降级，不依赖测试机硬件、系统语言或 GPU 驱动。</summary>
public sealed class MonitorSamplerTests
{
    /// <summary>已确认序号留在浏览器会话内。新会话可读取完整历史，慢会话只补齐未淘汰的增量。</summary>
    [Fact]
    public async Task MonitorHistoryBoundsAndSeparatesBrowserCursors()
    {
        await using var sampler = new MonitorSampler();
        var history = typeof(MonitorSampler).GetProperty("History", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(sampler)!;
        var add = history.GetType().GetMethod("Add")!.CreateDelegate<Action<MonitorSampler.MonitorSample>>(history);
        var read = history.GetType().GetMethod("ReadAfter")!.CreateDelegate<ReadSamples>(history);
        Assert.Empty(read(0, out long cursor, out _));
        var start = DateTimeOffset.UnixEpoch;
        add(new MonitorSampler.MonitorSample(1.234, 0, 4096, null, start));
        Assert.Equal(new double?[] { 0, 1.23, null, 0 }, read(cursor, out long first, out double memory));
        Assert.Equal(4096, memory);
        Assert.Empty(read(first, out _, out _));

        for (int i = 1; i <= MonitorChart.Capacity + 1; i++)
            add(new MonitorSampler.MonitorSample(30, 60, 8192, 5, start.AddMilliseconds(i * MonitorChart.IntervalMilliseconds)));

        var window = read(0, out long last, out memory);
        Assert.Equal(8192, memory);
        Assert.Equal(4 * MonitorChart.Capacity, window.Length);
        Assert.Equal(2 * MonitorChart.IntervalMilliseconds, window[0]);
        Assert.Equal(window, read(first, out _, out _));
        Assert.Equal(window[^4..], read(last - 1, out _, out _));
        Assert.Equal(new double?[] { 30, 5, 60 }, window[^3..]);
        Assert.Empty(read(last, out _, out _));
    }

    /// <summary>绑定宿主内部历史读取接口，避免仅为测试扩大公开 API。</summary>
    private delegate double?[] ReadSamples(long cursor, out long latest, out double totalRamMb);

    /// <summary>缺测点不能画成真实空闲；旧调用方仍通过非空属性读取 CPU 与内存。</summary>
    [Fact]
    public void MissingValuesAreDistinctFromRealIdle()
    {
        var instant = DateTimeOffset.UtcNow;
        var missing = new MonitorSampler.MonitorSample(null, null, 0, null, instant);
        Assert.Null(missing.CpuUsage);
        Assert.Null(missing.RamUsage);
        Assert.Null(missing.Gpu);
        Assert.Equal(0d, missing.Cpu);
        Assert.Equal(0d, missing.RamPercent);
        Assert.Equal(instant, missing.Timestamp);

        var idle = new MonitorSampler.MonitorSample(0, 0, 4096, 0, instant);
        Assert.Equal(0d, idle.CpuUsage);
        Assert.Equal(0d, idle.RamUsage);
        Assert.Equal(0d, idle.Gpu);
        var legacy = new MonitorSampler.MonitorSample(12, 34, 4096);
        Assert.Equal(12d, legacy.Cpu);
        Assert.Equal(34d, legacy.RamPercent);
        Assert.Equal(4096d, legacy.TotalRamMb);
        Assert.Null(legacy.Gpu);
    }

    /// <summary>单个来源读到非有限值时保留同一帧正常指标，图表不接收 NaN、无穷值或超过 100% 的读数。</summary>
    [Fact]
    public void InvalidSensorDoesNotHideOtherMeasurements()
    {
        var sample = new MonitorSampler.MonitorSample(double.NaN, 42, 2048, double.PositiveInfinity, DateTimeOffset.UtcNow);
        Assert.Null(sample.CpuUsage);
        Assert.Equal(42d, sample.RamUsage);
        Assert.Null(sample.Gpu);
        Assert.Equal(100d, new MonitorSampler.MonitorSample(101, 0, 0).Cpu);
    }

    /// <summary>Linux 总累计包含 iowait，不重复累计 guest。截断和非数字行不产生伪造采样。</summary>
    [Fact]
    public void LinuxCpuExcludesGuestAndInvalidCounters()
    {
        var parse = typeof(MonitorSampler).GetMethod("ParseCpu", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<string?, (long Total, long Idle)?>>();
        Assert.Equal((36L, 9L), parse("cpu  1 2 3 4 5 6 7 8 9 10"));
        Assert.Equal((10L, 4L), parse("cpu 1 2 3 4"));
        Assert.Null(parse("cpu 1 2 3"));
        Assert.Null(parse("cpu 1 2 3 -1"));
        Assert.Null(parse("cpu 1 2 3 invalid"));
        Assert.Null(parse("cpu0 1 2 3 4"));
        Assert.Null(parse(null));
    }

    /// <summary>Linux 内存可用量不存在时返回缺测，零可用量才表示已占满。</summary>
    [Fact]
    public void LinuxMemoryDistinguishesMissingAvailableFromZero()
    {
        var parse = typeof(MonitorSampler).GetMethod("ParseMemory", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<IEnumerable<string>, (double? Usage, double TotalMb)>>();
        var ram = parse(["MemTotal: 4096 kB", "MemAvailable: 1024 kB"]);
        Assert.Equal(4d, ram.TotalMb);
        Assert.Equal(75d, ram.Usage);
        Assert.Null(parse(["MemTotal: 4096 kB"]).Usage);
        Assert.Null(parse(["MemTotal: 4096 kB", "MemAvailable: 8192 kB"]).Usage);
        Assert.Equal(100d, parse(["MemAvailable: 0 kB", "MemTotal: 4096 kB"]).Usage);
    }

    /// <summary>多进程共用一个引擎时相加，不同引擎和不同显卡独立计数。真实的 0% 不应被过滤。</summary>
    [Fact]
    public void WindowsEngineTotalsSeparateAdaptersAndProcessInstances()
    {
        var gpu = typeof(MonitorSampler).Assembly.GetType("Snet.Iot.Daq.Web.Services.GpuUsageSampler", throwOnError: true)!;
        var add = gpu.GetMethod("AddEngineUsage", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<Dictionary<string, double>, string, double, double?>>();
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        Assert.Null(add(totals, "_Total", 100));
        Assert.Equal(0d, add(totals, "pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 0));
        Assert.Equal(27d, add(totals, "pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 27));
        Assert.Equal(72d, add(totals, "pid_3_luid_0x0_0x1_phys_0_eng_0_engtype_3D#2", 45));
        Assert.Equal(22d, add(totals, "pid_3_luid_0x0_0x1_phys_0_eng_1_engtype_Copy", 22));
        Assert.Equal(60d, add(totals, "pid_3_luid_0x0_0x2_phys_0_eng_0_engtype_3D", 60));
        Assert.Equal(100d, add(totals, "pid_4_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 50));
        Assert.Equal(3, totals.Count);
    }
}
