namespace Snet.Iot.Daq.Core.notifications;

/// <summary>可供系统通知使用的状态摘要。只含标识、显示名、固定资源键及时间，不传递驱动日志。</summary>
/// <param name="Kind">事件所属的偏好分类。</param>
/// <param name="DeviceId">采集配置标识或内置服务标识。</param>
/// <param name="Name">采集设备或内置服务的显示名。</param>
/// <param name="TitleKey">使用宿主语言呈现的原因或结果。</param>
/// <param name="Time">首次观察到本次异常、恢复或启停的时间。</param>
/// <param name="Recovered">是否由已确认的异常恢复。</param>
/// <param name="Duration">本次恢复之前的异常持续时间。</param>
/// <param name="TargetId">转发配置标识，独立于采集设备标识。</param>
/// <param name="TargetName">转发目标的显示名。</param>
public sealed record TrayNotice(TrayNoticeKind Kind, string DeviceId, string Name, string TitleKey,
    DateTimeOffset Time, bool Recovered = false, TimeSpan? Duration = null, string? TargetId = null,
    string? TargetName = null);
