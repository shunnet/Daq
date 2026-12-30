using Snet.Iot.Daq.tray;
using Snet.Iot.Daq.viewModel;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>隔离验证服务状态和端口读取。使用内存中的驱动配置，不创建控制台、写入文件或监听网络端口。</summary>
public sealed class ConsoleServiceStateTests
{
    /// <summary>两个服务共享界面时保持独立的操作状态。取消首次启动不能虚构配置或状态变化时间。</summary>
    [Fact]
    public void CancellingFirstEditReleasesOnlyTheSelectedService()
    {
        var mqtt = new ConsoleServiceState(mqtt: true);
        var ua = new ConsoleServiceState(mqtt: false);
        Assert.Equal(("MQTT", "service:mqtt"), (mqtt.Name, mqtt.Id));
        Assert.Equal(("OPC UA", "service:ua"), (ua.Name, ua.Id));
        var changes = new List<string?>();
        mqtt.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.True(mqtt.TryBegin());
        Assert.False(mqtt.TryBegin());
        Assert.True(ua.TryBegin());
        mqtt.End();
        Assert.False(mqtt.IsBusy);
        Assert.True(ua.IsBusy);
        ua.End();
        Assert.False(mqtt.HasConfiguration);
        Assert.Null(mqtt.Running);
        Assert.Null(mqtt.ChangedAt);
        Assert.Null(mqtt.Port);
        Assert.Null(mqtt.PendingPort);
        Assert.Null(mqtt.Error);
        Assert.Equal(2, changes.Count(key => key == nameof(mqtt.IsBusy)));
        Assert.Equal(2, changes.Count(key => key == nameof(mqtt.ActionText)));
        Assert.DoesNotContain(nameof(mqtt.Running), changes);
    }

    /// <summary>加载和编辑分别使用实际协议的端口；未提交的编辑值不会替换显示中的监听端口。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavedPortTakesEffectOnlyOnTheNextStart(bool mqtt)
    {
        var state = new ConsoleServiceState(mqtt);
        object settings = ConsoleModel.ReadServiceSettings(mqtt, mqtt ? """{"Port":1884}""" : """{"Port":4841}""");
        int original = mqtt ? 1884 : 4841;
        state.SetConfiguration(true, ConsoleModel.ServicePort(settings));
        Assert.True(state.HasConfiguration);
        Assert.Equal(original, state.Port);
        Assert.Null(state.ChangedAt);
        state.SetRunning(true);
        DateTime? started = state.ChangedAt;
        Assert.NotNull(started);

        if (settings is MqttServiceData.Basics broker) broker.Port++;
        else ((OpcUaServiceData.Basics)settings).Port++;
        Assert.Equal(original, state.Port);
        Assert.Null(state.PendingPort);
        state.SetConfiguration(true, ConsoleModel.ServicePort(settings));
        Assert.Equal(original, state.Port);
        Assert.Equal(original + 1, state.PendingPort);
        state.SetConfiguration(true, original);
        Assert.Null(state.PendingPort);
        Assert.Equal(started, state.ChangedAt);

        state.SetConfiguration(true, original + 1);
        state.SetRunning(null);
        Assert.Null(state.Running);
        Assert.Null(state.PendingPort);
        Assert.Equal(original + 1, state.Port);
        state.SetRunning(true);
        Assert.True(state.Running);
        Assert.Equal(original + 1, state.Port);
        Assert.Null(state.PendingPort);
    }

    /// <summary>首次交互启动允许使用驱动的默认参数，已有文件无法解析时不得改用默认端口启动。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidConfigurationNeverFallsBackToDefaultSettings(bool mqtt)
    {
        var settings = ConsoleModel.ReadServiceSettings(mqtt, null);
        Assert.Equal(mqtt ? new MqttServiceData.Basics().Port : new OpcUaServiceData.Basics().Port, ConsoleModel.ServicePort(settings));
        Assert.Throws<InvalidDataException>(() => ConsoleModel.ReadServiceSettings(mqtt, "null"));
        Assert.Throws<JsonException>(() => ConsoleModel.ReadServiceSettings(mqtt, "{"));
        Assert.Throws<JsonException>(() => ConsoleModel.ReadServiceSettings(mqtt, " "));
    }

    /// <summary>旧版 UA 配置没有声明设备所有权时仍由采集通道负责释放，显式设置则保持用户选择。</summary>
    [Fact]
    public void UaSettingsRetainExplicitDeviceOwnership()
    {
        var legacy = Assert.IsType<OpcUaServiceData.Basics>(ConsoleModel.ReadServiceSettings(false, """{"Port":4840}"""));
        var explicitOwner = Assert.IsType<OpcUaServiceData.Basics>(ConsoleModel.ReadServiceSettings(false, """{"CloseDaqOnStop":true}"""));
        Assert.False(legacy.CloseDaqOnStop);
        Assert.True(explicitOwner.CloseDaqOnStop);
    }

    /// <summary>失败原因可以更新，重复失败不重置时间。重试成功后首次状态通知即能读取完整一致的结果。</summary>
    [Fact]
    public void RetryClearsTheErrorAndPublishesOneCoherentTransition()
    {
        var state = new ConsoleServiceState(mqtt: false);
        state.SetConfiguration(true, null);
        state.SetRunning(false, "OPC UA 配置无效");
        Assert.True(state.HasConfiguration);
        Assert.False(state.Running);
        Assert.Null(state.Port);
        Assert.NotNull(state.Error);
        DateTime? failed = state.ChangedAt;
        Assert.NotNull(failed);
        var changes = new List<string?>();
        state.PropertyChanged += (_, e) =>
        {
            changes.Add(e.PropertyName);
            if (e.PropertyName != nameof(state.Running)) return;
            Assert.True(state.Running);
            Assert.Null(state.Error);
            Assert.Equal(4840, state.Port);
            Assert.Null(state.PendingPort);
        };
        state.SetRunning(false, "OPC UA 服务启动失败");
        Assert.Equal(failed, state.ChangedAt);
        Assert.Single(changes, name => name == nameof(state.Error));
        Assert.Contains(nameof(state.FailureText), changes);
        Assert.DoesNotContain(nameof(state.Running), changes);
        state.SetConfiguration(true, 4840);
        state.SetRunning(true);
        Assert.Contains(nameof(state.ChangedAt), changes);
        Assert.Contains(nameof(state.Running), changes);
        Assert.Contains(nameof(state.Port), changes);
    }

    /// <summary>修改待重试端口不应改写历史冲突，成功后恢复停止命令并清除错误信息。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RetryTracksTheFailedPortIndependentlyOfTheSavedPort(bool mqtt)
    {
        var state = new ConsoleServiceState(mqtt);
        state.SetConfiguration(true, 4840);
        state.SetRunning(false, "监听端口已被占用");
        var original = state.FailureText;
        Assert.Contains("4840", original);
        Assert.Equal(TrayAction.StartService, state.ToggleAction);
        state.SetConfiguration(true, 4890);
        Assert.Equal(original, state.FailureText);
        Assert.Contains("4890", state.FailureHint);
        Assert.Null(state.PendingPort);
        state.SetRunning(false, "监听端口已被占用");
        Assert.Contains("4890", state.FailureText);
        Assert.DoesNotContain("4840", state.FailureText);
        state.SetRunning(true);
        Assert.Equal(TrayAction.StopService, state.ToggleAction);
        Assert.Null(state.FailureText);
        Assert.Equal(4890, state.Port);
        state.SetRunning(null);
        Assert.Equal(TrayAction.StartService, state.ToggleAction);
    }

    /// <summary>驱动错误只投影为可翻译的提示词条，包括未知错误。不得把原消息中的连接信息带到界面。</summary>
    [Theory]
    [InlineData(true, "SocketException: Address already in use", "监听端口已被占用")]
    [InlineData(false, "BadCertificateInvalid", "服务证书异常")]
    [InlineData(false, "Cannot assign requested address", "无法绑定监听地址或端口")]
    [InlineData(true, "Unknown", "MQTT 服务启动失败")]
    [InlineData(false, "Unknown", "OPC UA 服务启动失败")]
    public void DriverMessagesNeverBecomeDisplayText(bool mqtt, string message, string expected)
    {
        var state = new ConsoleServiceState(mqtt);
        string key = state.StartError(message + "\r\nPassword=test-only-secret");
        Assert.Equal(expected, key);
        state.SetRunning(false, key);
        Assert.DoesNotContain("test-only-secret", state.Error);
    }
}
