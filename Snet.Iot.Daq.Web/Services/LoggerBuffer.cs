using Snet.Iot.Daq.Core.notifications;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 日志缓冲：环形缓冲（快照）+ 事件推送（供控制台实时显示）
/// </summary>
public class LoggerBuffer
{
    private const int MaxLines = 2000;
    /// <summary>显示行最大长度，避免异常消息或设备数据使有限行数的缓冲占用过大内存。</summary>
    private const int MaxLineLength = 16384;
    /// <summary>编辑区按整条消息保留最近约一万字符，单条较长的消息仍完整呈现。</summary>
    internal const int ConsoleCapacity = 10000;
    /// <summary>按写入序号环形覆盖，读取增量无需遍历旧记录。时间只在写入时采集一次。</summary>
    private readonly (DateTime Time, string Text, string? English)[] _lines = new (DateTime, string, string?)[MaxLines];
    private int _count;
    private long _version;
    private readonly object _lock = new();

    /// <summary>缓冲内容发生变化时触发。</summary>
    public event Action? Changed;

    #region 缓冲操作
    /// <summary>追加一行日志，并在超过容量时丢弃最早的内容。</summary>
    /// <param name="line">要追加的完整日志行。</param>
    public void Push(string line) => Append(line, null);

    /// <summary>采集和转发事件优先使用驱动报告的时间，其他设备操作使用写入时间。</summary>
    internal void PushDevice(string line, DateTime? time) => Append(line, null, time);

    /// <summary>按资源键追加低频宿主事件，切换语言时历史记录和新记录使用同一套翻译。</summary>
    /// <param name="key">中文资源名，也作为缺失翻译时的默认文字。</param>
    /// <param name="prefix">不随语言变化的级别和协议前缀。</param>
    /// <param name="argument">可选的单个格式化参数，驱动正文不通过此入口。</param>
    internal void PushLocalized(string key, string prefix = "", object? argument = null)
    {
        string Format(string format) => prefix + (argument == null ? format : string.Format(format, argument));
        Append(Format(LocalizationService.Translate(key, "zh")), Format(LocalizationService.Translate(key, "en")));
    }

    /// <summary>两种文案同时入队和淘汰，不在持锁期间执行翻译或订阅方回调。</summary>
    private void Append(string line, string? english, DateTime? time = null)
    {
        static string Limit(string text)
        {
            if (text.Length <= MaxLineLength) return text;
            int end = char.IsHighSurrogate(text[MaxLineLength - 1]) ? MaxLineLength - 1 : MaxLineLength;
            return text[..end] + "…";
        }

        var text = Limit(line);
        var translation = english == null ? null : Limit(english);
        lock (_lock)
        {
            _lines[_version++ % MaxLines] = (time ?? DateTime.Now, text, translation);
            if (_count < MaxLines) _count++;
        }
        Changed.Publish();
    }

    /// <summary>获取按写入顺序排列的日志行快照。</summary>
    /// <returns>与内部缓冲区独立的列表。</returns>
    public List<string> Snapshot()
    {
        lock (_lock)
        {
            var result = new List<string>(_count);
            for (long index = _version - _count; index < _version; index++)
                result.Add(_lines[index % MaxLines].Text);
            return result;
        }
    }

    /// <summary>读取当前浏览器尚未显示的消息。清空、切换语言或游标落后于环形缓冲时重建可见窗口。</summary>
    /// <param name="cursor">浏览器已确认的序号，首次加载和切换语言传入 -1。</param>
    /// <param name="language">当前会话语言，不翻译驱动正文。</param>
    /// <param name="latest">本次读取所对应的最新序号。</param>
    /// <param name="reset">浏览器是否需要丢弃已有内容。</param>
    internal List<string> ReadConsoleAfter(long cursor, string language, out long latest, out bool reset)
    {
        lock (_lock)
        {
            latest = _version;
            long oldest = latest - _count;
            reset = cursor < oldest || cursor > latest;
            if (cursor == latest) return [];

            var messages = new List<string>();
            int length = 0;
            // 从最新消息向前取，慢连接恢复也只发送当前窗口，避免补传已经不可见的历史。
            for (long index = latest - 1; index >= (reset ? oldest : cursor); index--)
            {
                var entry = _lines[index % MaxLines];
                string body = language == "en" ? entry.English ?? entry.Text : entry.Text;
                string message = FormatEntry(entry.Time, body);
                length += message.Length;
                if (length > ConsoleCapacity && messages.Count != 0)
                {
                    reset = true;
                    break;
                }
                messages.Add(message);
            }
            messages.Reverse();
            return messages;
        }
    }

    /// <summary>只解析宿主写入的行首级别，不根据驱动正文或 JSON 中的 Error 字段猜测状态。</summary>
    private static string FormatEntry(DateTime time, string text)
    {
        if (text.StartsWith("[Error] ", StringComparison.Ordinal))
            return ConsoleLogFormatter.Format(time, text[8..], "Error");
        if (text.StartsWith("[Warn] ", StringComparison.Ordinal))
            return ConsoleLogFormatter.Format(time, text[7..], "Warn");
        if (text.StartsWith("[Warning] ", StringComparison.Ordinal))
            return ConsoleLogFormatter.Format(time, text[10..], "Warn");
        return ConsoleLogFormatter.Format(time, text.StartsWith("[Info] ", StringComparison.Ordinal) ? text[7..] : text);
    }

    /// <summary>清空全部缓冲日志并通知订阅者。</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_lines);
            _count = 0;
            // 留出一个不对应消息的序号，清空后即使立即有新消息，旧游标也必然失效。
            _version++;
        }
        Changed.Publish();
    }
    #endregion
}
