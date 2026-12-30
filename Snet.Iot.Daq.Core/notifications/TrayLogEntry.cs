namespace Snet.Iot.Daq.Core.notifications;

/// <summary>本机窗口使用的一行原始运行日志或可随界面语言重绘的状态记录。</summary>
/// <param name="Time">日志时间。</param>
/// <param name="DeviceId">采集设备或内置服务标识，全局信息为空。</param>
/// <param name="Name">来源显示名。</param>
/// <param name="TargetId">此条消息对应的转发配置标识。</param>
/// <param name="Message">截断后的本地日志正文，状态记录为空。</param>
/// <param name="Notice">可翻译的状态记录，原始日志为空。</param>
/// <param name="IsError">此条记录同时属于异常日志。</param>
public sealed record TrayLogEntry(DateTimeOffset Time, string? DeviceId, string? Name,
    string? TargetId, string? Message, TrayNotice? Notice, bool IsError)
{
    /// <summary>宿主生成的本地化事件词条。驱动原文与业务消息不作为语言键解析。</summary>
    public string? MessageKey { get; init; }

    /// <summary>同时控制文本总量和条数，超长设备名称及标识也计入保留成本。</summary>
    internal long Characters => (long)(DeviceId?.Length ?? 0) + (Name?.Length ?? 0) + (TargetId?.Length ?? 0)
        + (MessageKey?.Length ?? 0) + (Message?.Length ?? 0) + (Notice?.TitleKey.Length ?? 0) + (Notice?.TargetName?.Length ?? 0);
}
