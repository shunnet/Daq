namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 日志缓冲：环形缓冲（快照）+ 事件推送（供控制台实时显示）
/// </summary>
public class LoggerBuffer
{
    private const int MaxLines = 2000;
    /// <summary>显示行最大长度，避免异常消息或设备数据使有限行数的缓冲占用过大内存。</summary>
    private const int MaxLineLength = 16384;
    /// <summary>有界先进先出队列，满容量时追加日志不搬移其余行。</summary>
    private readonly Queue<(string Text, string? English)> _lines = new();
    private readonly object _lock = new();

    /// <summary>缓冲内容发生变化时触发。</summary>
    public event Action? Changed;

    #region 缓冲操作
    /// <summary>追加一行日志，并在超过容量时丢弃最早的内容。</summary>
    /// <param name="line">要追加的完整日志行。</param>
    public void Push(string line) => Append(line, null);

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
    private void Append(string line, string? english)
    {
        static string Limit(string text) => text.Length > MaxLineLength ? text[..MaxLineLength] + "…" : text;

        lock (_lock)
        {
            _lines.Enqueue((Limit(line), english == null ? null : Limit(english)));
            if (_lines.Count > MaxLines)
                _lines.Dequeue();
        }
        Changed.Publish();
    }

    /// <summary>获取按写入顺序排列的日志行快照。</summary>
    /// <returns>与内部缓冲区独立的列表。</returns>
    public List<string> Snapshot() => Snapshot("zh");

    /// <summary>只为当前会话选取显示文本，不重新解析或翻译采集插件输出。</summary>
    internal List<string> Snapshot(string language)
    {
        bool english = language == "en";
        lock (_lock)
        {
            var result = new List<string>(_lines.Count);
            foreach (var line in _lines)
                result.Add(english ? line.English ?? line.Text : line.Text);
            return result;
        }
    }

    /// <summary>清空全部缓冲日志并通知订阅者。</summary>
    public void Clear()
    {
        lock (_lock)
            _lines.Clear();
        Changed.Publish();
    }
    #endregion
}
