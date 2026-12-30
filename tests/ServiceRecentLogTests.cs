using Snet.Iot.Daq.Core.monitoring;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.Core.services;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>通过真实日志入口检查服务详情与完整日志的一致性，全程使用独立的内存状态机。</summary>
public sealed class ServiceRecentLogTests
{
    /// <summary>以宿主和托盘共同使用的服务标识区分事件，显示名与正文均不参与判断。</summary>
    private const string Mqtt = "service:mqtt";
    /// <summary>与 MQTT 独立更新的 OPC UA 服务来源。</summary>
    private const string Ua = "service:ua";

    /// <summary>两个界面均保留恢复起止时间、跨天时长以及转发目标；只翻译事件词条。</summary>
    [Fact]
    public void LogLinesShareTimestampsAndKeepDriverText()
    {
        var now = DateTimeOffset.Now;
        var elapsed = new TimeSpan(1, 2, 3, 4);
        var recovery = new TrayNotice(TrayNoticeKind.Service, Mqtt, "MQTT", "服务恢复", now, true, elapsed);
        var entries = new TrayLogEntry[]
        {
            new(now, Mqtt, "MQTT", null, null, recovery, false),
            new(now, Ua, "OPC UA", "forward", "driver report", null, true)
        };
        var lines = TrayLogFormatter.Lines(entries, key => $"<{key}>", new Dictionary<string, string> { ["forward"] = "F1" });
        Assert.Contains($"<异常时间> {(now - elapsed).LocalDateTime:yyyy-MM-dd HH:mm:ss}", lines[0]);
        Assert.Contains($"<恢复时间> {now.LocalDateTime:yyyy-MM-dd HH:mm:ss}", lines[0]);
        Assert.Contains("<持续时间> 26:03:04", lines[0]);
        Assert.EndsWith("MQTT  ·  <服务恢复>", lines[0]);
        Assert.EndsWith("[<异常>]  OPC UA → F1  ·  driver report", lines[1]);
    }

    /// <summary>首次读取包含空状态，其他来源不触发刷新，返回数组可独立修改或重新读取。</summary>
    [Fact]
    public void RecentEvents_RefreshOnlyTheChangedSource()
    {
        var tracker = new TrayNoticeTracker();
        var logs = tracker.Logs;
        long mqtt = -1, ua = -1;
        Assert.True(logs.TryReadRecentService(Mqtt, ref mqtt, out var initial));
        Assert.Empty(initial);
        tracker.RecordLog("device", "MQTT", Mqtt);
        tracker.RecordLog(null, null, "MQTT");
        tracker.RecordLog(Ua, "OPC UA", "ua");
        Assert.False(logs.TryReadRecentService(Mqtt, ref mqtt, out _));
        Assert.True(logs.TryReadRecentService(Ua, ref ua, out var opc));
        Assert.Equal("ua", Assert.Single(opc).Message);

        for (int i = 1; i <= 5; i++) tracker.RecordLog(Mqtt, "MQTT", i.ToString());
        Assert.False(logs.TryReadRecentService(Ua, ref ua, out _));
        Assert.True(logs.TryReadRecentService(Mqtt, ref mqtt, out var entries));
        Assert.Equal(new[] { "5", "4", "3", "2" }, entries.Select(item => item.Message));
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, logs.Snapshot(Mqtt).Select(item => item.Message));
        entries[0] = opc[0];
        Assert.False(logs.TryReadRecentService(Mqtt, ref mqtt, out var unchanged));
        Assert.Empty(unchanged);
        mqtt = -1;
        Assert.True(logs.TryReadRecentService(Mqtt, ref mqtt, out var refreshed));
        Assert.Same(logs.Snapshot(Mqtt)[^1], refreshed[0]);
    }

    /// <summary>状态确认可能晚于原始消息，详情以写入先后排序，保留可翻译的事件及错误标志。</summary>
    [Fact]
    public void RecentEvents_IncludeConfirmedServiceNoticesInAppendOrder()
    {
        var tracker = new TrayNoticeTracker();
        var start = DateTimeOffset.UnixEpoch;
        tracker.Sample(new TraySnapshot(), null, false, _ => false, start);
        tracker.RecordLog(Ua, "OPC UA", "raw");
        tracker.Sample(new TraySnapshot(), null, false, _ => false, start.AddSeconds(2));

        long version = -1;
        Assert.True(tracker.Logs.TryReadRecentService(Ua, ref version, out var entries));
        Assert.Equal(TrayNoticeKind.Service, entries[0].Notice?.Kind);
        Assert.True(entries[0].IsError);
        Assert.Equal("raw", entries[1].Message);
    }

    /// <summary>条数达到上限时先挤掉未展示的历史，再逐条挤掉可见事件，直至通知界面清空。</summary>
    [Fact]
    public void RecentEvents_ExpireOnlyWhenVisibleEntriesLeaveTheLog()
    {
        var tracker = new TrayNoticeTracker();
        for (int i = 0; i < 5; i++) tracker.RecordLog(Mqtt, "MQTT", "same");
        long version = -1;
        Assert.True(tracker.Logs.TryReadRecentService(Mqtt, ref version, out var recent));
        for (int i = 0; i < 508; i++) tracker.RecordLog("device", null, "other");
        Assert.False(tracker.Logs.TryReadRecentService(Mqtt, ref version, out _));
        for (int remaining = 3; remaining >= 0; remaining--)
        {
            tracker.RecordLog("device", null, "other");
            Assert.True(tracker.Logs.TryReadRecentService(Mqtt, ref version, out var current));
            Assert.Equal(recent[..remaining], current);
        }
        Assert.False(tracker.Logs.TryReadRecentService(Mqtt, ref version, out _));
    }

    /// <summary>单条标识超过总字符预算，当前及旧记录都必须释放，不能在服务索引残留。</summary>
    [Fact]
    public void RecentEvents_RespectTheSharedCharacterBudget()
    {
        var tracker = new TrayNoticeTracker();
        tracker.RecordLog(Mqtt, "MQTT", "first");
        long mqtt = -1, ua = -1;
        Assert.True(tracker.Logs.TryReadRecentService(Mqtt, ref mqtt, out _));
        Assert.True(tracker.Logs.TryReadRecentService(Ua, ref ua, out _));
        tracker.RecordLog(Ua, "OPC UA", "oversized", new string('x', 192 * 1024));
        Assert.Empty(tracker.Logs.Snapshot());
        Assert.True(tracker.Logs.TryReadRecentService(Mqtt, ref mqtt, out var cleared));
        Assert.Empty(cleared);
        Assert.False(tracker.Logs.TryReadRecentService(Ua, ref ua, out _));
    }

    /// <summary>本地化事件只存一份资源键。写入异常缓冲区后仍能在当前语言下得到协议正确的摘要。</summary>
    [Fact]
    public void ServiceEvents_UseLocalizableKeysAndKeepDriverTextSeparate()
    {
        var tracker = new TrayNoticeTracker();
        tracker.RecordService(Mqtt, "MQTT", "监听端口已被占用", isError: true);
        var entry = Assert.Single(tracker.Logs.Snapshot(Mqtt));
        Assert.Same(entry, Assert.Single(tracker.Faults.Snapshot(Mqtt)));
        Assert.Null(entry.Message);
        Assert.Equal("监听端口已被占用", entry.MessageKey);
        Assert.Equal(App.Translate("监听端口已被占用"), ServiceEventSummary.Format(entry, App.Translate));

        const string raw = "[ MqttService ] TRUE\r\n{\"Message\":\"[ 服务停止事件 ]服务已停止\"}";
        tracker.RecordLog(Mqtt, "MQTT", raw);
        var driver = tracker.Logs.Snapshot(Mqtt)[^1];
        Assert.Null(driver.MessageKey);
        Assert.Equal(raw, driver.Message);
        Assert.Equal(App.Translate("MQTT 服务已停止"), ServiceEventSummary.Format(driver, App.Translate));
        Assert.Equal("EN:MQTT 服务已停止", ServiceEventSummary.Format(driver, key => "EN:" + key));
        Assert.Equal("MQTT 服务已停止", ServiceEventSummary.Format(driver, key => key));
        Assert.Equal("[ 服务停止事件 ]服务已停止", ServiceEventSummary.Format(driver with { DeviceId = Ua }, App.Translate));
    }

    /// <summary>结构化事件只显示首行。驱动消息缺字段或在字符上限处被截断时不泄漏 JSON 片段。</summary>
    [Fact]
    public void ServiceEvents_SummarizeOnlyTheMessageAndHandleTruncatedJson()
    {
        const string raw = "[ OpcUaService ] FALSE\r\n{\"Message\":\"BadConnectionClosed\\r\\nMore\",\"Value\":12}";
        var tracker = new TrayNoticeTracker();
        tracker.RecordLog(Ua, "OPC UA", raw, isError: true);
        var item = Assert.Single(tracker.Logs.Snapshot(Ua));
        Assert.Equal("BadConnectionClosed", ServiceEventSummary.Format(item, App.Translate));
        Assert.Equal(App.Translate("服务异常"), ServiceEventSummary.Format(item with { Message = raw[..^2] }, App.Translate));
        Assert.Equal(App.Translate("服务事件"), ServiceEventSummary.Format(item with { Message = "{}", IsError = false }, App.Translate));
    }

    /// <summary>只翻译所属服务的已知事件类型。连接参数、负载和证书路径不进入摘要或悬浮提示。</summary>
    [Theory]
    [InlineData(Mqtt, "[ 服务启动事件 ]", false, "MQTT 监听已就绪")]
    [InlineData(Mqtt, "[ 服务启动事件 ]", true, "MQTT 服务启动失败")]
    [InlineData(Mqtt, "[ 客户端消息事件 ]", false, "收到 MQTT 客户端消息")]
    [InlineData(Mqtt, "[ 客户端身份验证事件 ]", true, "MQTT 客户端身份验证失败")]
    [InlineData(Mqtt, "[ 客户端身份验证事件 ]", false, "MQTT 客户端身份验证成功")]
    [InlineData(Ua, "服务端应用证书使用指定证书：", false, "OPC UA 已加载指定证书")]
    public void DriverEvents_LocalizeSummariesAndLeaveOriginalRecordsIntact(string id, string prefix, bool error, string expected)
    {
        var tracker = new TrayNoticeTracker();
        string raw = System.Text.Json.JsonSerializer.Serialize(new { Message = prefix + "private-detail" });
        tracker.RecordLog(id, null, raw, isError: error);
        var item = Assert.Single(tracker.Logs.Snapshot(id));
        Assert.Equal(App.Translate(expected), ServiceEventSummary.Format(item, App.Translate));
        Assert.Equal(raw, item.Message);
    }

    /// <summary>并发追加和读取期间不得串源或超出上限，停止写入后与完整日志最后四条一致。</summary>
    [Fact]
    public void RecentEvents_AgreeWithTheLogAfterConcurrentReadsAndWrites()
    {
        var tracker = new TrayNoticeTracker();
        Parallel.For(0, 4000, i =>
        {
            string id = i % 2 == 0 ? Mqtt : Ua;
            tracker.RecordLog(id, null, i.ToString());
            long version = -1;
            Assert.True(tracker.Logs.TryReadRecentService(id, ref version, out var entries));
            Assert.InRange(entries.Length, 0, 4);
            Assert.All(entries, entry => Assert.Equal(id, entry.DeviceId));
        });
        foreach (string id in new[] { Mqtt, Ua })
        {
            long version = -1;
            Assert.True(tracker.Logs.TryReadRecentService(id, ref version, out var entries));
            Assert.Equal(tracker.Logs.Snapshot(id).TakeLast(4).Reverse(), entries);
        }
    }
}
