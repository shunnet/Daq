using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.@enum;
using System.IO;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Web.Components.Pages;
using Snet.Iot.Daq.Web.Services;
using System.Reflection;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>Web 页面与后台同步回归，使用内存项目树，不启动驱动、网络服务或浏览器。</summary>
public sealed class WebReviewTests
{
    /// <summary>访问 Razor 生成的页面注入属性及事件处理器，不为测试扩大页面的公开接口。</summary>
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>允许标准单包目录，拒绝父目录、跨类别、旧安装和临时目录，整个用例仅在独占临时目录内操作。</summary>
    [Fact]
    public void PluginPathsMustBelongToThisInstallation()
    {
        var root = Directory.CreateTempSubdirectory("snet-plugin-path-");
        try
        {
            var lib = root.CreateSubdirectory("lib");
            var daq = lib.CreateSubdirectory("daq");
            var package = daq.CreateSubdirectory("Snet.Sim").FullName;
            Assert.True(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, package));
            Assert.True(PluginDirectory.IsPackage(lib.FullName, PluginType.Mq, Path.Combine(lib.FullName, "mq", "Snet.Mqtt")));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Mq, package));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, daq.FullName));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, Path.Combine(package, "child")));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, Path.Combine(daq.FullName, ".upload-tmp-1")));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, Path.Combine(root.FullName, "other", "Snet.Sim")));
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, Path.Combine(package, "..", "other")));
            var file = Path.Combine(daq.FullName, "other");
            File.WriteAllText(file, "fixture");
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, file));
            // 未开启开发人员模式的 Windows 需要额外权限创建链接，不能为测试提升权限。
            var link = Path.Combine(daq.FullName, "linked");
            try { Directory.CreateSymbolicLink(link, package); }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
            // CreateSymbolicLink 在部分 Windows 版本通过 IOException 报告 ERROR_PRIVILEGE_NOT_HELD。
            catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314) { return; }
            Assert.False(PluginDirectory.IsPackage(lib.FullName, PluginType.Daq, link));
        }
        finally { root.Delete(recursive: true); }
    }

    /// <summary>等到新的设备数量、地址快照和清理结果全部可见，刷新才可以报告完成。</summary>
    [Fact]
    public async Task RefreshIncludesDeviceChangesAndRemovals()
    {
        using var db = new DbGate();
        var logger = new LoggerBuffer();
        var state = new AppStateService(db, logger);
        await using var manager = new DeviceRuntimeManager(logger, state);
        var project = new ProjectTreeViewModelCore("测试");
        state.ProjectDict.Add(project);
        var node = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" }) { Parent = project };
        project.Children.Add(node);
        await manager.SyncFromProjectsAsync(state);
        var runtime = Assert.Single(manager.Runtimes);
        Assert.False(runtime.IsRun);

        node.Details.Add(new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = "D0" }));
        await Task.WhenAll(manager.SyncFromProjectsAsync(state), manager.SyncFromProjectsAsync(state));
        Assert.Same(runtime, Assert.Single(manager.Runtimes));
        Assert.Equal(1, runtime.AddressCount);

        project.Children.Clear();
        await manager.SyncFromProjectsAsync(state);
        Assert.Empty(manager.Runtimes);
    }

    /// <summary>全选与反选仅作用于筛选后的可见页，保留其他页的独立勾选状态。</summary>
    [Fact]
    public void PluginSelectionIsLimitedToFilteredPage()
    {
        var page = new PluginBrowsePage();
        var type = page.GetType();
        var rows = Enumerable.Range(1, 117).Select(n => new PluginBrowseDataGridModel { PackName = $"Test.{n:D3}" }).ToList();
        type.GetField("_all", Instance)!.SetValue(page, rows);
        type.GetMethod("ShowPage", Instance)!.Invoke(page, [2]);
        type.GetMethod("SelectAll", Instance)!.Invoke(page, null);
        Assert.Equal(rows.Skip(50).Take(50), rows.Where(row => row.IsSelected));
        type.GetMethod("FilterPlugins", Instance)!.Invoke(page, ["test.071"]);
        type.GetMethod("InverseSelection", Instance)!.Invoke(page, null);
        Assert.False(rows[70].IsSelected);
        Assert.Equal(49, rows.Count(row => row.IsSelected));
        type.GetMethod("FilterPlugins", Instance)!.Invoke(page, ["missing"]);
        type.GetMethod("SelectAll", Instance)!.Invoke(page, null);
        Assert.Equal(49, rows.Count(row => row.IsSelected));
    }

    /// <summary>实际页面切换每页条数后必须返回新页长，删除末页最后一条后应回退且保持页长。</summary>
    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(200)]
    public void DetailPageSizeTracksSelectionAndShrinkingList(int size)
    {
        using var db = new DbGate();
        var page = new ProjectSettingsPage();
        var type = page.GetType();
        type.GetProperty("AppState", Instance)!.SetValue(page, new AppStateService(db, new LoggerBuffer()));
        var index = type.GetField("_detailPage", Instance)!;
        var read = type.GetMethod("ReadDetailPage", Instance)!;
        var node = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        for (int i = 0; i <= size; i++)
            node.Details.Add(new ProjectDetailsTreeViewModelCore(new AddressModelCore { Address = $"D{i}" }));
        object?[] args = [node, null];

        index.SetValue(page, 3);
        type.GetMethod("ChangeDetailPageSize", Instance)!.Invoke(page, [size]);
        Assert.Equal(1, index.GetValue(page));
        Assert.Equal(size, Assert.IsType<List<IProjectDetailsTreeViewModel>>(read.Invoke(page, args)).Count);
        Assert.Equal(size + 1, args[1]);
        index.SetValue(page, 2);
        Assert.Same(node.Details[size], Assert.Single(Assert.IsType<List<IProjectDetailsTreeViewModel>>(read.Invoke(page, args))));
        node.Details.RemoveAt(size);
        Assert.Equal(size, Assert.IsType<List<IProjectDetailsTreeViewModel>>(read.Invoke(page, args)).Count);
        Assert.Equal(1, index.GetValue(page));
    }

    /// <summary>同键并发只输出一次，连续带变化参数的消息也不能使设备的去重表无限增长。</summary>
    [Fact]
    public async Task DeviceLogThrottlingIsAtomicAndBounded()
    {
        int written = 0;
        var node = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "fixture", SN = "opc" });
        await using var runtime = new DeviceRuntime(node, () => null, _ => Interlocked.Increment(ref written),
            _ => { }, new LocalizationService(), new object());
        var log = typeof(DeviceRuntime).GetMethod("ThrottledLog", Instance)!.CreateDelegate<Action<string, string>>(runtime);
        Parallel.For(0, 32, _ => log("消息", "重复"));
        Assert.Equal(1, written);
        for (int i = 0; i < 5000; i++)
            log("消息", $"唯一 {i}");
        var retained = Assert.IsType<HashSet<string>>(typeof(DeviceRuntime).GetField("_recentLogs", Instance)!.GetValue(runtime));
        Assert.InRange(retained.Count, 1, 2048);
    }
}
