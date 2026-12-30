namespace Snet.Iot.Daq.Core.notifications;

/// <summary>有界的本次运行日志。采集线程只追加，窗口按需读取快照，不持有集合或订阅采集回调。</summary>
public sealed class TrayLogBuffer
{
    /// <summary>单个缓冲区能保留的最大记录条数。</summary>
    private const int MaxEntries = 512;
    /// <summary>所有保留记录共用的字符预算，避免少量超长消息长期占用内存。</summary>
    private const int MaxCharacters = 192 * 1024;
    /// <summary>服务详情最多展示的最近事件数。</summary>
    private const int RecentLimit = 4;

    /// <summary>按写入顺序保留全部来源，与服务索引共用同一把锁。</summary>
    private readonly Queue<TrayLogEntry> _entries = new();
    /// <summary>
    /// MQTT、OPC UA 各保留至多四个原记录引用和独立版本。队列预分配后循环使用，
    /// 不复制正文，也不随设备数量或历史来源数量增长。
    /// </summary>
    private readonly (Queue<TrayLogEntry> Entries, long Version)[] _recentServices =
        [(new(RecentLimit), 0), (new(RecentLimit), 0)];
    /// <summary>当前总队列占用的字符数，不重复计算服务索引。</summary>
    private long _characters;
    /// <summary>所有来源的写入版本，供完整日志窗口判断是否刷新。</summary>
    private long _version;

    /// <summary>没有新记录时窗口可以跳过文本生成。</summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>保留最近的日志，按单条记录占用的字符总数淘汰最旧数据。</summary>
    /// <param name="entry">本次新增的原始消息或已确认的状态变化。</param>
    internal void Append(TrayLogEntry entry)
    {
        lock (_entries)
        {
            _entries.Enqueue(entry);
            _characters += entry.Characters;
            while (_entries.Count > MaxEntries || _characters > MaxCharacters)
                RemoveOldest();

            // 单条记录本身也可能超出字符预算，被立即淘汰时不能再进入服务索引。
            int index = ServiceIndex(entry.DeviceId);
            if (index >= 0 && _entries.Count != 0)
            {
                ref var recent = ref _recentServices[index];
                if (recent.Entries.Count == RecentLimit) recent.Entries.Dequeue();
                recent.Entries.Enqueue(entry);
                recent.Version++;
            }
            Interlocked.Increment(ref _version);
        }
    }

    /// <summary>按稳定标识定位两个内置服务，设备和全局消息不建立索引。</summary>
    private static int ServiceIndex(string? sourceId) => sourceId switch
    {
        "service:mqtt" => 0,
        "service:ua" => 1,
        _ => -1
    };

    /// <summary>在写入锁内淘汰一条记录。只有移出当前可见的服务事件，才需要通知详情刷新。</summary>
    private void RemoveOldest()
    {
        var expired = _entries.Dequeue();
        _characters -= expired.Characters;
        int index = ServiceIndex(expired.DeviceId);
        if (index < 0) return;

        // 两个队列均为先进先出。早于最近四条的历史记录出队时，不影响详情。
        ref var recent = ref _recentServices[index];
        if (!recent.Entries.TryPeek(out var oldest) || !ReferenceEquals(oldest, expired)) return;
        recent.Entries.Dequeue();
        recent.Version++;
    }

    /// <summary>按写入顺序从新到旧读取指定服务最近四条事件，版本未变时不分配快照。</summary>
    /// <param name="sourceId">内置服务标识，取值为 service:mqtt 或 service:ua。</param>
    /// <param name="version">每个缓冲区和服务分别保存的已读版本，首次读取或强制重绘时传入 -1。</param>
    /// <param name="entries">独立的快照数组，记录全部淘汰或版本未变时为空。</param>
    /// <returns>返回 true 时用快照更新详情（含清空），返回 false 时保留原显示。</returns>
    /// <exception cref="ArgumentOutOfRangeException">来源不是受支持的内置服务。</exception>
    public bool TryReadRecentService(string sourceId, ref long version, out TrayLogEntry[] entries)
    {
        int index = ServiceIndex(sourceId);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(sourceId));

        lock (_entries)
        {
            var recent = _recentServices[index];
            if (version == recent.Version)
            {
                entries = [];
                return false;
            }
            entries = recent.Entries.ToArray();
            Array.Reverse(entries);
            version = recent.Version;
            return true;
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
