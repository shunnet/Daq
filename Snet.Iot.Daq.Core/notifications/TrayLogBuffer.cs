namespace Snet.Iot.Daq.Core.notifications;

/// <summary>有界的本次运行日志。采集线程只追加，窗口按需读取快照，不持有集合或订阅采集回调。</summary>
public sealed class TrayLogBuffer
{
    private const int MaxEntries = 512;
    private const int MaxCharacters = 192 * 1024;
    private readonly Queue<TrayLogEntry> _entries = new();
    private long _characters;
    private long _version;

    /// <summary>没有新记录时窗口可以跳过文本生成。</summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>保留最近的日志，按单条记录占用的字符总数淘汰最旧数据。</summary>
    internal void Append(TrayLogEntry entry)
    {
        lock (_entries)
        {
            _entries.Enqueue(entry);
            _characters += entry.Characters;
            while (_entries.Count > MaxEntries || _characters > MaxCharacters)
                _characters -= _entries.Dequeue().Characters;
            Interlocked.Increment(ref _version);
        }
    }

    /// <summary>按采集和转发配置分别筛选，保留写入顺序。不按名称或正文推断所属设备。</summary>
    /// <param name="deviceId">采集设备或内置服务标识，空值表示全部来源。</param>
    /// <param name="targetId">转发配置标识，空值表示不限制转发目标。</param>
    public TrayLogEntry[] Snapshot(string? deviceId = null, string? targetId = null)
    {
        lock (_entries)
        {
            if (deviceId is null && targetId is null)
                return _entries.ToArray();
            return _entries.Where(item => (deviceId is null || item.DeviceId == deviceId)
                && (targetId is null || item.TargetId == targetId)).ToArray();
        }
    }
}
