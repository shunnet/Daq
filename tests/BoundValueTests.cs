using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.@enum;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>验证高频读写仍使用原属性键，不改变界面通知、配置序列化和运行时绑定。</summary>
public sealed class BoundValueTests
{
    /// <summary>从两端派生模型经基类和接口访问同一属性。重复赋值不通知，允许扩展参数从有值恢复为空。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddressAndPluginKeepTheSameContract(bool desktop)
    {
        AddressModelCore point = desktop ? new Snet.Iot.Daq.data.AddressModel() : new Web.Data.AddressModel();
        Assert.Null(point.Address);
        Assert.Null(point.AnotherName);
        Assert.False(point.SimplifyValue);
        var plugin = new PluginConfigModel { Type = PluginType.Mq };
        var changes = new List<string?>();
        point.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        plugin.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        for (int i = 0; i < 2; i++)
        {
            point.Address = "D1";
            point.AnotherName = "温度";
            point.Topic = "line1";
            point.SimplifyValue = true;
            point.ExpandParam = "[]";
            plugin.Name = "test";
            plugin.SN = "test.bus.Mq.Config.json";
        }
        point.ExpandParam = null;
        Assert.Equal(["Address", "AnotherName", "Topic", "SimplifyValue", "ExpandParam",
            "Name", "SN", "DisplaySn", "ExpandParam"], changes);
        Assert.Null(point.Convert().AddressExtendParam);
        Assert.Equal("bus", plugin.DisplaySn);
        Assert.Equal("test", JsonSerializer.SerializeToElement(plugin).GetProperty("Name").GetString());
        var saved = JsonSerializer.Serialize(point);
        var restored = JsonSerializer.Deserialize<AddressModelCore>(saved)!;
        Assert.Equal("D1", restored.Address);
        Assert.Equal("温度", restored.AnotherName);
        Assert.True(restored.SimplifyValue);
        Assert.Equal("line1", restored.Topic);
        Assert.Null(restored.ExpandParam);
    }

    /// <summary>同一地址上按原遍历顺序保留首个同标识目标。无转发的地址仍在采集表内，环路不得重复收集。</summary>
    [Fact]
    public void BindingMapPreservesFirstTargetAndStandalonePoints()
    {
        var a = new AddressModelCore { Address = "D0" };
        var b = new AddressModelCore { Address = "D1" };
        var parent = new ProjectDetailsTreeViewModelCore(a);
        var original = new PluginConfigModel { Name = "test", SN = "test.a.Mq.Config.json" };
        var other = new PluginConfigModel { Name = "test", SN = "test.b.Mq.Config.json" };
        var copy = original.ConnectionSnapshot();
        parent.Children.Add(new ProjectDetailsTreeViewModelCore(copy));
        parent.Children.Add(new ProjectDetailsTreeViewModelCore(other));
        parent.Children.Add(new ProjectDetailsTreeViewModelCore(original));
        parent.Children.Add(parent);
        var bindings = ProjectHandlerCore.ToAddressMqDictionary([parent, new ProjectDetailsTreeViewModelCore(b)]);
        Assert.Equal(2, bindings.Count);
        Assert.Empty(bindings[b]);
        Assert.Collection(bindings[a], first => Assert.Same(original, first), second => Assert.Same(other, second));
    }

    /// <summary>复用已经建立的实例，不将 JIT 和测试断言的成本混入热路径，防止逐次创建属性表达式。</summary>
    [Fact]
    public void ReadingBoundValuesDoesNotAllocatePerAccess()
    {
        var point = new AddressModelCore { Address = "D0", AnotherName = "电流", Topic = "A", SimplifyValue = true };
        var plugin = new PluginConfigModel { Name = "MQ" };
        int Read() => point.Address.Length + point.AnotherName.Length + plugin.Name.Length +
            point.Topic.Length + (point.SimplifyValue ? 1 : 0);
        int expected = Read();
        long start = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 10_000; i++) sum += Read();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(expected * 10_000, sum);
        Assert.InRange(allocated, 0, 1024);
    }
}
