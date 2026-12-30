namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>一台设备的轻量采集快照，仅含展示指标，不携带驱动配置与点位值。</summary>
public sealed record TrayDevice
{
    /// <summary>采集配置的稳定标识，与控制台设备键一致。</summary>
    public string Id { get; init; } = string.Empty;
    /// <summary>项目中的设备名称。</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>采集插件名称。</summary>
    public string Plugin { get; init; } = string.Empty;
    /// <summary>从项目根到设备的原始名称序列，名称内的分隔符不产生额外层级。</summary>
    public IReadOnlyList<string> Hierarchy { get; init; } = [];
    /// <summary>本次采样的采集状态。</summary>
    public TrayDeviceState State { get; init; }
    /// <summary>设备已启动，包括尚未上报、重连及异常状态。</summary>
    public bool Running => State != TrayDeviceState.Stopped;
    /// <summary>设备路径冲突，转发已暂停。</summary>
    public bool Blocked { get; init; }
    /// <summary>插件仍处于异常或重连状态，区别于点位质量导致的故障。</summary>
    public bool PluginFailed { get; init; }
    /// <summary>逻辑点总数。</summary>
    public int Points { get; init; }
    /// <summary>本轮运行已上报的不同逻辑点数。</summary>
    public int Sampled { get; init; }
    /// <summary>最新质量正常的逻辑点数，尚未采样时为空。</summary>
    public int? Valid { get; init; }
    /// <summary>已采样点中的有效占比，范围 0 到 100，尚未采样时为空。</summary>
    public double? Quality => Sampled > 0 ? Valid * 100d / Sampled : null;
    /// <summary>宿主记录的采集运行秒数。</summary>
    public int UptimeSeconds { get; init; }
    /// <summary>采集频率，优先采用配置周期，无配置时由批次回调间隔估算，单位 Hz。</summary>
    public double Frequency { get; init; }
    /// <summary>最近一批采集结果的 Unix 毫秒时间，零表示尚未上报。</summary>
    public long Updated { get; init; }
    /// <summary>最近采集异常的 Unix 毫秒时间，无异常时为零。</summary>
    public long LastIncident { get; init; }
    /// <summary>最近采集异常的可翻译分类，保留至停采，不暴露插件原始错误。</summary>
    public string? LastError { get; init; }
    /// <summary>当前设备的独立转发连接，每个绑定目标一条。</summary>
    public IReadOnlyList<TraySource> Sources { get; init; } = [];
    /// <summary>至少一路转发具备可比较的连续样本。</summary>
    public bool HasRate { get; init; }
    /// <summary>当前设备所有转发连接合计的成功消息数每秒。</summary>
    public double Rate { get; init; }
}
