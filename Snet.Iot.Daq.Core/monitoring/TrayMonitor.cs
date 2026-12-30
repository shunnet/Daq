namespace Snet.Iot.Daq.Core.monitoring;

/// <summary>
/// 逐帧统计设备及共享转发目标。每个观察者独占一个采样器并按时间顺序调用，
/// 只保留上一帧的来源标识、运行标记及计数，不持有驱动、连接或订阅。
/// </summary>
public sealed class TrayMonitor
{
    /// <summary>速率采用单调时钟，系统时间校准不影响消息增量。</summary>
    private readonly TimeProvider _clock;
    /// <summary>上次采样时刻，首次没有可比较的来源。</summary>
    private long _timestamp;
    /// <summary>以设备和转发配置的组合标识保存上一帧的独立计数器。</summary>
    private Dictionary<(string Device, string Target), (object? Session, long Count)> _previous = [];

    /// <summary>创建独立观察者，首次采样只建立速率基准。</summary>
    /// <param name="clock">单调时钟，缺省采用系统时钟。</param>
    public TrayMonitor(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>读取一次当前全部设备，先分来源计算成功增量，再按配置汇总，删除的来源自动失效。</summary>
    /// <param name="devices">控制台本轮的设备快照，按设备配置标识唯一。</param>
    /// <returns>同一轮观察的设备、去重目标和加权点位质量。</returns>
    public TraySnapshot Sample(IEnumerable<TrayDevice> devices)
    {
        var now = _clock.GetTimestamp();
        var elapsed = _clock.GetElapsedTime(_timestamp, now).TotalSeconds;
        var next = new Dictionary<(string, string), (object?, long)>(_previous.Count);
        var groups = new Dictionary<string, List<TraySource>>(StringComparer.Ordinal);
        var rows = new List<TrayDevice>();
        int running = 0, faulted = 0, affected = 0;
        bool hasFailure = false, waiting = false;
        int retryable = 0;
        long sampled = 0, valid = 0;
        foreach (var device in devices)
        {
            if (device.Running)
            {
                running++;
                if (device.State is TrayDeviceState.Reconnecting or TrayDeviceState.Fault or TrayDeviceState.Warning)
                    faulted++;
                bool canRetry = TraySelection.CanExecute(device, TrayOperation.Retry);
                if (canRetry) retryable++;
                if (canRetry || device.Blocked) affected++;
                hasFailure |= device.Blocked || device.State is TrayDeviceState.Reconnecting or TrayDeviceState.Fault;
                waiting |= device.State == TrayDeviceState.NoData;
                sampled += device.Sampled;
                valid += device.Valid ?? 0;
            }

            var sources = new TraySource[device.Sources.Count];
            var hasRate = false;
            var rate = 0d;
            for (var i = 0; i < sources.Length; i++)
            {
                var source = device.Sources[i];
                if (device.Running)
                {
                    hasFailure |= source.State is TrayLinkState.Failed or TrayLinkState.Blocked;
                    waiting |= source.State == TrayLinkState.Pending;
                }
                var key = (device.Id, source.TargetId);
                var observed = device.Running && source.State is TrayLinkState.Online or TrayLinkState.Failed;
                if (observed) next[key] = (source.Session, source.Sent);
                var comparable = _previous.TryGetValue(key, out var previous) && observed && elapsed > 0
                    && ReferenceEquals(source.Session, previous.Session) && source.Sent >= previous.Count;
                var delta = comparable ? source.Sent - previous.Count : 0;
                var measured = source with { HasRate = comparable, Delta = delta, Rate = comparable ? delta / elapsed : 0 };
                sources[i] = measured;
                hasRate |= comparable;
                rate += measured.Rate;
                if (!groups.TryGetValue(source.TargetId, out var group))
                    groups.Add(source.TargetId, group = []);
                group.Add(measured);
            }
            rows.Add(device with { Sources = sources, HasRate = hasRate, Rate = rate });
        }

        var targets = groups.Values.Select(Aggregate).ToArray();
        _timestamp = now;
        _previous = next;
        return new TraySnapshot
        {
            Devices = rows,
            Targets = targets,
            Running = running,
            Faulted = faulted,
            Affected = affected,
            Retryable = retryable,
            HasFailure = hasFailure,
            Waiting = waiting,
            Online = targets.Count(target => target.Online > 0),
            HasRate = targets.Any(target => target.HasRate),
            Rate = targets.Sum(target => target.Rate),
            Quality = sampled == 0 ? null : valid * 100d / sampled
        };
    }

    /// <summary>合并同一目标的独立来源，部分失败时保留在线数和成功速率。</summary>
    /// <param name="sources">至少包含一个来源的同配置分组。</param>
    /// <returns>可按来源追溯的目标统计。</returns>
    private static TrayTarget Aggregate(List<TraySource> sources)
    {
        var first = sources[0];
        int failed = 0, online = 0;
        long sent = 0, delta = 0, updated = 0, seconds = 0;
        var hasRate = false;
        var rate = 0d;
        var state = TrayLinkState.Stopped;
        foreach (var source in sources)
        {
            if (source.State == TrayLinkState.Failed) failed++;
            if (source.State == TrayLinkState.Online) online++;
            if (source.State > state) state = source.State;
            sent += source.Sent;
            delta += source.Delta;
            updated = Math.Max(updated, source.Updated);
            seconds = Math.Max(seconds, source.OnlineSeconds);
            hasRate |= source.HasRate;
            rate += source.Rate;
        }
        return new TrayTarget
        {
            Id = first.TargetId, Name = first.TargetName, Plugin = first.Plugin, State = state,
            Sent = sent, Delta = delta, Updated = updated, OnlineSeconds = seconds,
            Failed = failed, Online = online, HasRate = hasRate, Rate = rate, Sources = sources
        };
    }
}
