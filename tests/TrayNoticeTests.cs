using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>用显式采样时刻推进状态，无计时等待、后台任务或设备连接。</summary>
public sealed class TrayNoticeTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private readonly TrayNoticeTracker _tracker = new();

    /// <summary>按调用次序生成样本，默认打开所有类别。</summary>
    private TrayNotice[] Tick(int seconds, TrayDevice? device = null, bool? mqtt = null, bool? ua = null,
        Func<TrayNotice, bool>? enabled = null) =>
        _tracker.Sample(new TraySnapshot { Devices = device is null ? [] : [device] },
            mqtt, ua, enabled ?? (_ => true), Start.AddSeconds(seconds));

    /// <summary>偶发异常不提示，持续异常只提示一次，恢复时间按第一次观测计算，断续无数据不是恢复。</summary>
    [Fact]
    public void Reconnection_RequiresStableEvidenceAndRecordsDuration()
    {
        var online = new TrayDevice { Id = "a", Name = "A", State = TrayDeviceState.Running };
        var retry = online with { State = TrayDeviceState.Reconnecting };
        Assert.Empty(Tick(0, online));
        Assert.Empty(Tick(1, retry));
        Assert.Empty(Tick(2, online));
        Assert.Empty(Tick(3, retry));
        Assert.Empty(Tick(5, retry));
        Assert.Equal(Start.AddSeconds(3), Assert.Single(_tracker.Active).Time);
        Assert.Equal("重连中", Assert.Single(Tick(7, retry)).TitleKey);
        Assert.Empty(Tick(25, retry));
        Assert.Empty(Tick(30, online with { State = TrayDeviceState.NoData }));
        Assert.Single(_tracker.Active);
        Assert.Empty(Tick(33, online));
        Assert.Empty(Tick(35, online));
        var recovery = Assert.Single(Tick(37, online));
        Assert.True(recovery.Recovered);
        Assert.Equal(TimeSpan.FromSeconds(30), recovery.Duration);
        Assert.Equal(Start.AddSeconds(33), recovery.Time);
        Assert.Empty(_tracker.Active);
        Assert.Single(_tracker.Faults.Snapshot());
        Assert.Same(recovery, Assert.Single(_tracker.Recoveries.Snapshot("a")).Notice);
        Assert.Empty(Tick(39, online));
    }

    /// <summary>点位全坏不再记作一次插件断线；恢复提示关闭时，撤回同批待发的旧异常，仍保留历史。</summary>
    [Fact]
    public void Quality_DoesNotDuplicateDeviceFailureOrSendSupersededAlarm()
    {
        var bad = new TrayDevice { Id = "a", State = TrayDeviceState.Fault, Sampled = 2, Valid = 0 };
        var good = bad with { State = TrayDeviceState.Running, Valid = 2 };
        Assert.Empty(Tick(0, bad));
        Assert.Empty(Tick(2, bad));
        Assert.Equal(TrayNoticeKind.Point, Assert.Single(_tracker.Active).Kind);
        Assert.Empty(Tick(3, good));
        Assert.Empty(Tick(4, good));
        Assert.Empty(Tick(5, good, enabled: item => !item.Recovered));
        Assert.Empty(Tick(8, good));
        Assert.Empty(_tracker.Active);
        Assert.Single(_tracker.Recoveries.Snapshot());
    }

    /// <summary>同名设备共享目标时必须按来源区分，未发送不等于恢复，移除来源不能产生虚假恢复。</summary>
    [Fact]
    public void Forwarding_SeparatesSourcesAndPurgesRemovedTargets()
    {
        var failed = new TraySource { TargetId = "target", TargetName = "Destination", State = TrayLinkState.Failed };
        var a = new TrayDevice { Id = "a", Name = "same", State = TrayDeviceState.Running, Sources = [failed] };
        var b = a with { Id = "b", Sources = [failed with { State = TrayLinkState.Online }] };
        var snapshot = new TraySnapshot { Devices = [a, b] };
        foreach (int t in new[] { 0, 2 })
            Assert.Empty(_tracker.Sample(snapshot, null, null, _ => true, Start.AddSeconds(t)));
        var notice = Assert.Single(_tracker.Sample(snapshot, null, null, _ => true, Start.AddSeconds(4)));
        Assert.Equal("a", notice.DeviceId);
        Assert.Equal("target", notice.TargetId);
        Assert.Equal("Destination", notice.TargetName);
        Assert.Single(_tracker.Faults.Snapshot("a", "target"));
        Assert.Empty(_tracker.Faults.Snapshot("b"));
        Assert.Empty(Tick(6, a with { Sources = [failed with { State = TrayLinkState.Pending }] }));
        Assert.Single(_tracker.Active);
        Assert.Empty(Tick(8, b));
        Assert.Empty(_tracker.Active);
        Assert.Empty(_tracker.Recoveries.Snapshot());
    }

    /// <summary>启停合并到最后状态，停采取消当前告警；显式停服与删除设备均不伪造恢复。</summary>
    [Fact]
    public void Stop_ClearsFaultsAndBatchesLastRunState()
    {
        var device = new TrayDevice { Id = "a", State = TrayDeviceState.Reconnecting };
        var stopped = device with { State = TrayDeviceState.Stopped };
        Assert.Empty(Tick(0, device, false));
        Assert.Empty(Tick(2, device, false));
        Assert.Equal(2, _tracker.Active.Count);
        Assert.Empty(Tick(3, stopped));
        Assert.Empty(_tracker.Active);
        Assert.Empty(Tick(4, device));
        Assert.Equal(TrayNoticeKind.Start, Assert.Single(Tick(5, device)).Kind);
        Assert.Empty(Tick(6, stopped));
        Assert.Equal(TrayNoticeKind.Stop, Assert.Single(Tick(8, stopped)).Kind);
        Assert.Empty(Tick(9));
        Assert.Empty(Tick(12, device));
        Assert.Empty(_tracker.Recoveries.Snapshot());
    }

    /// <summary>静默撤销已有批次，期间发生的异常和恢复仍可查看，到期后不补发。</summary>
    [Fact]
    public void Mute_CancelsPendingAndKeepsServiceHistory()
    {
        Assert.Empty(Tick(0, mqtt: false));
        Assert.Empty(Tick(2, mqtt: false));
        _tracker.MuteUntil(Start.AddMinutes(15));
        Assert.Empty(Tick(4, mqtt: false, ua: false));
        Assert.Empty(Tick(6, mqtt: true, ua: false));
        Assert.Empty(Tick(8, mqtt: true, ua: false));
        Assert.Empty(Tick(900, mqtt: true, ua: false));
        Assert.Null(_tracker.MutedUntil);
        Assert.Single(_tracker.Recoveries.Snapshot("service:mqtt"));
        Assert.Single(_tracker.Faults.Snapshot("service:ua"));
        Assert.Empty(Tick(901, ua: true));
        Assert.Empty(Tick(903, ua: true));
        Assert.True(Assert.Single(Tick(905, ua: true)).Recovered);
    }

    /// <summary>静默结束前已经发生的异常，即使稍后才通过连续状态确认，也不能作为新消息补发。</summary>
    [Fact]
    public void Mute_DoesNotReplayFaultObservedJustBeforeExpiry()
    {
        _tracker.MuteUntil(Start.AddMinutes(15));
        Assert.Empty(Tick(899, mqtt: false));
        Assert.Empty(Tick(901, mqtt: false));
        Assert.Empty(Tick(903, mqtt: false));
        Assert.Single(_tracker.Active);
        Assert.Single(_tracker.Faults.Snapshot("service:mqtt"));
    }

    /// <summary>重连期间的其他插件错误不重复提醒，当前原因随状态刷新，原始告警时间保持不变。</summary>
    [Fact]
    public void PluginFault_TracksCurrentCauseWithoutRestartingIncident()
    {
        var retry = new TrayDevice { Id = "a", State = TrayDeviceState.Reconnecting, PluginFailed = true };
        var fault = retry with { State = TrayDeviceState.Fault };
        Assert.Empty(Tick(0, retry));
        Assert.Empty(Tick(2, retry));
        var notice = Assert.Single(Tick(4, fault));
        Assert.Equal("插件异常", notice.TitleKey);
        Assert.Equal(Start, notice.Time);
        Assert.Empty(Tick(9, retry));
        Assert.Equal("重连中", Assert.Single(_tracker.Active).TitleKey);
        Assert.Single(_tracker.Faults.Snapshot("a"));
    }

    /// <summary>同一来源改名后，当前异常与待发通知立即采用新名称，历史仍保留原始名称和时间。</summary>
    [Fact]
    public void RenamedSourceAndTargetKeepTheSameIncident()
    {
        var source = new TraySource { TargetId = "t", TargetName = "旧目标", State = TrayLinkState.Failed };
        var device = new TrayDevice { Id = "a", Name = "旧设备", State = TrayDeviceState.Running, Sources = [source] };
        Assert.Empty(Tick(0, device));
        Assert.Empty(Tick(2, device));
        var renamed = device with { Name = "设备", Sources = [source with { TargetName = "转发" }] };
        var current = Assert.Single(Tick(4, renamed));
        Assert.Equal(("设备", "转发", Start), (current.Name, current.TargetName, current.Time));
        Assert.Same(current, Assert.Single(_tracker.Active));
        var original = Assert.Single(_tracker.Faults.Snapshot("a", "t")).Notice!;
        Assert.Equal(("旧设备", "旧目标", Start), (original.Name, original.TargetName, original.Time));

        var online = renamed with { Sources = [renamed.Sources[0] with { State = TrayLinkState.Online }] };
        Assert.Empty(Tick(5, online));
        Assert.Empty(Tick(7, online));
        var recovery = Assert.Single(Tick(9, online));
        Assert.True(recovery.Recovered);
        Assert.Equal(TimeSpan.FromSeconds(5), recovery.Duration);
        Assert.Empty(_tracker.Active);
    }

    /// <summary>发出前再次检查偏好；同批次的异常优先于恢复。</summary>
    [Fact]
    public void Preferences_AreCheckedAtBothEndsOfBatch()
    {
        Assert.Empty(Tick(0, mqtt: false, ua: true));
        Assert.Empty(Tick(2, mqtt: false, ua: true));
        Assert.Empty(Tick(4, mqtt: false, ua: true, enabled: _ => false));
        Assert.Empty(Tick(6, mqtt: true, ua: false));
        Assert.Empty(Tick(8, mqtt: true, ua: false));
        var notices = Tick(10, mqtt: true, ua: false);
        Assert.Equal(2, notices.Length);
        Assert.Equal("service:ua", notices[0].DeviceId);
        Assert.False(notices[0].Recovered);
        Assert.True(notices[1].Recovered);
    }

    /// <summary>并发写入大量异常时限制条数和字符数，按标识精确筛选，超长正文不切断代理项对。</summary>
    [Fact]
    public void Logs_BoundMemoryAndFilterByStableIds()
    {
        var large = new string('x', 2046) + "🚦tail";
        Parallel.For(0, 2000, i => _tracker.RecordLog("a", "same", large, "target", true));
        var lines = _tracker.Logs.Snapshot();
        Assert.NotEmpty(lines);
        Assert.True(lines.Sum(item => item.Message!.Length) <= 192 * 1024);
        Assert.All(lines, item => Assert.Equal(new string('x', 2046) + "…", item.Message));
        for (int i = 0; i < 600; i++) _tracker.RecordLog("b", "same", "info");
        Assert.Equal(512, _tracker.Logs.Snapshot("b").Length);
        Assert.Empty(_tracker.Logs.Snapshot("a"));
        Assert.Empty(_tracker.Faults.Snapshot("b"));
        Assert.NotEmpty(_tracker.Faults.Snapshot("a", "target"));
        Assert.Empty(_tracker.Faults.Snapshot("a", "other"));
        Assert.Empty(_tracker.Active);
    }
}
