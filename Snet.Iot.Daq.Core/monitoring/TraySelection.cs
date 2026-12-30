namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>集中判定采集控制范围。菜单计数、确认清单与设备执行门内使用相同条件。</summary>
public static class TraySelection
{
    /// <summary>同一设备有多路转发失败时仍只计一次。路径冲突需要修正配置，重连不能解除暂停。</summary>
    public static bool HasIssue(TrayDevice device) => device.Running &&
        (CanExecute(device, TrayOperation.Retry) || device.Blocked);

    /// <summary>检查最新的采样状态，防止把正常、主动停止、仅等待首批数据的设备加入重试队列。</summary>
    /// <param name="device">当前设备及其转发来源。</param>
    /// <param name="operation">计划执行的动作。</param>
    public static bool CanExecute(TrayDevice device, TrayOperation operation) => operation switch
    {
        TrayOperation.Start => !device.Running,
        TrayOperation.Stop => device.Running,
        TrayOperation.Retry => device.Running &&
            (device.State is TrayDeviceState.Fault or TrayDeviceState.Reconnecting or TrayDeviceState.Warning ||
             device.Sources.Any(source => source.State == TrayLinkState.Failed)),
        _ => false
    };
}
