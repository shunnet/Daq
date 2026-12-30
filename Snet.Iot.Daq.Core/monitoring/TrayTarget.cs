namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>按转发配置标识合并的目标，同时保留所有来源的独立发送结果。</summary>
public sealed record TrayTarget
{
    /// <summary>消息配置标识。</summary>
    public string Id { get; init; } = string.Empty;
    /// <summary>目标显示名。</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>消息插件名称。</summary>
    public string Plugin { get; init; } = string.Empty;
    /// <summary>任意来源失败时优先提示失败，其余按在线、阻断、等待、停止合并。</summary>
    public TrayLinkState State { get; init; }
    /// <summary>当前所有来源的累计成功提交数。</summary>
    public long Sent { get; init; }
    /// <summary>各来源独立计算后合并的成功消息增量。</summary>
    public long Delta { get; init; }
    /// <summary>最近一次发送完成的 Unix 毫秒时间。</summary>
    public long Updated { get; init; }
    /// <summary>当前所有在线来源中最长的连续成功秒数。</summary>
    public long OnlineSeconds { get; init; }
    /// <summary>当前最近一次发送失败的连接数。</summary>
    public int Failed { get; init; }
    /// <summary>当前最近一次发送成功的连接数。</summary>
    public int Online { get; init; }
    /// <summary>至少一路具备可比较的连续样本。</summary>
    public bool HasRate { get; init; }
    /// <summary>各来源按实际采样间隔合计的成功消息数每秒。</summary>
    public double Rate { get; init; }
    /// <summary>所有绑定该目标的来源，包含停采和等待首发的设备。</summary>
    public IReadOnlyList<TraySource> Sources { get; init; } = [];
}
