using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>两端按相同规则区分采集和转发变更。界面勾选、排序、验证结果及更新时间不参与比较。</summary>
public static class DeviceSettings
{
    /// <summary>采集签名中的点位字段来自 IAddressModel.Convert。别名和描述也会送入驱动及 UA 注册。</summary>
    private static object Subscription(IAddressModel point) => new
    {
        point.Guid, point.Address, point.AnotherName, point.Type, point.Length, point.EncodingType,
        ExpandParam = string.IsNullOrWhiteSpace(point.ExpandParam) ? null : point.ExpandParam, point.Describe
    };

    /// <summary>连接所需的身份和插件配置。只有采集插件使用自动组包与 WebApi 设置。</summary>
    private static object Connection(PluginConfigModel config, bool isMq) => new
    {
        config.Guid, config.Name, config.SN, config.Type, config.Param,
        Pack = !isMq && config.AutoPack is { } pack
            ? new { pack.MaxByteLength, pack.Format, pack.IsStringReverseByteWord } : null,
        Api = !isMq && config.WebApi is { } api
            ? new { api.IpAddress, api.Port, api.CrossDomain } : null
    };

    /// <summary>兼容原比较入口，仅返回两个固定长度的摘要，不返回配置参数原文。</summary>
    /// <param name="deviceNode">包含采集插件配置及父级关系的设备节点。</param>
    /// <param name="newDict">设备全部地址与 MQ 绑定的快照，未绑定 MQ 的地址也必须包含在内。</param>
    public static string CreateSignature(IProjectTreeViewModel deviceNode,
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> newDict)
    {
        var pair = Signatures(deviceNode, newDict);
        return string.Concat(pair.Acquisition, pair.Forwarding);
    }

    /// <summary>按 Guid 排序后拆分采集与转发签名。调用方需保证配置树在读取过程中不被修改。</summary>
    /// <param name="device">当前设备节点，层级决定 UA 注入路径与 SN 前缀。</param>
    /// <param name="bindings">本轮解析的地址及绑定的目标，排序只执行一次。</param>
    internal static (string Acquisition, string Forwarding) Signatures(IProjectTreeViewModel device,
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> bindings)
    {
        var points = bindings.OrderBy(pair => pair.Key.Guid, StringComparer.Ordinal).ToArray();
        var targets = ResolveTargets(points, out var conflict).Values.OrderBy(target => target.Guid, StringComparer.Ordinal).ToArray();
        var acquisition = Digest(new
        {
            Device = Connection(device.DaqDetails, false),
            Path = device.GetHierarchyNames(),
            Points = points.Select(pair => Subscription(pair.Key))
        });
        if (conflict)
        {
            // 历史项目可能保留同标识但不同参数的副本。沿用原来的逐点比较和重启行为，
            // 所有副本及其绑定都参与摘要，修改非首个副本同样生效。
            var legacy = Digest(points.Select(pair => new
            {
                pair.Key.Guid, pair.Key.Topic, pair.Key.SimplifyValue,
                Targets = pair.Value.OrderBy(target => target.Guid, StringComparer.Ordinal).Select(target => Connection(target, true))
            }));
            return (Digest(new { Acquisition = acquisition, Conflict = legacy }), legacy);
        }

        // 同一连接可能被十万点复用。身份与参数只写入目标表一次，各点按固定顺序引用目标表序号。
        // 序号仅用于本次比较，实际投递仍按原配置标识和原始顺序执行。
        var indexes = targets.Index().ToDictionary(pair => pair.Item.Guid, pair => pair.Index, StringComparer.Ordinal);
        var forwarding = Digest(new
        {
            Targets = targets.Select(target => Connection(target, true)),
            Points = points.Select(pair => new
            {
                pair.Key.Guid, pair.Key.Topic, pair.Key.SimplifyValue,
                Targets = TargetIndexes(pair.Value, indexes)
            })
        });
        return (acquisition, forwarding);
    }

    /// <summary>直接将平台 JSON 序列化流写入摘要，不创建或保留整套点表的长字符串。</summary>
    private static string Digest<T>(T settings)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, settings);
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    /// <summary>多目标按序号比较；不为每个点生成排序迭代器，项目树显示顺序不影响结果。</summary>
    private static int[] TargetIndexes(List<PluginConfigModel> targets, Dictionary<string, int> indexes)
    {
        if (targets.Count == 0) return [];
        var ids = new int[targets.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = indexes[targets[i].Guid];
        if (ids.Length > 1) Array.Sort(ids);
        return ids;
    }

    /// <summary>同一设备按配置标识复用连接，插件类型、名称、序列号或参数不同均需替换。</summary>
    internal static bool SameTarget(PluginConfigModel left, PluginConfigModel right) =>
        ReferenceEquals(left, right) || left.Guid == right.Guid && left.Type == right.Type &&
        left.Name == right.Name && left.SN == right.SN && left.Param == right.Param;

    /// <summary>按首次出现的配置建立目标表。历史副本与原件参数不同就走兼容分支，不以枚举顺序覆盖参数。</summary>
    private static Dictionary<string, PluginConfigModel> ResolveTargets(
        IEnumerable<KeyValuePair<IAddressModel, List<PluginConfigModel>>> bindings, out bool conflict)
    {
        conflict = false;
        var targets = new Dictionary<string, PluginConfigModel>(StringComparer.Ordinal);
        foreach (var (_, list) in bindings)
            foreach (var target in list)
                if (!targets.TryAdd(target.Guid, target) && !SameTarget(targets[target.Guid], target))
                    conflict = true;
        return targets;
    }

    /// <summary>重名路径的变更需要撤销或重新注册 UA。仅 MQ 发生变化时保留当前采集会话。</summary>
    internal static DeviceChangeKind Classify((string Acquisition, string Forwarding) before,
        (string Acquisition, string Forwarding) after, bool conflictChanged)
        => conflictChanged || before.Acquisition != after.Acquisition ? DeviceChangeKind.Acquisition
            : before.Forwarding != after.Forwarding ? DeviceChangeKind.Forwarding : DeviceChangeKind.None;

    /// <summary>复制本轮连接与附属参数，防止 UI 原位更新后旧订阅用新配置退订。</summary>
    public static PluginConfigModel Snapshot(PluginConfigModel config)
    {
        var copy = config.ConnectionSnapshot();
        copy.Index = config.Index;
        if (config.AutoPack is { } pack)
            copy.AutoPack = new AddressAutoPackModel
            {
                MaxByteLength = pack.MaxByteLength, Format = pack.Format,
                IsStringReverseByteWord = pack.IsStringReverseByteWord
            };
        if (config.WebApi is { } api) copy.WebApi = new(api.IpAddress, api.Port, api.CrossDomain);
        return copy;
    }

    /// <summary>按原始点位复制订阅字段和转发格式，隔离页面尚未提交的修改，事件和命令仍由原界面持有。</summary>
    private static AddressModelCore Snapshot(IAddressModel point) => new()
    {
        Guid = point.Guid, Address = point.Address, AnotherName = point.AnotherName,
        Type = point.Type, Length = point.Length, EncodingType = point.EncodingType,
        ExpandParam = point.ExpandParam, Describe = point.Describe, Topic = point.Topic,
        SimplifyValue = point.SimplifyValue, Index = point.Index, Time = point.Time
    };

    /// <summary>提交前隔离 UI 可变对象。每个目标实例只复制一次，后续同批次全部点位共享这份只读配置。</summary>
    public static ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> Snapshot(
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> bindings)
    {
        var result = new ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>();
        var targets = new Dictionary<PluginConfigModel, PluginConfigModel>(ReferenceEqualityComparer.Instance);
        var unique = new Dictionary<string, PluginConfigModel>(StringComparer.Ordinal);
        foreach (var (point, plugins) in bindings)
        {
            var list = new List<PluginConfigModel>(plugins.Count);
            foreach (var target in plugins)
            {
                if (!targets.TryGetValue(target, out var snapshot))
                {
                    // 导入的历史副本可能是不同对象。只有连接参数与显示序号一致时才共享，冲突项仍独立保存。
                    if (!unique.TryGetValue(target.Guid, out snapshot) || target.Index != snapshot.Index || !SameTarget(target, snapshot))
                    {
                        snapshot = target.ConnectionSnapshot();
                        snapshot.Index = target.Index;
                        unique.TryAdd(target.Guid, snapshot);
                    }
                    targets.Add(target, snapshot);
                }
                list.Add(snapshot);
            }
            result[Snapshot(point)] = list;
        }
        return result;
    }
}
