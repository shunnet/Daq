namespace Snet.Iot.Daq.Core.notifications;

/// <summary>可单独控制提醒的运行事件。异常和恢复共用类别，按恢复标志区分。</summary>
public enum TrayNoticeKind
{
    /// <summary>采集插件异常或重连。</summary>
    Connection,
    /// <summary>一台采集设备向一个转发目标的发送状态变化。</summary>
    Forwarding,
    /// <summary>已上报点位的采集质量变化。</summary>
    Point,
    /// <summary>已启用的内置服务异常。</summary>
    Service,
    /// <summary>从停止切换到已启动。</summary>
    Start,
    /// <summary>从已启动切换到停止。</summary>
    Stop
}
