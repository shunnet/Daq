namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>采集状态。转发异常独立显示，不改写设备的采集结果。</summary>
public enum TrayDeviceState
{
    /// <summary>未运行或已停采。</summary>
    Stopped,
    /// <summary>已启动，尚未收到有效的点位质量信息。</summary>
    NoData,
    /// <summary>已采样点均正常。</summary>
    Running,
    /// <summary>插件正在重建采集连接。</summary>
    Reconnecting,
    /// <summary>插件报告异常或已采样点全部失效。</summary>
    Fault,
    /// <summary>部分已采样点失效。</summary>
    Warning
}
