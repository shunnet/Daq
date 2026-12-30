namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>可按设备或批量执行的采集操作。</summary>
public enum TrayOperation
{
    /// <summary>只启动尚未运行的设备。</summary>
    Start,
    /// <summary>仅停止当前运行的设备。</summary>
    Stop,
    /// <summary>仅重建有运行异常的设备连接。</summary>
    Retry
}
