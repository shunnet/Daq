using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.Web.Services;
using Snet.Model.data;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>验证控制台共用格式、驱动时间、增量窗口和多会话互不干扰，不启动实际协议服务。</summary>
public sealed class ConsoleLogTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>沿用 Web 的内部读取签名，避免为了测试公开缓冲区写入序号。</summary>
    private delegate List<string> ReadLog(long cursor, string language, out long latest, out bool reset);

    private static ReadLog Reader(LoggerBuffer buffer) =>
        typeof(LoggerBuffer).GetMethod("ReadConsoleAfter", Instance)!.CreateDelegate<ReadLog>(buffer);

    /// <summary>写入时间不会随查询改变，驱动消息只加一个前缀，正文可含等级名称和多行结构。</summary>
    [Fact]
    public void DeviceEventUsesOriginalTimeAndPreservesPayload()
    {
        var buffer = new LoggerBuffer();
        var push = typeof(LoggerBuffer).GetMethod("PushDevice", Instance)!.CreateDelegate<Action<string, DateTime?>>(buffer);
        var time = new DateTime(2026, 12, 17, 10, 52, 2);
        const string payload = "{\r\n  \"Error\": \"<test>\"\r\n}";
        string message = ConsoleLogFormatter.Service("OpcUaService", false, payload);
        Assert.Equal("[ OpcUaService ] FALSE\r\n" + payload, message);
        push(message, time);
        push("[Error] [ Daq ] [opc2] ReadAsync 异常", time);
        push("[Info] [Error] 设备名", time);
        push("[Warning] [ Mq ] 重试", time);
        var messages = Reader(buffer)(-1, "zh", out _, out bool reset);
        Assert.True(reset);
        Assert.Equal($"[ Info ] {time} : {message}", messages[0]);
        Assert.Equal($"[ Error ] {time} : [ Daq ] [opc2] ReadAsync 异常", messages[1]);
        Assert.Equal($"[ Info ] {time} : [Error] 设备名", messages[2]);
        Assert.Equal($"[ Warn ] {time} : [ Mq ] 重试", messages[3]);
        Assert.Equal("#2196F3", ConsoleLogFormatter.Colors["[ OpcUaService ]"]);
        Assert.Equal("#F44336", ConsoleLogFormatter.Colors["false"]);
    }

    /// <summary>切换语言重建本会话，其他会话按原游标继续。清空后立即写入也不能拼到旧内容后面。</summary>
    [Fact]
    public void LanguageChangeAndClearRespectIndependentCursors()
    {
        var buffer = new LoggerBuffer();
        var read = Reader(buffer);
        var localized = typeof(LoggerBuffer).GetMethod("PushLocalized", Instance)!.CreateDelegate<Action<string, string, object?>>(buffer);
        localized("[Info] Daq 宿主启动完成，设备 {0} 台", "", 3);
        string chinese = Assert.Single(read(-1, "zh", out long first, out _));
        string english = Assert.Single(read(-1, "en", out long other, out _));
        Assert.Equal(first, other);
        Assert.Equal(chinese.Replace("Daq 宿主启动完成，设备 3 台", "Daq host started, 3 devices"), english);
        buffer.Push("123");
        Assert.EndsWith(" : 123", Assert.Single(read(first, "zh", out long second, out bool reset)));
        Assert.False(reset);
        Assert.Empty(read(second, "zh", out _, out reset));
        Assert.False(reset);
        Assert.Single(read(other, "en", out _, out _));
        buffer.Clear();
        Assert.Empty(read(first, "zh", out _, out reset));
        Assert.True(reset);
        buffer.Push("456");
        Assert.EndsWith(" : 456", Assert.Single(read(second, "en", out _, out reset)));
        Assert.True(reset);
    }

    /// <summary>落后多个缓冲周期后只回放最新窗口，消息不在 JSON 中间截断，超长单条保留到原缓冲上限。</summary>
    [Fact]
    public void OverflowReplacesOnlyVisibleHistory()
    {
        var buffer = new LoggerBuffer();
        var read = Reader(buffer);
        for (int i = 0; i < 5000; i++) buffer.Push($"消息 {i}");
        var recent = read(0, "zh", out long last, out bool reset);
        Assert.True(reset);
        Assert.InRange(recent.Sum(x => x.Length), 9900, 10000);
        Assert.EndsWith(" : 消息 4999", recent[^1]);
        Assert.Equal(2000, buffer.Snapshot().Count);
        var longMessage = "正文\r\n" + new string('A', 12000);
        buffer.Push(longMessage);
        Assert.EndsWith(longMessage, Assert.Single(read(last, "zh", out _, out _)));
        Assert.EndsWith(longMessage, Assert.Single(read(-1, "zh", out _, out _)));
    }

    /// <summary>相同正文从成功转为失败必须单独上报；同一状态的重复事件仍由原来的节流窗口合并。</summary>
    [Fact]
    public async Task DeviceStatusTransitionIsNotThrottledAsDuplicate()
    {
        var node = new ProjectTreeViewModelCore { Name = "Error", DaqDetails = new PluginConfigModel() };
        var messages = new List<string>();
        using var session = new CancellationTokenSource();
        await using var runtime = new DeviceRuntime(node, () => null, messages.Add, _ => { }, new LocalizationService(), new object());
        typeof(DeviceRuntime).GetField("_cts", Instance)!.SetValue(runtime, session);
        var send = typeof(DeviceRuntime).GetMethod("OnInfoEvent", Instance)!
            .CreateDelegate<Func<CancellationTokenSource, object?, EventInfoResult, Task>>(runtime);
        foreach (bool status in new[] { true, false, false })
            await send(session, null, new EventInfoResult(status, "fixture"));
        Assert.Equal(["[Info] [ Daq ] [Error] fixture", "[Error] [ Daq ] [Error] fixture"], messages);
    }
}
