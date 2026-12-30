using Microsoft.Extensions.Logging.Abstractions;
using Snet.Iot.Daq.Core.services;
using Snet.Iot.Daq.Web.Services;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using System.IO;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>隔离 Web 全局数据目录，只测试配置、事件及操作门，绝不启动网络监听或采集设备。</summary>
[CollectionDefinition(nameof(WebBuiltInServiceTests), DisableParallelization = true)]
[Collection(nameof(WebBuiltInServiceTests))]
public sealed class WebBuiltInServiceTests
{
    /// <summary>后台初始化没有配置时不自动写入默认值，已有损坏文件保持不变，两个服务分别记录失败。</summary>
    [Fact]
    public Task StartupNeverOverridesMissingOrMalformedConfiguration() => WithHostAsync(async (host, app) =>
    {
        var token = TestContext.Current.CancellationToken;
        await host.InitServerServicesAsync();
        Assert.Null(host.MqttServer.Running);
        Assert.Null(host.UaServer.Running);
        Assert.False(File.Exists(WebPaths.MqttServerConfigPath));
        Assert.False(File.Exists(WebPaths.UaServerConfigPath));

        Directory.CreateDirectory(WebPaths.ServerConfigPath);
        await File.WriteAllTextAsync(WebPaths.MqttServerConfigPath, "null", token);
        await File.WriteAllTextAsync(WebPaths.UaServerConfigPath, "{", token);
        await host.InitServerServicesAsync();
        Assert.Equal("MQTT 配置无效", host.MqttServer.ErrorKey);
        Assert.Equal("OPC UA 配置无效", host.UaServer.ErrorKey);
        Assert.True(host.MqttServer.HasConfiguration);
        Assert.True(host.UaServer.HasConfiguration);
        Assert.Null(host.MqttServer.Port);
        Assert.Null(host.UaServer.Port);
        Assert.Null(app.MqttService);
        Assert.Null(app.UaService);
        Assert.Equal("MQTT 配置无效", (await host.ReadServerSettingsAsync(true, token)).Error);
        Assert.Equal("OPC UA 配置无效", (await host.ReadServerSettingsAsync(false, token)).Error);
        Assert.Equal("null", await File.ReadAllTextAsync(WebPaths.MqttServerConfigPath, token));
        Assert.Equal("{", await File.ReadAllTextAsync(WebPaths.UaServerConfigPath, token));
        Assert.All(host.ServiceNotices.Faults.Snapshot(host.MqttServer.Id), e => Assert.Equal("MQTT 配置无效", e.MessageKey));
        Assert.All(host.ServiceNotices.Faults.Snapshot(host.UaServer.Id), e => Assert.Equal("OPC UA 配置无效", e.MessageKey));
        Assert.Empty(await host.SuspendServerServicesAsync());
    });

    /// <summary>两个协议的实际启动读取均失败。模拟采样时刻和后续成功、主动停止，验证恢复日志的独立性与时长。</summary>
    [Fact]
    public Task RecoveryHistoryMatchesTrayConfirmationAndSkipsExplicitStops() => WithHostAsync(async (host, _) =>
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(WebPaths.ServerConfigPath);
        await File.WriteAllTextAsync(WebPaths.MqttServerConfigPath, "null", token);
        await File.WriteAllTextAsync(WebPaths.UaServerConfigPath, "null", token);
        Assert.Equal("MQTT 配置无效", (await host.ReadServerSettingsAsync(true, token, start: true)).Error);
        Assert.Equal("OPC UA 配置无效", (await host.ReadServerSettingsAsync(false, token, start: true)).Error);

        // 推进宿主实际调用的采样函数，避免墙钟等待和启动驱动。确认前没有告警，确认后各记录一次。
        var sample = typeof(DaqHostedService).GetMethod("SampleServiceHealth", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<DateTimeOffset>>(host);
        var start = DateTimeOffset.UnixEpoch;
        sample(start);
        Assert.Empty(host.ServiceNotices.Active);
        sample(start.AddSeconds(2));
        Assert.Equal(2, host.ServiceNotices.Active.Count);
        host.MqttServer.SetRunning(true);
        host.UaServer.SetRunning(null);
        sample(start.AddSeconds(8));
        Assert.Empty(host.ServiceNotices.Recoveries.Snapshot());
        sample(start.AddSeconds(10));
        sample(start.AddSeconds(14));
        var restored = Assert.Single(host.ServiceNotices.Recoveries.Snapshot(host.MqttServer.Id));
        Assert.Equal("服务恢复", restored.Notice?.TitleKey);
        Assert.Equal(start.AddSeconds(8), restored.Time);
        Assert.Equal(TimeSpan.FromSeconds(8), restored.Notice?.Duration);
        Assert.Same(restored, Assert.Single(host.ServiceNotices.Logs.Snapshot(), line => line.Notice?.Recovered == true));
        Assert.Empty(host.ServiceNotices.Recoveries.Snapshot(host.UaServer.Id));
        Assert.Empty(host.ServiceNotices.Active);
        Assert.Empty(host.ServiceNotices.Frame.Devices);
    });

    /// <summary>两份同时打开的表单只能提交一份。旧页面不得覆盖新配置，保存时两端口和运行时间分开维护。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ConcurrentEditsKeepTheWinningPortAndDeferLiveChanges(bool mqtt) => WithHostAsync(async (host, app) =>
    {
        var token = TestContext.Current.CancellationToken;
        var state = mqtt ? host.MqttServer : host.UaServer;
        var first = await host.ReadServerSettingsAsync(mqtt, token);
        var second = await host.ReadServerSettingsAsync(mqtt, token);
        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Null(first.Original);
        Assert.Null(second.Original);
        Assert.NotSame(first.Settings, second.Settings);
        SetPort(first.Settings!, 11001);
        SetPort(second.Settings!, 11002);
        var busy = new List<bool>();
        app.ServerStateChanged += () => busy.Add(state.IsBusy);
        var results = await Task.WhenAll(
            host.SaveServerSettingsAsync(mqtt, first.Settings!, first.Original, false, token),
            host.SaveServerSettingsAsync(mqtt, second.Settings!, second.Original, false, token));
        Assert.Equal("服务配置已保存", Assert.Single(results, r => r.Ok).Message);
        Assert.Equal("服务配置已变更，请重新打开后再保存。", Assert.Single(results, r => !r.Ok).Message);
        Assert.Equal([true, false, true, false], busy);
        var port = results[0].Ok ? 11001 : 11002;
        Assert.Equal(port, state.Port);
        Assert.Null(state.Running);

        var stored = await host.ReadServerSettingsAsync(mqtt, token);
        Assert.NotNull(stored.Original);
        Assert.Equal(port, BuiltInServiceSettings.Port(stored.Settings!));
        // 模拟已发布的运行状态。仅验证写盘和状态投影，不启动真实驱动或连接。
        state.SetRunning(true);
        // 旧确认框不得停止其他会话刚重新启动的实例。
        var rejected = await host.StopServerAsync(mqtt ? "mqtt" : "ua", token, state.ChangedAt!.Value.AddSeconds(-1));
        Assert.Equal((false, "服务已重新启动，请重新确认停止操作。"), rejected);
        Assert.True(state.Running);
        var since = state.ChangedAt;
        SetPort(stored.Settings!, 11003);
        var saved = await host.SaveServerSettingsAsync(mqtt, stored.Settings!, stored.Original, false, token);
        Assert.Equal((true, "保存的配置将在下次启动时生效。"), saved);
        Assert.Equal(port, state.Port);
        Assert.Equal(11003, state.PendingPort);
        Assert.True(state.Running);
        Assert.Equal(since, state.ChangedAt);
        Assert.False(state.IsBusy);
        Assert.False((await host.SaveServerSettingsAsync(mqtt, stored.Settings!, stored.Original, false, token)).Ok);
        var latest = await host.ReadServerSettingsAsync(mqtt, token);
        Assert.Equal(11003, BuiltInServiceSettings.Port(latest.Settings!));
        Assert.NotEqual(stored.Original, latest.Original);
        Assert.Equal((false, "服务已启动"), await host.SaveServerSettingsAsync(mqtt, latest.Settings!, latest.Original, true, token));
        Assert.Null(app.MqttService);
        Assert.Null(app.UaService);
    });

    /// <summary>跨协议对象、非法端口及已取消的请求均不能写文件。写入失败保留之前的端口和文件，随后可正常重试。</summary>
    [Fact]
    public Task FailedOrCancelledSaveLeavesThePreviousFileAndReleasesTheGate() => WithHostAsync(async (host, _) =>
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new MqttServiceData.Basics { Port = 0 };
        var cancelled = new CancellationToken(canceled: true);
        Assert.Equal("已取消操作", (await host.ReadServerSettingsAsync(true, cancelled)).Error);
        Assert.Equal((false, "已取消操作"), await host.SaveServerSettingsAsync(true, settings, null, false, cancelled));
        Assert.Equal((false, "已取消操作"), await host.StopServerAsync("mqtt", cancelled));
        Assert.Equal((false, "参数校验失败"), await host.SaveServerSettingsAsync(false, settings, null, false, token));
        Assert.Equal((false, "参数校验失败"), await host.SaveServerSettingsAsync(true, settings, null, false, token));
        Assert.False(File.Exists(WebPaths.MqttServerConfigPath));
        Assert.False(File.Exists(WebPaths.UaServerConfigPath));
        Assert.Null(host.MqttServer.Running);
        Assert.Null(host.UaServer.Running);
        Assert.Equal((false, "参数校验失败"), await host.SaveServerSettingsAsync(true, settings, null, true, token));
        Assert.Equal("参数校验失败", host.MqttServer.ErrorKey);
        Assert.Null(host.MqttServer.Port);

        settings.Port = 12001;
        Assert.True((await host.SaveServerSettingsAsync(true, settings, null, false, token)).Ok);
        var edit = await host.ReadServerSettingsAsync(true, token);
        var previous = await File.ReadAllTextAsync(WebPaths.MqttServerConfigPath, token);
        settings.Port = 12002;
        // Windows 允许继续读取，但禁止对目标文件原子替换，稳定复现保存阶段失败。
        using (File.Open(WebPaths.MqttServerConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failed = await host.SaveServerSettingsAsync(true, settings, edit.Original, false, token);
            Assert.Equal((false, "服务配置保存失败"), failed);
        }
        Assert.Equal(12001, host.MqttServer.Port);
        Assert.False(host.MqttServer.IsBusy);
        Assert.Equal(previous, await File.ReadAllTextAsync(WebPaths.MqttServerConfigPath, token));
        Assert.Single(Directory.GetFiles(WebPaths.ServerConfigPath));
        Assert.True((await host.SaveServerSettingsAsync(true, settings, edit.Original, false, token)).Ok);
        Assert.Equal(12002, host.MqttServer.Port);
        Assert.Equal((false, "服务未启动"), await host.StopServerAsync("mqtt", token));
        Assert.Equal((false, "未知服务"), await host.StopServerAsync("other", token));
        Assert.Equal((false, "未知服务"), await host.StartServerAsync("other"));
    });

    /// <summary>修改实际驱动配置，保证测试不会意外使用匿名对象而绕开类型检查。</summary>
    private static void SetPort(object settings, int port)
    {
        if (settings is MqttServiceData.Basics mqtt) mqtt.Port = port;
        else Assert.IsType<OpcUaServiceData.Basics>(settings).Port = port;
    }

    /// <summary>与现有 Web 回归使用相同的数据路径入口，每项用例独占临时目录并在释放 SQLite 后还原进程状态。</summary>
    private static async Task WithHostAsync(Func<DaqHostedService, AppStateService, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory("snet-builtin-service-");
        var dataDir = typeof(WebPaths).GetProperty(nameof(WebPaths.DataDir))!;
        var previous = WebPaths.DataDir;
        try
        {
            dataDir.SetValue(null, directory.FullName);
            using var db = new DbGate();
            var buffer = new LoggerBuffer();
            var state = new AppStateService(db, buffer);
            await using var runtimes = new DeviceRuntimeManager(buffer, state);
            await using var sampler = new MonitorSampler();
            using var host = new DaqHostedService(state, runtimes, sampler, buffer, NullLogger<DaqHostedService>.Instance);
            await check(host, state);
        }
        finally
        {
            dataDir.SetValue(null, previous);
            directory.Delete(recursive: true);
        }
    }
}
