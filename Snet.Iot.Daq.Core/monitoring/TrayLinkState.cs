namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>从最近一次非空发送结果推断的转发状态。按多个来源合并时的显示优先级升序排列。</summary>
public enum TrayLinkState
{
    /// <summary>来源设备已停采。</summary>
    Stopped,
    /// <summary>设备运行中，尚未收到发送结果。</summary>
    Pending,
    /// <summary>转发路径冲突，宿主已暂停发送。</summary>
    Blocked,
    /// <summary>最近一次发送成功。</summary>
    Online,
    /// <summary>最近一次发送失败，包含连接失败。</summary>
    Failed
}
