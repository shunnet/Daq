using Snet.Iot.Daq.Core.monitoring;
using Signal = (string DeviceId, string? TargetId, Snet.Iot.Daq.Core.notifications.TrayNoticeKind Kind);

namespace Snet.Iot.Daq.Core.notifications;

/// <summary>
/// 由宿主按采样顺序驱动的告警状态机。每个采集、点位质量、转发来源及内置服务独立确认，
/// 只保留在当前快照内的状态。历史日志与系统通知的开关、合并和静默相互独立。
/// </summary>
public sealed class TrayNoticeTracker
{
    private static readonly TimeSpan Confirmation = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BatchWindow = TimeSpan.FromSeconds(2);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, bool> _running = new(StringComparer.Ordinal);
    private readonly HashSet<Signal> _seen = [];
    private readonly Dictionary<Signal, (DateTimeOffset Since, bool Muted)> _changes = [];
    private readonly Dictionary<Signal, TrayNotice> _active = [];
    private readonly Dictionary<Signal, (TrayNotice Notice, DateTimeOffset Entered)> _pending = [];
    private DateTimeOffset? _mutedUntil;
    private TraySnapshot _frame = new();

    /// <summary>本次运行的实时消息及已确认的状态变化。</summary>
    public TrayLogBuffer Logs { get; } = new();

    /// <summary>异常及驱动错误明细，独立于普通信息的保留窗口。</summary>
    public TrayLogBuffer Faults { get; } = new();

    /// <summary>仅包含已确认的恢复，不会被高频的实时消息挤出。</summary>
    public TrayLogBuffer Recoveries { get; } = new();

    /// <summary>最近一次采样，供日志窗口按需填充筛选项。</summary>
    public TraySnapshot Frame => Volatile.Read(ref _frame);

    /// <summary>已确认且尚未恢复的异常，停采、删除或停用的来源不再展示。</summary>
    public IReadOnlyList<TrayNotice> Active { get { lock (_gate) return _active.Values.ToArray(); } }

    /// <summary>静默到期时间，在下次采样时自动失效。</summary>
    public DateTimeOffset? MutedUntil { get { lock (_gate) return _mutedUntil; } }

    /// <summary>设置或取消临时静默，撤销尚未展示的提示，保留状态和所有日志。</summary>
    /// <param name="until">到期时刻，空值表示取消静默。</param>
    public void MuteUntil(DateTimeOffset? until)
    {
        lock (_gate)
        {
            _mutedUntil = until;
            _pending.Clear();
            if (until.HasValue)
                foreach (var (key, change) in _changes)
                    _changes[key] = (change.Since, true);
        }
    }

    /// <summary>从宿主已经节流的日志入口追加本机文本，不解析消息，不把原始错误送入系统提示。</summary>
    /// <param name="deviceId">采集配置标识或服务标识。</param>
    /// <param name="deviceName">可读的设备层级或服务名。</param>
    /// <param name="message">已经由宿主生成的日志。</param>
    /// <param name="targetId">转发失败时独立的目标标识。</param>
    /// <param name="isError">是否同时写入异常记录。</param>
    public void RecordLog(string? deviceId, string? deviceName, string message, string? targetId = null, bool isError = false) =>
        AppendLog(deviceId, deviceName, message, targetId, isError, localized: false);

    /// <summary>保留服务生命周期词条，托盘日志和最近事件在切换语言后都可重新翻译。</summary>
    /// <param name="id">服务唯一标识。</param>
    /// <param name="name">服务显示名。</param>
    /// <param name="key">应用内置的资源键，不接收插件消息作为词条。</param>
    /// <param name="isError">是否也应出现在异常记录中。</param>
    public void RecordService(string id, string name, string key, bool isError = false) =>
        AppendLog(id, name, key, null, isError, localized: true);

    /// <summary>统一限制消息长度，按需向异常缓冲区写入同一条不可变记录。</summary>
    private void AppendLog(string? deviceId, string? deviceName, string message, string? targetId, bool isError, bool localized)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var text = Shorten(message, 2048);
        var line = new TrayLogEntry(DateTimeOffset.Now, deviceId, Shorten(deviceName, 192), targetId,
            localized ? null : text, null, isError) { MessageKey = localized ? text : null };
        Logs.Append(line);
        if (isError) Faults.Append(line);
    }

    /// <summary>截断时保留完整的代理项对，避免日志窗口和通知显示残缺字符。</summary>
    private static string? Shorten(string? text, int limit)
    {
        if (text is null || text.Length <= limit) return text;
        var end = char.IsHighSurrogate(text[limit - 2]) ? limit - 2 : limit - 1;
        return string.Concat(text.AsSpan(0, end), "…");
    }

    /// <summary>推进一次状态机，先处理本帧的反向变化，再合并提示。首帧只建立启停基准，持续异常只触发一次。</summary>
    /// <param name="frame">本轮轻量快照，转发异常按来源判定，避免一个正常来源掩盖另一个失败来源。</param>
    /// <param name="mqttRunning">已启用的 MQTT 服务是否正常，停用时为空。</param>
    /// <param name="opcUaRunning">已启用的 OPC UA 服务是否正常，停用时为空。</param>
    /// <param name="enabled">宿主按总开关、类别和恢复标志判断是否允许提示。</param>
    /// <param name="now">本次采样的时间。</param>
    /// <returns>供宿主合并为一条系统通知的状态变化，异常优先。</returns>
    public TrayNotice[] Sample(TraySnapshot frame, bool? mqttRunning, bool? opcUaRunning,
        Func<TrayNotice, bool> enabled, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now >= _mutedUntil) _mutedUntil = null;
            _seen.Clear();
            // 读取轻量快照的只读列表，用索引避免为每台设备的来源列表分配枚举器。
            for (int index = 0; index < frame.Devices.Count; index++)
            {
                var device = frame.Devices[index];
                Signal run = (device.Id, null, TrayNoticeKind.Start);
                _seen.Add(run);
                if (_running.TryGetValue(device.Id, out var previous) && previous != device.Running)
                {
                    var kind = device.Running ? TrayNoticeKind.Start : TrayNoticeKind.Stop;
                    Publish(run, new TrayNotice(kind, device.Id, Shorten(device.Name, 192)!,
                        device.Running ? "启动采集" : "停止采集", now), enabled, now);
                }
                _running[device.Id] = device.Running;
                if (!device.Running) continue;

                // 点位全部无效也会得到 Fault，不能据此再产生一次插件断线提示。
                var reconnecting = device.State == TrayDeviceState.Reconnecting;
                bool? disconnected = reconnecting || device.PluginFailed ||
                    (device.State == TrayDeviceState.Fault && device.Valid != 0);
                if (device.State == TrayDeviceState.NoData && !device.PluginFailed) disconnected = null;
                Observe((device.Id, null, TrayNoticeKind.Connection), device.Name, disconnected,
                    reconnecting ? "重连中" : "插件异常", "采集连接恢复", enabled, now);
                Observe((device.Id, null, TrayNoticeKind.Point), device.Name,
                    device.Sampled > 0 && device.Valid is int valid ? valid < device.Sampled : null,
                    "采集质量异常", "采集质量恢复", enabled, now);

                for (int i = 0; i < device.Sources.Count; i++)
                {
                    var source = device.Sources[i];
                    if (source.State == TrayLinkState.Stopped) continue;
                    bool? failed = source.State == TrayLinkState.Pending ? null : source.State != TrayLinkState.Online;
                    Observe((device.Id, source.TargetId, TrayNoticeKind.Forwarding), device.Name, failed,
                        source.State == TrayLinkState.Blocked ? "已暂停" : "转发失败", "转发恢复", enabled, now, source.TargetName);
                }
            }

            if (mqttRunning.HasValue)
                Observe(("service:mqtt", null, TrayNoticeKind.Service), "MQTT", !mqttRunning.Value, "服务未启动", "服务恢复", enabled, now);
            if (opcUaRunning.HasValue)
                Observe(("service:ua", null, TrayNoticeKind.Service), "OPC UA", !opcUaRunning.Value, "服务未启动", "服务恢复", enabled, now);

            // 配置删除、停采和主动关服不构成恢复，也不能继续显示上一轮待发的异常。
            foreach (var id in _running.Keys)
                if (!_seen.Contains((id, null, TrayNoticeKind.Start))) _running.Remove(id);
            foreach (var key in _changes.Keys)
                if (!_seen.Contains(key)) _changes.Remove(key);
            foreach (var key in _active.Keys)
                if (!_seen.Contains(key)) _active.Remove(key);
            Volatile.Write(ref _frame, frame);
            return TakeBatch(enabled, now);
        }
    }

    /// <summary>只有连续、明确的相反状态才确认变化，持续时间从初次观察算起，未采集或等待转发不算恢复。</summary>
    private void Observe(Signal key, string name, bool? failed, string faultKey, string recoveryKey,
        Func<TrayNotice, bool> enabled, DateTimeOffset now, string? targetName = null)
    {
        _seen.Add(key);
        bool active = _active.TryGetValue(key, out var fault);
        if (!failed.HasValue || failed.Value == active)
        {
            _changes.Remove(key);
            // 设备重命名及异常阶段切换只更新当前告警与待发提示。保留首次时间及历史记录原文，
            // 等待首次数据时不凭空切换原因，也不把未收到新样本当成恢复。
            if (fault != null)
            {
                string title = failed is true ? faultKey : fault.TitleKey;
                if (fault.TitleKey != title || fault.Name != name || fault.TargetName != targetName)
                {
                    var current = fault with { TitleKey = title, Name = Shorten(name, 192)!, TargetName = Shorten(targetName, 192) };
                    _active[key] = current;
                    if (_pending.TryGetValue(key, out var pending))
                        _pending[key] = (current, pending.Entered);
                }
            }
            return;
        }
        if (!_changes.TryGetValue(key, out var change) || now < change.Since)
        {
            _changes[key] = (now, _mutedUntil.HasValue);
            return;
        }
        var since = change.Since;
        if (now - since < Confirmation) return;

        _changes.Remove(key);
        TimeSpan? duration = fault is null ? null : since < fault.Time ? TimeSpan.Zero : since - fault.Time;
        var notice = new TrayNotice(key.Kind, key.DeviceId, Shorten(name, 192)!, active ? recoveryKey : faultKey,
            since, active, duration, key.TargetId, Shorten(targetName, 192));
        if (active) _active.Remove(key);
        else _active[key] = notice;
        Publish(key, notice, enabled, now, change.Muted);
    }

    /// <summary>先记入本机历史，再按当前偏好决定是否覆盖待发批次中的同一来源。</summary>
    private void Publish(Signal key, TrayNotice notice, Func<TrayNotice, bool> enabled, DateTimeOffset now, bool muted = false)
    {
        var entry = new TrayLogEntry(notice.Time, notice.DeviceId, notice.Name, notice.TargetId, null, notice, IsFault(notice));
        Logs.Append(entry);
        if (notice.Recovered) Recoveries.Append(entry);
        else if (entry.IsError) Faults.Append(entry);

        bool replaced = _pending.Remove(key, out var previous);
        if (muted || _mutedUntil.HasValue || !enabled(notice)) return;
        _pending[key] = (notice, replaced ? previous.Entered : now);
    }

    /// <summary>启停和恢复是信息提示，同时出现异常时将异常放在首位。</summary>
    private static bool IsFault(TrayNotice item) => !item.Recovered && item.Kind is not (TrayNoticeKind.Start or TrayNoticeKind.Stop);

    /// <summary>固定时间合并，新的来源不延后其他事件。正在反向确认的来源单独等待，避免显示过时状态。</summary>
    private TrayNotice[] TakeBatch(Func<TrayNotice, bool> enabled, DateTimeOffset now)
    {
        bool due = false;
        foreach (var (key, item) in _pending)
        {
            if (!_seen.Contains(key) || !enabled(item.Notice))
                _pending.Remove(key);
            else if (now < item.Entered)
                _pending[key] = (item.Notice, now);
            else if (!_changes.ContainsKey(key) && now - item.Entered >= BatchWindow)
                due = true;
        }
        if (!due) return [];
        var ready = new List<TrayNotice>(_pending.Count);
        foreach (var (key, item) in _pending)
        {
            if (_changes.ContainsKey(key)) continue;
            ready.Add(item.Notice);
            _pending.Remove(key);
        }
        return ready.OrderByDescending(IsFault).ToArray();
    }
}
