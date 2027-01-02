using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.graph;
using Snet.Model.data;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 单台设备一次配置快照对应的只读转发索引。仅在设备配置发生变化时构建，
/// 宿主在批次边界整体替换，采集线程以一次地址查找取得同一版本的点位和转发目标。
/// </summary>
public sealed class ForwardingIndex
{
    /// <summary>路由始终与建立它的采集会话配对，避免把其他设备或新会话的下标写入旧质量数组。</summary>
    private readonly CommunicationGraph _graph;

    /// <summary>按图谱点位下标存放地址和目标。只替换转发配置时沿用原有下标，不依赖新快照的枚举顺序。</summary>
    private readonly (IAddressModel Address, List<PluginConfigModel> Targets)[] _routes;

    /// <summary>兼容未纳入质量统计的空白地址，不为正常设备分配额外字典。</summary>
    private readonly Dictionary<string, (IAddressModel Address, List<PluginConfigModel> Targets)>? _untracked;

    /// <summary>插件安装和卸载按类名匹配，只需遍历一次已去重的名称集合。</summary>
    private readonly FrozenSet<string> _plugins;

    /// <summary>从已经与项目树隔离的设备快照建立索引。普通地址复用原有只读绑定，避免逐点复制列表。</summary>
    /// <param name="graph">当前采集会话的质量统计及只读地址下标。</param>
    /// <param name="addresses">设备独占的快照，发布后不再原地编辑。</param>
    /// <param name="mergeDuplicateTargets">兼容既有同名地址规则。WPF 汇总全部绑定，Web 沿用最后一个点位的绑定。</param>
    public ForwardingIndex(CommunicationGraph graph, ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses,
        bool mergeDuplicateTargets)
    {
        _graph = graph;
        _routes = new (IAddressModel, List<PluginConfigModel>)[graph.PointIndexes.Count];
        var plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? merged = null;
        foreach (var (point, targets) in addresses)
        {
            var name = point.Address;
            if (mergeDuplicateTargets && string.IsNullOrEmpty(name)) continue;
            foreach (var target in targets) plugins.Add(target.Name);

            var tracked = graph.PointIndexes.TryGetValue(name, out var index);
            if (!tracked) _untracked ??= new(StringComparer.Ordinal);
            if (mergeDuplicateTargets)
            {
                // 仅第一次遇到同名点时复制原列表。不能污染快照中其他地址复用的目标，也不能改变投递顺序。
                var previous = tracked ? _routes[index] : _untracked!.GetValueOrDefault(name);
                if (previous.Targets is not null)
                {
                    merged ??= new(StringComparer.Ordinal);
                    var combined = merged.Add(name) ? new List<PluginConfigModel>(previous.Targets) : previous.Targets;
                    combined.AddRange(targets);
                    if (tracked) _routes[index] = (point, combined);
                    else _untracked![name] = (point, combined);
                    continue;
                }
            }
            if (tracked) _routes[index] = (point, targets);
            else _untracked![name] = (point, targets);
        }
        _plugins = plugins.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>定位直采地址或自动组包的原始子地址。未命中时不允许向其他点位的目标发送。</summary>
    /// <param name="name">驱动返回的地址名。</param>
    /// <param name="address">本次发送的主题、消息格式及设备地址标识来源。</param>
    /// <param name="targets">同一快照下的目标列表，调用方只读使用。</param>
    /// <returns>存在地址时返回真，包括未配置目标的地址。</returns>
    public bool TryGetValue(string name, [NotNullWhen(true)] out IAddressModel? address,
        [NotNullWhen(true)] out List<PluginConfigModel>? targets)
    {
        var position = _graph.PointIndexes.GetValueOrDefault(name, -1);
        (address, targets) = Resolve(name, position);
        return address is not null && targets is not null;
    }

    /// <summary>直采地址只查一次下标，同时更新质量和读取路由。组包点仍按原规则在解包后登记质量。</summary>
    /// <param name="name">驱动返回的地址名。</param>
    /// <param name="value">驱动返回的原始值，坏点仍交由各宿主按原规则记录日志。</param>
    /// <param name="address">匹配的逻辑点配置，未配置或采集失败时为空。</param>
    /// <param name="targets">本轮转发目标，未配置或采集失败时为空。</param>
    /// <returns>原始值质量是否正常，独立于地址是否匹配。</returns>
    public bool RecordSample(string name, AddressValue value, out IAddressModel? address, out List<PluginConfigModel>? targets)
    {
        if (value.Quality != QualityType.Normal)
        {
            _graph.RecordSample(name, value.AddressExtendParam, false);
            address = null;
            targets = null;
            return false;
        }

        var position = _graph.PointIndexes.GetValueOrDefault(name, -1);
        if (position >= 0 && value.AddressExtendParam is null)
            _graph.RecordPoint(position, true, false);
        (address, targets) = Resolve(name, position);
        return true;
    }

    /// <summary>按本会话的固定下标定位路由。没有下标的地址仅精确匹配原始名称，不回退到第一条记录。</summary>
    /// <param name="name">用于查找未纳入图谱的地址。</param>
    /// <param name="position">图谱中的下标，负数表示未纳入质量统计。</param>
    /// <returns>未命中时两个成员均为空。</returns>
    private (IAddressModel?, List<PluginConfigModel>?) Resolve(string name, int position)
        => position >= 0 ? _routes[position] : _untracked?.GetValueOrDefault(name) ?? default;

    /// <summary>判断设备是否引用指定安装包中的任一转发插件。</summary>
    /// <param name="names">安装包包含的插件类名。</param>
    /// <returns>存在对应的绑定时返回真。</returns>
    public bool UsesPlugin(IReadOnlySet<string> names) => _plugins.Overlaps(names);
}
