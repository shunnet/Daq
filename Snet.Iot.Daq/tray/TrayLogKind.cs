namespace Snet.Iot.Daq.tray;

/// <summary>控制台、告警明细和恢复历史共用同一个非模态窗口。</summary>
public enum TrayLogKind
{
    /// <summary>实时运行日志。</summary>
    Live,
    /// <summary>异常日志。</summary>
    Fault,
    /// <summary>已恢复的异常及其持续时间。</summary>
    Recovery
}
