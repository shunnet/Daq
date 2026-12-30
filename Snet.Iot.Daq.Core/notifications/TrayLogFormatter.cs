using System.Text;

namespace Snet.Iot.Daq.Core.notifications;

/// <summary>托盘与 Web 运行日志共用的显示规则。快照按需翻译，不在跨会话缓冲中缓存语言或界面状态。</summary>
public static class TrayLogFormatter
{
    /// <summary>每次只格式化最近的有限文本，避免大量历史日志阻塞 WPF 或占用 Blazor 传输带宽。</summary>
    private const int DisplayLimit = 128 * 1024;

    /// <summary>从最新记录向前选取完整行，最终按写入顺序返回。</summary>
    /// <param name="entries">按服务、设备或转发目标筛选后的快照。</param>
    /// <param name="translate">当前窗口或电路的资源翻译方法。</param>
    /// <param name="targets">设备日志可选的转发目标名称索引。</param>
    public static List<string> Lines(TrayLogEntry[] entries, Func<string, string> translate,
        IReadOnlyDictionary<string, string>? targets = null)
    {
        var lines = new List<string>();
        int length = 0;
        for (int i = entries.Length - 1; i >= 0; i--)
        {
            var line = Format(entries[i], translate, targets);
            length += line.Length + Environment.NewLine.Length;
            if (length > DisplayLimit) break;
            lines.Add(line);
        }
        lines.Reverse();
        return lines;
    }

    /// <summary>恢复行同时展示异常时间、确认恢复的实际起点及总耗时，跨天不截断小时数。</summary>
    private static string Format(TrayLogEntry entry, Func<string, string> translate, IReadOnlyDictionary<string, string>? targets)
    {
        var line = new StringBuilder();
        if (entry.Notice?.Duration is TimeSpan elapsed)
        {
            line.Append($"{translate("异常时间")} {(entry.Time - elapsed).LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
            line.Append($"{translate("恢复时间")} {entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
            line.Append($"{translate("持续时间")} {(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}  ");
        }
        else
            line.Append($"{entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}  ");
        if (entry.IsError && entry.Notice is null) line.Append('[').Append(translate("异常")).Append("]  ");
        // 控制台的一部分日志已经带完整设备层级，不再二次拼接。
        if (entry.Name is { Length: > 0 } name && entry.TargetId is null &&
            entry.Message?.StartsWith(name, StringComparison.Ordinal) == true)
            return line.Append(entry.Message).ToString();
        if (!string.IsNullOrWhiteSpace(entry.Name)) line.Append(entry.Name);
        if (entry.TargetId is { } id)
            line.Append(" → ").Append(entry.Notice?.TargetName ?? targets?.GetValueOrDefault(id) ?? id);
        if (!string.IsNullOrWhiteSpace(entry.Name) || entry.TargetId is not null) line.Append("  ·  ");
        var key = entry.Notice?.TitleKey ?? entry.MessageKey;
        return line.Append(key == null ? entry.Message : translate(key)).ToString();
    }
}
