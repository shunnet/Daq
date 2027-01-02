namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>
/// 一台设备的按需统计快照。计数与峰值覆盖本次运行，耗时按最近的固定窗口计算。
/// 没有有效样本的阶段返回 null，真实零耗时保留为零。各阶段分位数不能直接相加。
/// </summary>
public readonly record struct AcquisitionMetricsSnapshot
{
    /// <summary>已进入当前设备处理流程的批次数。</summary>
    public long AcceptedBatches { get; init; }

    /// <summary>所有已接纳批次中的点位总数，重复采样重复计数。</summary>
    public long AcceptedPoints { get; init; }

    /// <summary>已结束的批次数，包含失败及取消。</summary>
    public long FinishedBatches { get; init; }

    /// <summary>已结束的批次所含点位数，不代表插件的成功投递量。</summary>
    public long FinishedPoints { get; init; }

    /// <summary>已接纳且尚未结束的批次数，包含等待消费和正在转发的批次。</summary>
    public long PendingBatches { get; init; }

    /// <summary>当前积压批次含有的点位总数。</summary>
    public long PendingPoints { get; init; }

    /// <summary>本次运行同时积压的最大批次数。</summary>
    public long PeakPendingBatches { get; init; }

    /// <summary>本次运行同时积压的最大点位数。</summary>
    public long PeakPendingPoints { get; init; }

    /// <summary>报告失败的批次数。一个批次多个目标失败只计一次。</summary>
    public long FailedBatches { get; init; }

    /// <summary>报告取消的批次数。部分失败后又取消的批次可同时计入失败数。</summary>
    public long CancelledBatches { get; init; }

    /// <summary>自上次快照以来的进程级 GC 暂停增量，首次读取从创建本对象起算。不同设备的数值不能累加。</summary>
    public double GcPauseDeltaMs { get; init; }

    /// <summary>当前接纳耗时窗口内的批次数。</summary>
    public int AdmissionSamples { get; init; }

    /// <summary>当前处理耗时窗口内的结束批次数。未开始的阶段不参与对应分位数。</summary>
    public int FinishedSamples { get; init; }

    /// <summary>从接收驱动事件到接纳的第 95 百分位耗时（毫秒）。</summary>
    public double? AdmissionP95Ms { get; init; }

    /// <summary>从接收驱动事件到接纳的第 99 百分位耗时（毫秒）。</summary>
    public double? AdmissionP99Ms { get; init; }

    /// <summary>从接纳到开始处理的第 95 百分位耗时（毫秒）。</summary>
    public double? QueueP95Ms { get; init; }

    /// <summary>从接纳到开始处理的第 99 百分位耗时（毫秒）。</summary>
    public double? QueueP99Ms { get; init; }

    /// <summary>从开始处理到完成分发的第 95 百分位耗时（毫秒）。</summary>
    public double? DispatchP95Ms { get; init; }

    /// <summary>从开始处理到完成分发的第 99 百分位耗时（毫秒）。</summary>
    public double? DispatchP99Ms { get; init; }

    /// <summary>从完成分发到最后一个目标退出的第 95 百分位耗时（毫秒）。</summary>
    public double? CompletionP95Ms { get; init; }

    /// <summary>从完成分发到最后一个目标退出的第 99 百分位耗时（毫秒）。</summary>
    public double? CompletionP99Ms { get; init; }

    /// <summary>从接收驱动事件到整个批次结束的第 95 百分位耗时（毫秒）。</summary>
    public double? EndToEndP95Ms { get; init; }

    /// <summary>从接收驱动事件到整个批次结束的第 99 百分位耗时（毫秒）。</summary>
    public double? EndToEndP99Ms { get; init; }
}
