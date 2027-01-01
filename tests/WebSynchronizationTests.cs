using static Snet.Iot.Daq.Tests.WebStateFixture;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Web.Components;
using Snet.Iot.Daq.Web.Components.Pages;
using Snet.Iot.Daq.Web.Components.Shared;
using Snet.Iot.Daq.Web.Services;
using Snet.Model.data;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Threading.Channels;
using System.IO;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>隔离 Web 宿主的数据目录，复现多电路并发编辑、旧命令与设备状态通知；不创建驱动或网络连接。</summary>
[Collection(nameof(WebBuiltInServiceTests))]
public sealed class WebSynchronizationTests
{
    /// <summary>访问原有组件的非公开事件，避免为测试公开页面操作入口。</summary>
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>用宿主的真实采样入口模拟两个静默设备。复用成员快照，合并同一秒的刷新，保留公开状态事件。</summary>
    [Fact]
    public Task ConsoleSharesIdleAndRunningDeviceRefreshes() => WithStateAsync(async (state, log) =>
    {
        await using var manager = new DeviceRuntimeManager(log, state);
        await using var sampler = new MonitorSampler();
        using var host = new DaqHostedService(state, manager, sampler, log,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DaqHostedService>.Instance);
        var sample = typeof(DaqHostedService).GetMethod("OnServiceSample", Instance)!
            .CreateDelegate<Action<MonitorSampler.MonitorSample>>(host);
        var snapshot = new MonitorSampler.MonitorSample(0, 0, 0);
        int renders = 0, notifications = 0;
        var subscribe = typeof(DeviceRuntimeManager).GetEvent("ConsoleStateChanged", Instance)!
            .GetAddMethod(true)!.CreateDelegate<Action<Action>>(manager);
        subscribe(() => renders++);
        manager.RuntimeStateChanged += _ => notifications++;

        sample(snapshot);
        Assert.Equal(0, renders);
        var empty = manager.Runtimes;
        state.ProjectDict.Add(new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "left" }));
        state.ProjectDict.Add(new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "right" }));
        await manager.SyncFromProjectsAsync(state);
        var devices = manager.Runtimes;
        Assert.Empty(empty);
        Assert.Equal(2, devices.Count());
        await manager.SyncFromProjectsAsync(state);
        Assert.Same(devices, manager.Runtimes);
        sample(snapshot);
        Assert.Equal(0, renders);

        // 空地址表走真实启动失败、重复失败和停止路径，不装载插件或连接设备。
        var first = devices.First();
        int before = notifications;
        await first.CollectAsync();
        await first.CollectAsync();
        Assert.Equal(before + 2, notifications);
        Assert.Equal(1, renders);
        await first.StopAsync();
        Assert.Equal(2, renders);

        // 固定记录器的累计值，不依赖机器速度或真实等待。两台设备只触发一次刷新。
        var running = typeof(DeviceRuntime).GetProperty(nameof(DeviceRuntime.IsRun))!;
        var timer = typeof(DeviceRuntime).GetField("_runtime", Instance)!;
        var elapsed = typeof(RuntimeSecondsRecorderHandler).GetField("_totalSeconds", Instance)!;
        foreach (var runtime in devices)
        {
            running.SetValue(runtime, true);
            elapsed.SetValue(timer.GetValue(runtime), 7d);
        }
        sample(snapshot);
        sample(snapshot);
        Assert.Equal(3, renders);
        elapsed.SetValue(timer.GetValue(first), 8d);
        sample(snapshot);
        Assert.Equal(4, renders);
        foreach (var runtime in devices) await runtime.StopAsync();
        sample(snapshot);
        Assert.Equal(6, renders);

        state.ProjectDict.Clear();
        await manager.SyncFromProjectsAsync(state);
        Assert.Empty(manager.Runtimes);
        sample(snapshot);
        Assert.Equal(6, renders);
    });

    /// <summary>一次批次处理异常不得结束整条消费任务。后续好点应恢复绿灯，记录恢复时长并继续消费。</summary>
    [Fact]
    public async Task ConsumerRecoversAfterBatchException()
    {
        var node = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        node.Details.Add(new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0" }));
        var changes = new List<string>();
        var logs = new List<string>();
        int batches = 0;
        await using var runtime = new DeviceRuntime(node,
            () => ++batches == 2 ? throw new InvalidOperationException("fixture batch") : null,
            logs.Add, device => changes.Add(device.CollectStatus), new LocalizationService(), new object());
        var queue = Channel.CreateBounded<EventDataResult>(3);
        typeof(DeviceRuntime).GetField("_dataChannel", Instance)!.SetValue(runtime, queue);
        for (int i = 0; i < 3; i++)
        {
            var data = new ConcurrentDictionary<string, AddressValue>
            {
                ["D0"] = new() { AddressName = "D0", Quality = Snet.Model.@enum.QualityType.Normal }
            };
            Assert.True(queue.Writer.TryWrite(new EventDataResult(true, "", data)));
        }
        queue.Writer.Complete();
        var consume = typeof(DeviceRuntime).GetMethod("ConsumeAsync", Instance)!
            .CreateDelegate<Func<CancellationToken, Task>>(runtime);
        await consume(TestContext.Current.CancellationToken);
        Assert.Equal(3, batches);
        Assert.Equal(["正常", "异常", "正常"], changes);
        Assert.True(runtime.LedGreen);
        Assert.False(runtime.LedRed);
        Assert.Contains(logs, entry => entry.Contains("fixture batch"));
        Assert.Contains(logs, entry => entry.Contains("00:00:"));
    }

    /// <summary>原配置启动失败后，同步相同配置保留失败提示。更换配置清除旧灯及时间，再次自动启动只记录新一轮结果。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfigurationRefreshResetsOnlyObsoleteState(bool wasRunning)
    {
        var plugin = new PluginConfigModel { Name = "fixture", SN = "opc" };
        var node = new ProjectTreeViewModelCore(plugin);
        await using var runtime = new DeviceRuntime(node, () => null, _ => { }, _ => { }, new LocalizationService(), new object());
        // 注入空版本索引，避免测试读取本机插件清单。空点表触发真实失败路径，不创建底层驱动。
        var apply = typeof(DeviceRuntime).GetMethod("ApplySettingsAsync", Instance)!
            .CreateDelegate<Func<IProjectTreeViewModel, IReadOnlySet<string>, IReadOnlyDictionary<string, string>, Task>>(runtime);
        var conflicts = new HashSet<string>();
        var versions = new Dictionary<string, string>();
        await apply(node, conflicts, versions);
        await runtime.CollectAsync();
        await apply(node, conflicts, versions);
        Assert.Equal("启动失败", runtime.CollectStatus);
        Assert.True(runtime.LedRed);

        // 设置确定的旧时长，避免依靠真实计时等待和网络设备构造自动重启场景。
        var timer = (RuntimeSecondsRecorderHandler)typeof(DeviceRuntime).GetField("_runtime", Instance)!.GetValue(runtime)!;
        typeof(RuntimeSecondsRecorderHandler).GetField("_totalSeconds", Instance)!.SetValue(timer, 42d);
        typeof(DeviceRuntime).GetProperty(nameof(DeviceRuntime.IsRun))!.SetValue(runtime, wasRunning);
        plugin.Param = "{}";
        await apply(node, conflicts, versions);
        Assert.False(runtime.IsRun);
        Assert.False(runtime.LedGreen);
        Assert.Equal(wasRunning, runtime.LedRed);
        Assert.Equal(wasRunning ? "启动失败" : "未采集", runtime.CollectStatus);
        Assert.Equal(wasRunning ? 0 : 42, runtime.CollectTimeSeconds);
        Assert.Equal("-", runtime.UpdateTime);
    }

    /// <summary>同一节点在不同会话可独立展开或选中，导入文件原有的默认值不被操作污染。</summary>
    [Fact]
    public void TreeSelectionAndExpansionArePerCircuit()
    {
        var first = new ProjectTreeState<IProjectTreeViewModel>();
        var second = new ProjectTreeState<IProjectTreeViewModel>();
        var one = new ProjectTreeViewModelCore("A", isExpanded: true);
        var two = new ProjectTreeViewModelCore("B");
        first.Selected = one;
        second.Selected = two;
        first.Toggle(one);
        first.SetExpanded(two, true);
        Assert.Same(one, first.Selected);
        Assert.Same(two, second.Selected);
        Assert.False(first.IsExpanded(one));
        Assert.True(first.IsExpanded(two));
        Assert.True(second.IsExpanded(one));
        Assert.False(second.IsExpanded(two));
        Assert.False(one.IsSelected);
        Assert.True(one.IsExpanded);
    }

    /// <summary>一个已经断线的页面抛出异常时，其他页面、设备同步与日志仍能收到完整通知。</summary>
    [Fact]
    public Task FailedSubscriberCannotSuppressOtherCircuits() => WithStateAsync(async (state, log) =>
    {
        state.EntityChanged += _ => throw new ObjectDisposedException("fixture");
        log.Changed += () => throw new ObjectDisposedException("fixture");
        int messages = 0;
        log.Changed += () => messages++;
        await using var manager = new DeviceRuntimeManager(log, state);
        var synced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.RuntimeStateChanged += _ => throw new ObjectDisposedException("fixture");
        manager.RuntimesChanged += () => throw new ObjectDisposedException("fixture");
        manager.RuntimesChanged += () => synced.TrySetResult();
        state.ProjectDict.Add(new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" }));
        state.NotifyProjectsChanged();
        await synced.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Single(manager.Runtimes);
        log.Push("data");
        log.Clear();
        Assert.Equal(2, messages);
    });

    /// <summary>软启写入必须匹配原设备，不能使用相同名称或相同 Guid 的后来替代节点。验证真实文件与成功日志。</summary>
    [Fact]
    public Task SoftStartPersistsOnlyTheRequestedInstance() => WithStateAsync(async (state, log) =>
    {
        var left = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        var right = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        state.ProjectDict.Add(left);
        state.ProjectDict.Add(right);
        Assert.Null(await state.SetSoftStartAsync(right, true));
        var saved = ProjectHandlerCore.GetConfig<ObservableCollection<IProjectTreeViewModel>>(WebPaths.ProjectConfigPath)!;
        Assert.False(saved[0].IsSoftStart);
        Assert.True(saved[1].IsSoftStart);
        Assert.False(left.IsSoftStart);
        Assert.True(right.IsSoftStart);
        state.ProjectDict[1] = new ProjectTreeViewModelCore(right.DaqDetails) { IsSoftStart = true };
        Assert.NotNull(await state.SetSoftStartAsync(right, false));
        Assert.True(state.ProjectDict[1].IsSoftStart);
        Assert.Contains("添加软启采集成功", Assert.Single(log.Snapshot()));
    });

    /// <summary>配置路径被目录占用时回滚原值，不调用整库重载，不输出成功或反向成功记录。</summary>
    [Fact]
    public Task SoftStartWriteFailureRollsBackInPlace() => WithStateAsync(async (state, log) =>
    {
        var device = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        state.ProjectDict.Add(device);
        Directory.CreateDirectory(WebPaths.ProjectConfigPath);
        Assert.NotNull(await state.SetSoftStartAsync(device, true));
        Assert.Same(device, Assert.Single(state.ProjectDict));
        Assert.False(device.IsSoftStart);
        Assert.DoesNotContain(log.Snapshot(), message => message.Contains("成功"));
    });

    /// <summary>先排队的编辑一旦落盘，后排队的导入不能按旧版本覆盖它。重新确认后同一文件仍可导入。</summary>
    [Fact]
    public Task QueuedImportRejectsStaleConfirmation() => WithStateAsync(async (state, _) =>
    {
        var device = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        state.ProjectDict.Add(device);
        var projects = ProjectHandlerCore.ParseImport("""[{"NodeType":"Describe","Name":"Line"}]""");
        await state.ConfigSaveGate.WaitAsync(TestContext.Current.CancellationToken);
        Task<string?> edit;
        Task<bool> import;
        try
        {
            edit = state.SetSoftStartAsync(device, true);
            import = state.ImportProjectsAsync(projects);
        }
        finally { state.ConfigSaveGate.Release(); }

        Assert.Null(await edit);
        Assert.False(await import);
        Assert.Same(device, Assert.Single(state.ProjectDict));
        Assert.True(device.IsSoftStart);
        Assert.True(await state.ImportProjectsAsync(projects));
        Assert.Equal("Line", Assert.Single(state.ProjectDict).Name);
    });

    /// <summary>导入替换先模拟文件写入失败，确认旧树、地址库和插件列表不变，再验证相同内容能成功重试并广播。</summary>
    [Fact]
    public Task FailedImportRetainsExistingRowsAndCanRetry() => WithStateAsync(async (state, log) =>
    {
        var old = new ProjectTreeViewModelCore("original");
        state.ProjectDict.Add(old);
        var incoming = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        var existing = new AddressModelCore { Address = "D0", AnotherName = "old", Length = 1 };
        var added = new AddressModelCore { Address = "D1", AnotherName = "new", Length = 1 };
        incoming.Details.Add(new ProjectDetailsTreeViewModelCore(existing));
        incoming.Details.Add(new ProjectDetailsTreeViewModelCore(added));
        var db = (DbGate)typeof(AppStateService).GetField("_dbGate", Instance)!.GetValue(state)!;
        AddressStore.Import<Snet.Iot.Daq.Web.Data.AddressModel>(db.Db, db.DbLock, [existing]);
        int reloads = 0;
        state.EntityChanged += kind => { if (kind == AppStateService.ChangeKind.Reload) reloads++; };
        Directory.CreateDirectory(WebPaths.ProjectConfigPath);
        Assert.False(await state.ImportProjectsAsync([incoming]));
        Assert.Same(old, Assert.Single(state.ProjectDict));
        Assert.Empty(state.AddressDict);
        Assert.Empty(state.PluginDict);
        Assert.Equal(existing.Guid, Assert.Single(db.QueryAddresses(null, 1, 10, out _)).Guid);
        Assert.Equal(0, reloads);

        Directory.Delete(WebPaths.ProjectConfigPath);
        Assert.True(await state.ImportProjectsAsync([incoming]));
        Assert.Same(incoming, Assert.Single(state.ProjectDict));
        Assert.Same(incoming.DaqDetails, Assert.Single(state.PluginDict.Values));
        Assert.Same(incoming.Details[1].AddressDetails, state.AddressDict[added.Guid]);
        Assert.Equal(2, db.QueryAddresses(null, 1, 10, out _).Count);
        Assert.Equal(1, reloads);
    });

    /// <summary>导入后被其他编辑器更新的地址应保留，补偿事务仅撤销未发生变化的新增行。</summary>
    [Fact]
    public Task ImportRollbackPreservesLaterEdits() => WithStateAsync((state, log) =>
    {
        var db = (DbGate)typeof(AppStateService).GetField("_dbGate", Instance)!.GetValue(state)!;
        AddressStore.Import<Snet.Iot.Daq.Web.Data.AddressModel>(db.Db, db.DbLock,
            [new AddressModelCore { Address = "D0", AnotherName = "old", Length = 1 },
             new AddressModelCore { Address = "D1", AnotherName = "new", Length = 1 }], out var added);
        var edited = Assert.Single(db.QueryAddresses("D0", 1, 10, out _));
        edited.Time = edited.Time.AddSeconds(1);
        edited.AnotherName = "updated";
        Assert.Equal(AddressStore.UpdateResult.Updated, AddressStore.Update(db.Db, db.DbLock, edited));
        Assert.Equal("D1", Assert.Single(AddressStore.RollbackImport(db.Db, db.DbLock, added)).Address);
        Assert.Equal("updated", Assert.Single(db.QueryAddresses(null, 1, 10, out _)).AnotherName);
        return Task.CompletedTask;
    });

    /// <summary>对真实项目页面批量新增 MQ 后立即删除一条，不重新点击设备。验证父链、另一地址的绑定及磁盘结果。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task NewMqBindingCanBeRemovedImmediately(bool bulk) => WithStateAsync(async (state, _) =>
    {
        var device = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        state.ProjectDict.Add(device);
        var mq = new PluginConfigModel { Name = "fixture", SN = "mqtt", Type = Snet.Model.@enum.PluginType.Mq };
        state.PluginDict[mq.Guid] = mq;
        foreach (string address in new[] { "D0", "D1" })
            device.Details.Add(new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = address, AnotherName = address }));
        var page = new ProjectSettingsPage();
        var type = page.GetType();
        await using var toast = new ToastService();
        type.GetProperty("AppState", Instance)!.SetValue(page, state);
        type.GetProperty("ToastSvc", Instance)!.SetValue(page, toast);
        type.GetProperty("Details", Instance)!.SetValue(page, new ProjectTreeState<IProjectDetailsTreeViewModel>());
        typeof(LocalizedComponentBase).GetProperty("Localization", Instance)!.SetValue(page, new LocalizationService());
        type.GetField("_selectedDevice", Instance)!.SetValue(page, device);
        var first = device.Details[0];
        if (bulk) type.GetMethod("AddAllMqAsync", Instance)!.Invoke(page, null);
        else type.GetMethod("AddMqAsync", Instance)!.Invoke(page, [first]);
        await (Task)type.GetMethod("ConfirmAddMqAsync", Instance)!.Invoke(page, null)!;
        var target = Assert.Single(first.Children);
        Assert.Same(first, target.Parent);
        type.GetMethod("ConfirmRemoveDetail", Instance)!.Invoke(page, [target]);
        await (Task)type.GetMethod("DoRemoveDetailAsync", Instance)!.Invoke(page, null)!;
        Assert.Empty(first.Children);
        Assert.Empty(first.SpecialData);
        var saved = ProjectHandlerCore.GetConfig<ObservableCollection<IProjectTreeViewModel>>(WebPaths.ProjectConfigPath)!;
        Assert.Empty(saved[0].Details[0].Children);
        Assert.Equal(bulk ? 1 : 0, saved[0].Details[1].Children.Count);
    });

    /// <summary>测试窗口使用确认时的连接，换参后不能执行；关闭重开后旧结果只更新有效配置，不覆盖新窗口。</summary>
    [Fact]
    public Task PluginTestKeepsItsConfirmedConnection() => WithStateAsync(async (state, _) =>
    {
        var page = new PluginSettingsPage();
        var type = page.GetType();
        await using var toast = new ToastService();
        type.GetProperty("AppState", Instance)!.SetValue(page, state);
        type.GetProperty("Toast", Instance)!.SetValue(page, toast);
        typeof(LocalizedComponentBase).GetProperty("Localization", Instance)!.SetValue(page, new LocalizationService());
        var open = type.GetMethod("OpenMqTest", Instance)!.CreateDelegate<Action<PluginConfigModel>>(page);
        var close = type.GetMethod("CloseTest", Instance)!.CreateDelegate<Action>(page);
        var run = type.GetMethod("RunTestAsync", Instance)!
            .CreateDelegate<Func<Func<PluginConfigModel, Task<OperateResult>>, string, string, Task>>(page);
        var plugin = new PluginConfigModel { Type = Snet.Model.@enum.PluginType.Mq, Param = "first" };
        state.PluginDict[plugin.Guid] = plugin;
        var completed = new TaskCompletionSource<OperateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, broadcasts = 0;
        PluginConfigModel? used = null;
        state.EntityChanged += kind => { if (kind == AppStateService.ChangeKind.PluginStatus) broadcasts++; };
        Task<OperateResult> Execute(PluginConfigModel config)
        {
            calls++;
            used = config;
            return completed.Task;
        }

        open(plugin);
        plugin.Param = "current";
        await run(Execute, "生产成功", "生产失败").WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(0, calls);
        open(plugin);
        var first = run(Execute, "生产成功", "生产失败");
        await run(Execute, "生产成功", "生产失败").WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        Assert.NotSame(used, plugin);
        Assert.Equal("current", used!.Param);
        close();
        open(plugin);
        completed.SetResult(OperateResult.CreateSuccessResult("fixture"));
        await first;
        Assert.True(plugin.Status);
        Assert.Equal(1, broadcasts);
        Assert.NotNull(type.GetField("_testSnapshot", Instance)!.GetValue(page));
        Assert.Null(type.GetField("_testResult", Instance)!.GetValue(page));
    });

    /// <summary>两个编辑器打开相同配置后，第一个保存的 WebApi 端口与组包选项不能被旧确认覆盖。</summary>
    [Fact]
    public Task StaleOptionsAndVerificationAreRejected() => WithStateAsync(async (state, _) =>
    {
        var plugin = new PluginConfigModel { Name = "fixture", SN = "opc", Param = "new" };
        state.PluginDict[plugin.Guid] = plugin;
        var method = typeof(AppStateService).GetMethod("SavePluginOptionsAsync", Instance)!;
        var save = method.CreateDelegate<Func<PluginConfigModel, Func<PluginConfigModel, bool>, Task<string?>>>(state);
        var original = plugin.WebApi;
        Assert.Null(await save(plugin, value =>
        {
            value.WebApi = new WAModel("127.0.0.1", 8080, false);
            return true;
        }));
        Assert.NotNull(await save(plugin, value =>
        {
            if (!ReferenceEquals(original, value.WebApi)) return false;
            value.WebApi = null;
            return true;
        }));
        Assert.Equal(8080, plugin.WebApi!.Port);
        var verify = typeof(AppStateService).GetMethod("SetPluginStatusAsync", Instance)!
            .CreateDelegate<Func<PluginConfigModel, string, bool, Task<bool?>>>(state);
        Assert.Null(await verify(plugin, "old", true));
        Assert.False(plugin.Status);
        Assert.True(await verify(plugin, "new", true));
        Assert.False(await verify(plugin, "new", true));
        state.PluginDict[plugin.Guid] = new PluginConfigModel { Guid = plugin.Guid, Param = "new" };
        Assert.Null(await verify(plugin, "new", false));
        Assert.True(plugin.Status);
    });
}
