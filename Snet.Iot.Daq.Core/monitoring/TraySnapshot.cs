namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>一次采样的设备、目标及全局汇总，不保留对任何设备处理器的引用。</summary>
public sealed record TraySnapshot
{
    /// <summary>按控制台原顺序排列的采集设备。</summary>
    public IReadOnlyList<TrayDevice> Devices { get; init; } = [];
    /// <summary>按配置标识去重的消息转发目标。</summary>
    public IReadOnlyList<TrayTarget> Targets { get; init; } = [];
    /// <summary>已启动的采集设备数，含等待首批数据和异常设备。</summary>
    public int Running { get; init; }
    /// <summary>处于告警、故障或重连的采集设备数，同一设备只计一次。</summary>
    public int Faulted { get; init; }
    /// <summary>存在采集或转发问题的运行设备数，含路径冲突，每台只计一次。</summary>
    public int Affected { get; init; }
    /// <summary>可通过重试处理的异常设备数，不含仅因配置冲突暂停转发的设备。</summary>
    public int Retryable { get; init; }
    /// <summary>运行设备中有采集故障、重连、转发失败或转发暂停，单纯点位告警不计入。</summary>
    public bool HasFailure { get; init; }
    /// <summary>有运行设备等待首次采样或转发结果。</summary>
    public bool Waiting { get; init; }
    /// <summary>至少一个来源在线的转发目标数。</summary>
    public int Online { get; init; }
    /// <summary>至少一路转发可以计算成功速率。</summary>
    public bool HasRate { get; init; }
    /// <summary>所有转发连接合计的成功消息数每秒。</summary>
    public double Rate { get; init; }
    /// <summary>全部有效点数占全部已采样点数的百分比，尚未采样时为空。</summary>
    public double? Quality { get; init; }
}
