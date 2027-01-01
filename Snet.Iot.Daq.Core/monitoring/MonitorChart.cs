namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>控制台资源监控图的公共参数。WPF 与 Web 使用相同的采样周期、曲线顺序和颜色。</summary>
public static class MonitorChart
{
    /// <summary>系统负载采样周期，单位为毫秒。独立显卡的驱动计数器另行限频。</summary>
    public const int IntervalMilliseconds = 200;

    /// <summary>每条曲线最多保留的采样点数。</summary>
    public const int Capacity = 5000;

    /// <summary>处理器图例资源键。</summary>
    public const string CpuLabel = "处理器";

    /// <summary>显卡图例资源键。</summary>
    public const string GpuLabel = "显卡";

    /// <summary>内存图例资源键。</summary>
    public const string RamLabel = "内存";

    /// <summary>处理器曲线的基础颜色。</summary>
    public const string CpuColor = "#4CAF50";

    /// <summary>显卡曲线的基础颜色。</summary>
    public const string GpuColor = "#F44336";

    /// <summary>物理内存曲线的基础颜色。</summary>
    public const string RamColor = "#2196F3";
}
