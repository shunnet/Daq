namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>单台采集设备向一个目标转发的独立连接快照。</summary>
public sealed record TraySource
{
    /// <summary>来源设备的采集配置标识。</summary>
    public string DeviceId { get; init; } = string.Empty;
    /// <summary>来源设备名称。</summary>
    public string DeviceName { get; init; } = string.Empty;
    /// <summary>转发配置标识，同名不同配置独立统计。</summary>
    public string TargetId { get; init; } = string.Empty;
    /// <summary>转发配置显示名。</summary>
    public string TargetName { get; init; } = string.Empty;
    /// <summary>消息插件名称。</summary>
    public string Plugin { get; init; } = string.Empty;
    /// <summary>当前连接最近一次发送的状态。</summary>
    public TrayLinkState State { get; init; }
    /// <summary>当前连接累计成功提交给插件的消息数。</summary>
    public long Sent { get; init; }
    /// <summary>相对前次采样的成功消息增量。</summary>
    public long Delta { get; init; }
    /// <summary>最近一次发送完成的 Unix 毫秒时间，未尝试时为零。</summary>
    public long Updated { get; init; }
    /// <summary>从首次连续成功到当前的秒数，失败时归零。</summary>
    public long OnlineSeconds { get; init; }
    /// <summary>有连续且时间间隔为正的计数样本，能区分无数据和零速率。</summary>
    public bool HasRate { get; init; }
    /// <summary>按实际采样间隔计算的成功消息数每秒。</summary>
    public double Rate { get; init; }
    /// <summary>本次运行的标记，仅供采样器识别同一标识下的重启和配置替换。</summary>
    internal object? Session { get; init; }
}
