using Snet.Iot.Daq.Core.services;
using Snet.Iot.Daq.tray;
using Snet.Iot.Daq.viewModel;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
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
        object settings = BuiltInServiceSettings.Read(mqtt, mqtt ? """{"Port":1884}""" : """{"Port":4841}""");
        int original = mqtt ? 1884 : 4841;
        state.SetConfiguration(true, BuiltInServiceSettings.Port(settings));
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
        state.SetConfiguration(true, BuiltInServiceSettings.Port(settings));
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
        var settings = BuiltInServiceSettings.Read(mqtt, null);
        Assert.Equal(mqtt ? new MqttServiceData.Basics().Port : new OpcUaServiceData.Basics().Port, BuiltInServiceSettings.Port(settings));
        Assert.Throws<InvalidDataException>(() => BuiltInServiceSettings.Read(mqtt, "null"));
        Assert.Throws<JsonException>(() => BuiltInServiceSettings.Read(mqtt, "{"));
        Assert.Throws<JsonException>(() => BuiltInServiceSettings.Read(mqtt, " "));
    }

    /// <summary>旧版 UA 配置没有声明设备所有权时仍由采集通道负责释放，显式设置则保持用户选择。</summary>
    [Fact]
    public void UaSettingsRetainExplicitDeviceOwnership()
    {
        var legacy = Assert.IsType<OpcUaServiceData.Basics>(BuiltInServiceSettings.Read(false, """{"Port":4840}"""));
        var explicitOwner = Assert.IsType<OpcUaServiceData.Basics>(BuiltInServiceSettings.Read(false, """{"CloseDaqOnStop":true}"""));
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

    /// <summary>不允许无效配置覆盖可用文件，匿名认证不会被误判为缺少用户名。</summary>
    [Fact]
    public void BothHostsValidateProtocolSettingsBeforeCommit()
    {
        var mqtt = new MqttServiceData.Basics { MaxNumber = 0 };
        Assert.Throws<InvalidDataException>(() => BuiltInServiceSettings.Validate(mqtt));
        var ua = new OpcUaServiceData.Basics { Tag = " ", Password = null };
        Assert.Throws<InvalidDataException>(() => BuiltInServiceSettings.Validate(ua));
        ua.Tag = "UA";
        Assert.Throws<InvalidDataException>(() => BuiltInServiceSettings.Validate(ua));
        ua.AType = Snet.Opc.core.Data.AuType.Anonymous;
        BuiltInServiceSettings.Validate(ua);
    }

    /// <summary>防止编辑器将越界端口写回磁盘，同时允许用户打开旧文件修正原值。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PortValidationAllowsCorrectionBeforeSaving(bool mqtt)
    {
        foreach (int port in new[] { -1, 0, 1, 65535, 65536 })
        {
            var settings = BuiltInServiceSettings.Read(mqtt, $$"""{"Port":{{port}}}""");
            Assert.Equal(port, BuiltInServiceSettings.Port(settings));
            if (port is < 1 or > 65535)
                Assert.Throws<InvalidDataException>(() => BuiltInServiceSettings.Validate(settings));
            else
                BuiltInServiceSettings.Validate(settings);
        }
    }

    /// <summary>并发请求只能有一个占用同一协议。整个操作期间显示进度，结束后按最新运行状态更新操作。</summary>
    [Fact]
    public void SharedStateAllowsOneConcurrentOperationPerService()
    {
        var state = new BuiltInServiceState(mqtt: true);
        int accepted = 0;
        Parallel.For(0, 256, _ =>
        {
            if (state.TryBegin()) Interlocked.Increment(ref accepted);
        });
        Assert.Equal(1, accepted);
        Assert.Equal("正在处理", state.ActionKey);
        Assert.Equal("正在处理", state.DetailActionKey);
        state.SetRunning(true);
        Assert.Equal("已启动", state.StatusKey);
        Assert.Equal("正在处理", state.ActionKey);
        state.End();
        Assert.Equal("停止", state.ActionKey);
        Assert.Equal("停止服务", state.DetailActionKey);
        Assert.True(state.TryBegin());
        state.SetRunning(false, "服务端停止失败");
        state.End();
        Assert.Equal("停止失败", state.StatusKey);
        Assert.Equal("重试", state.ActionKey);
        Assert.Equal("重试启动", state.DetailActionKey);
    }

    /// <summary>不同语言的 Web 会话与本地托盘读取同一状态时，错误、待生效端口及提示分别按需翻译。</summary>
    [Fact]
    public void SharedStateRendersEachLanguageWithoutMutatingTheService()
    {
        var state = new BuiltInServiceState(mqtt: true);
        Assert.Equal("EN:未配置", state.PortText(key => "EN:" + key));
        Assert.Equal("未配置", state.PortText(key => key));
        state.SetConfiguration(true, 1883);
        state.SetRunning(false, "监听端口已被占用");
        state.SetConfiguration(true, 1884);
        Parallel.For(0, 256, index =>
        {
            string prefix = index % 2 == 0 ? "EN:" : "中文:";
            string Translate(string key) => prefix + key;
            Assert.Equal(prefix + "端口 1883 已被占用", state.FailureText(Translate));
            Assert.Equal(prefix + "端口 1884 将在下次启动时生效。", state.FailureHint(Translate));
        });
        Assert.Equal("监听端口已被占用", state.ErrorKey);
        state.SetRunning(true);
        state.SetConfiguration(true, 1885);
        Assert.Equal("1884", state.PortText(key => key));
        Assert.Equal("EN:端口 1885 将在下次启动时生效。", state.PendingHint(key => "EN:" + key));
        Assert.Equal("端口 1885 将在下次启动时生效。", state.PendingHint(key => key));
    }

    /// <summary>宿主在驱动启动前或启动返回后发起退出时，均不得发布候选实例，退订必须先于释放。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationReleasesUnpublishedInstance(bool cancelBeforeStart)
    {
        var service = new FakeDaq();
        int detached = 0;
        string? result = await BuiltInServiceLifecycle.StartAsync(service, new BuiltInServiceState(false), () =>
        {
            Assert.Equal(0, service.Disposals);
            detached++;
        }, () => service.Opens > 0, new CancellationToken(cancelBeforeStart));
        Assert.Equal("已取消操作", result);
        Assert.Equal(cancelBeforeStart ? 0 : 1, service.Opens);
        Assert.Equal(1, detached);
        Assert.Equal(1, service.Disposals);
    }

    /// <summary>成功启动后由宿主持有驱动。正常停止或关闭异常均由公共逻辑释放一次，不需连接真实服务。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuccessfulStartTransfersOwnershipUntilStop(bool closeFails)
    {
        var service = new FakeDaq { CloseFailures = closeFails ? 1 : 0 };
        bool detached = false;
        Assert.Null(await BuiltInServiceLifecycle.StartAsync(service, new BuiltInServiceState(true),
            () => detached = true, () => false, TestContext.Current.CancellationToken));
        Assert.False(detached);
        Assert.Equal(1, service.Opens);
        Assert.Equal(0, service.Disposals);
        if (closeFails) await Assert.ThrowsAsync<IOException>(() => BuiltInServiceLifecycle.StopAsync(service));
        else Assert.True(await BuiltInServiceLifecycle.StopAsync(service));
        Assert.Equal(1, service.Disposals);
    }

    /// <summary>使用真实 WPF 绑定读取派生显示属性，确保保存、重试及状态变化后能更新原有控件。</summary>
    [Fact]
    public async Task WpfBindingsReflectSharedStateChanges()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var state = new ConsoleServiceState(mqtt: false);
                TextBlock Bind(string property)
                {
                    var target = new TextBlock();
                    target.SetBinding(TextBlock.TextProperty, new Binding(property) { Source = state });
                    return target;
                }
                var port = Bind(nameof(state.PortText));
                var pending = Bind(nameof(state.PendingHint));
                var failure = Bind(nameof(state.FailureText));
                var action = Bind(nameof(state.ActionText));
                Assert.Equal(App.Translate("未配置"), port.Text);
                state.SetConfiguration(true, 4840);
                state.SetRunning(true);
                Assert.Equal(App.Translate("停止"), action.Text);
                state.SetConfiguration(true, 4841);
                Assert.Equal("4840", port.Text);
                Assert.Contains("4841", pending.Text);
                state.SetRunning(null);
                Assert.Equal("4841", port.Text);
                Assert.True(string.IsNullOrEmpty(pending.Text));
                state.SetRunning(false, "监听端口已被占用");
                Assert.Contains("4841", failure.Text);
                Assert.Equal(App.Translate("重试"), action.Text);
                state.SetRunning(true);
                Assert.True(string.IsNullOrEmpty(failure.Text));
                completed.SetResult();
            }
            catch (Exception ex) { completed.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }
}
