using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Model.@event;
using SQLite;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>共享核心回归，使用内存数据库、模拟驱动和独立连接，不访问本机配置或真实设备。</summary>
public sealed class CoreReviewTests
{
    /// <summary>重命名只修改 SN 段，命名空间、类名、协议后缀不变，参数和文件名都能保留点号。</summary>
    [Theory]
    [InlineData("Mq", "line.01")]
    [InlineData("line.01", "Line.01")]
    [InlineData("Config", "Mq")]
    public void PluginRenamePreservesNamespaceAndProtocol(string before, string after)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string format = "Snet.Mq.Config.{0}.Mq.Config.json";
            var original = string.Format(format, before);
            var config = new PluginConfigModel
            {
                SN = original, ConfigPath = directory.FullName, Type = PluginType.Mq,
                Param = System.Text.Json.JsonSerializer.Serialize(new { SN = before })
            };
            Assert.True(config.CreateLocalConfig());
            Assert.Equal(before, config.DisplaySn);
            var target = config.GetConfigFileName(after, null);
            Assert.Equal(string.Format(format, after), target);
            Assert.True(config.Check(target, original));
            config.Param = System.Text.Json.JsonSerializer.Serialize(new { sn = after });
            Assert.True(config.UpdateSnAndFileName(target, original));
            Assert.Equal(after, config.DisplaySn);
            Assert.Equal(config.Param, File.ReadAllText(Path.Combine(directory.FullName, target)));
            Assert.Single(Directory.GetFiles(directory.FullName));
            Assert.False(config.Check("../outside", config.SN));
            Assert.DoesNotContain("DisplaySn", System.Text.Json.JsonSerializer.Serialize(config));
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>检查通过后另一请求抢先写入目标文件，不覆盖新文件，也不破坏原始配置。</summary>
    [Fact]
    public void ConfigRenameCannotOverwriteAnotherWriter()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var config = new PluginConfigModel { SN = "one.json", ConfigPath = directory.FullName, Param = "{}" };
            Assert.True(config.CreateLocalConfig());
            Assert.True(config.Check("two.json", "one.json"));
            var other = Path.Combine(directory.FullName, "two.json");
            File.WriteAllText(other, "fixture");
            Assert.False(config.UpdateSnAndFileName("two.json", "one.json"));
            Assert.Equal("one.json", config.SN);
            Assert.Equal("{}", File.ReadAllText(Path.Combine(directory.FullName, config.SN)));
            Assert.Equal("fixture", File.ReadAllText(other));
            Assert.Empty(Directory.EnumerateFiles(directory.FullName, "*.tmp"));
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>同一时间导入的记录按主键倒序分页，跨页读取应保持顺序且不重不漏。</summary>
    [Fact]
    public void EqualTimestampsUseStableAddressPageBoundaries()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<AddressModelCore>();
        db.InsertAll(Enumerable.Range(1, 5).Select(i => new AddressModelCore
        {
            Address = $"D{i}", AnotherName = $"点位{i}", Time = DateTime.UnixEpoch
        }));
        var gate = new object();
        var addresses = Enumerable.Range(1, 3)
            .SelectMany(page => AddressStore.Query<AddressModelCore>(db, gate, null, page, 2, out _, out _))
            .Select(row => row.Address);
        Assert.Equal(["D5", "D4", "D3", "D2", "D1"], addresses);
    }

    /// <summary>模拟测试连接正常打开、断开抛错，断开异常必须可见，实例仍应异步释放一次。</summary>
    [Fact]
    public async Task PluginTestDisposesEvenWhenDisconnectThrows()
    {
        var daq = new FakeDaq { CloseFailures = 1 };
        var method = typeof(PluginHandlerCore).GetMethod("ExecuteTestAsync", BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(IDaq));
        Func<IDaq, Task<OperateResult>> action = instance => instance.GetStatusAsync();
        var task = (Task<OperateResult>)method.Invoke(null, [daq, string.Empty, action])!;
        await Assert.ThrowsAsync<IOException>(() => task);
        Assert.Equal(1, daq.Opens);
        Assert.Equal(1, daq.Disposals);
    }

    /// <summary>取消已组包的订阅后，驱动可能清空传入地址，处理器不得再向下一次订阅返回已失效的缓存。</summary>
    [Fact]
    public async Task UnsubscribingRetiresOnlyTheCompletedPackedSubscription()
    {
        var config = new PluginConfigModel();
        await using var handler = new DqaHandler(config);
        var daq = new FakeDaq();
        GetCache<IDaq>(handler, "icoDaq")[config.Guid] = daq;
        var packed = GetCache<Address>(handler, "_packedAdd");
        var point = new AddressModelCore { Address = "D0", Length = 1 };
        packed[config.Guid] = point.AddressConvert();
        Assert.True((await handler.UnSubscribeAsync(config.Guid, point)).Status);
        Assert.Empty(packed);
        Assert.Equal(0, daq.Opens);
    }

    /// <summary>批量成功和部分失败都按实际成功的消息累计；空批次不触发连接或覆盖最后一次发送状态。</summary>
    [Fact]
    public async Task BatchProductionCountsOnlySuccessfulMessagesAndRetainsFailureStatus()
    {
        var config = new PluginConfigModel();
        await using var handler = MqHandler.CreateScoped(config);
        var mq = DispatchProxy.Create<IMq, CodeQualityTests.FakeMq>();
        GetCache<IMq>(handler, "icoMq")[config.Guid] = mq;
        var point = new AddressModelCore { Address = "D0", Topic = "Snet", SimplifyValue = true };
        var values = new Dictionary<IAddressModel, AddressValue>
        {
            [point] = new() { SN = point.Guid, AddressName = point.Address, ResultValue = 42, Quality = QualityType.Normal }
        };
        Assert.True((await handler.ProduceAsync(config.Guid, values)).Status);
        Assert.Equal(1, handler.SentCount);
        Assert.True(handler.LastSendSucceeded);
        // 已连接的插件也必须注册事件，随后复用同一实例时不能更换委托。
        var data = GetCache<EventHandlerAsync<EventDataResult>>(handler, "_dataHandlers")[config.Guid];
        var info = GetCache<EventHandlerAsync<EventInfoResult>>(handler, "_infoHandlers")[config.Guid];

        // 模拟一个插件给出空采样，其他点位仍应继续转发并纳入计数。
        values[new AddressModelCore { Address = "D1", Topic = "Snet" }] = null!;
        var result = await handler.ProduceAsync(config.Guid, values);
        Assert.False(result.Status);
        Assert.Same(data, GetCache<EventHandlerAsync<EventDataResult>>(handler, "_dataHandlers")[config.Guid]);
        Assert.Same(info, GetCache<EventHandlerAsync<EventInfoResult>>(handler, "_infoHandlers")[config.Guid]);
        Assert.Contains("D1", result.Message);
        Assert.Equal(2, handler.SentCount);
        Assert.False(handler.LastSendSucceeded);
        values.Clear();
        Assert.True((await handler.ProduceAsync(config.Guid, values)).Status);
        Assert.False(handler.LastSendSucceeded);
        Assert.Equal(2, handler.SentCount);
    }

    /// <summary>覆盖发布取消、缺失产物的替换失败及成功替换，三条路径均应保留正确的目录内容。</summary>
    [Fact]
    public void PluginReplacementPreservesLastCompleteOutput()
    {
        var method = typeof(PluginDownloadHandler).GetMethod("CommitOutput", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<string, string, CancellationToken, string?>>();
        var root = Directory.CreateTempSubdirectory("daq-publish-");
        try
        {
            var target = root.CreateSubdirectory("Fixture").FullName;
            var staging = Path.Combine(root.FullName, ".publish-fixture");
            var published = Path.Combine(target, "version.txt");
            File.WriteAllText(published, "old");
            Directory.CreateDirectory(staging);
            WriteRuntimeFiles(staging);
            Assert.Throws<IOException>(() => method(staging, target, CancellationToken.None));
            Assert.Equal("old", File.ReadAllText(published));
            WriteRuntimeFiles(target);
            Directory.Move(staging, staging + ".held");
            Assert.Throws<OperationCanceledException>(() => method(staging, target, new CancellationToken(true)));
            Assert.Equal("old", File.ReadAllText(published));
            Assert.ThrowsAny<IOException>(() => method(staging, target, CancellationToken.None));
            Assert.Equal("old", File.ReadAllText(published));
            Directory.Move(staging + ".held", staging);
            File.WriteAllText(Path.Combine(staging, "version.txt"), "new");
            var backup = method(staging, target, CancellationToken.None);
            Assert.NotNull(backup);
            Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "version.txt")));
            Assert.Equal("new", File.ReadAllText(published));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>同名目录或 ZIP 不代表插件产物。标志文件须匹配包名，且已有普通 ZIP 不得被插件下载覆盖。</summary>
    [Fact]
    public async Task PublishedArtifactsRequireMatchingRuntimeFilesAndProtectExistingZip()
    {
        var root = Directory.CreateTempSubdirectory("daq-artifact-");
        try
        {
            var directory = root.CreateSubdirectory("Fixture").FullName;
            var zip = directory + ".zip";
            Assert.False(PluginDownloadHandler.IsPublishedOutput(directory));
            File.WriteAllText(Path.Combine(directory, "Fixture.Runtime.dll"), "dll");
            Assert.False(PluginDownloadHandler.IsPublishedOutput(directory));
            WriteRuntimeFiles(directory);
            Assert.True(PluginDownloadHandler.IsPublishedOutput(directory));
            File.WriteAllText(zip, "unrelated");
            Assert.False(PluginDownloadHandler.IsPublishedArchive(zip));
            await using var handler = new PluginDownloadHandler(root.FullName);
            var compress = typeof(PluginDownloadHandler).GetMethod("ZipPackagesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .CreateDelegate<Func<List<string>, CancellationToken, Task<bool>>>(handler);
            Assert.False(await compress(["Fixture"], TestContext.Current.CancellationToken));
            Assert.Equal("unrelated", File.ReadAllText(zip));
            File.Delete(zip);
            Assert.True(await compress(["Fixture"], TestContext.Current.CancellationToken));
            Assert.True(PluginDownloadHandler.IsPublishedArchive(zip));
            Assert.True(await compress(["Fixture"], TestContext.Current.CancellationToken));
            var renamed = Path.Combine(root.FullName, "Other.zip");
            File.Move(zip, renamed);
            Assert.False(PluginDownloadHandler.IsPublishedArchive(renamed));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>按 dotnet publish 生成的类库命名规则创建最小检查样本，不包含可执行代码。</summary>
    private static void WriteRuntimeFiles(string directory)
    {
        File.WriteAllText(Path.Combine(directory, "Fixture.Runtime.dll"), "dll");
        File.WriteAllText(Path.Combine(directory, "Fixture.Runtime.deps.json"), "{}");
    }

    /// <summary>首次创建多层目录，刷新无数据或已取消时保留原缓存；损坏缓存可以重建。</summary>
    [Fact]
    public async Task PluginCacheKeepsLastSuccessOnEmptyRefreshAndCancellation()
    {
        var root = Directory.CreateTempSubdirectory("daq-cache-");
        try
        {
            var path = Path.Combine(root.FullName, "config", "ui", "PluginBrowseCache.json");
            var token = TestContext.Current.CancellationToken;
            Assert.Empty(await PluginBrowseHandler.ReadCacheAsync(path, token));
            List<PluginBrowseDataGridModel> data = [new() { PackName = "Fixture", Version = "1.0.0" }];
            Assert.True(await PluginBrowseHandler.SaveCacheAsync(path, data, token));
            var original = File.ReadAllBytes(path);
            Assert.False(await PluginBrowseHandler.SaveCacheAsync(path, [], token));
            Assert.False(await PluginBrowseHandler.SaveCacheAsync(path, [new()], token));
            data[0].Version = "2.0.0";
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                PluginBrowseHandler.SaveCacheAsync(path, data, new CancellationToken(true)));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal("1.0.0", Assert.Single(await PluginBrowseHandler.ReadCacheAsync(path, token)).Version);
            File.WriteAllText(path, "[{");
            Assert.Empty(await PluginBrowseHandler.ReadCacheAsync(path, token));
            Assert.True(await PluginBrowseHandler.SaveCacheAsync(path, data, token));
            Assert.Equal("2.0.0", Assert.Single(await PluginBrowseHandler.ReadCacheAsync(path, token)).Version);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>仅为当前测试取得独立处理器的缓存，避免注册全局插件或为测试扩大公开接口。</summary>
    /// <typeparam name="T">设备实例或已组包的地址。</typeparam>
    /// <param name="handler">本次测试独占的处理器。</param>
    /// <param name="field">处理器中待注入的缓存字段名。</param>
    /// <returns>测试结束后随处理器一并释放的真实缓存。</returns>
    private static ConcurrentDictionary<string, T> GetCache<T>(object handler, string field)
        => (ConcurrentDictionary<string, T>)handler.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(handler)!;
}
