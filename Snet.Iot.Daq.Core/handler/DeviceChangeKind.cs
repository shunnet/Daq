namespace Snet.Iot.Daq.Core.handler;

/// <summary>按对正在运行设备的影响递增排列。一个批次内同一设备以最高级别处理一次。</summary>
public enum DeviceChangeKind
{
    /// <summary>仅界面属性、更新时间或相同的配置，采集及转发均无需操作。</summary>
    None,
    /// <summary>保留原订阅、计时和采样质量，在当前批次结束后切换转发配置。</summary>
    Forwarding,
    /// <summary>订阅、采集连接、组包或服务注册发生变化，只重启受影响的运行中设备。</summary>
    Acquisition
}
