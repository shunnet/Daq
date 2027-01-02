using Snet.Iot.Daq.Core.handler;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Snet.Iot.Daq.Core.graph;

/// <summary>图谱单帧使用的运行时引用。仅在构造当前数据包时存在，内部对象不暴露给序列化器。</summary>
public readonly struct GraphSource
{
    /// <summary>本帧所属图谱，设备配置重建时仍可完成原帧的采样。</summary>
    private readonly CommunicationGraph _graph;

    /// <summary>设备在本次取帧时是否运行。</summary>
    private readonly bool _running;

    /// <summary>宿主现有转发处理器，只读其计数，不在图谱内创建连接。</summary>
    private readonly ConcurrentDictionary<string, MqHandler> _connections;

    /// <summary>当前运行时长，单位为秒。</summary>
    private readonly int _uptime;

    /// <summary>与结构版本同时捕获的目标引用，按固定下标传输分支指标。</summary>
    private readonly (string Guid, string Name, string Plugin)[] _targets;

    /// <summary>按同一版本取得结构标记与目标列表的引用，更新期间旧数组只读，避免错位或索引越界。</summary>
    /// <param name="graph">设备当前的通信图谱。</param>
    /// <param name="running">宿主本轮读取的采集状态。</param>
    /// <param name="connections">设备运行时持有的既有连接，仅取发送统计。</param>
    /// <param name="uptime">本轮运行秒数。</param>
    public GraphSource(CommunicationGraph graph, bool running, ConcurrentDictionary<string, MqHandler> connections, int uptime)
    {
        _graph = graph;
        _running = running;
        _connections = connections;
        _uptime = uptime;
        (Structure, _targets) = graph.CaptureStructure();
    }

    /// <summary>仅记录稳定的结构标记，窗口无需长期保存旧图谱或连接。</summary>
    internal long Structure { get; }

    /// <summary>同一个运行时的连接表分配一个无业务数据的身份标记。缓存只保留标记，不能延长设备或转发连接生命周期。</summary>
    private static readonly ConditionalWeakTable<ConcurrentDictionary<string, MqHandler>, object> ConnectionKeys = new();

    /// <summary>结构全进程唯一。额外核验连接表、启停、运行秒数及异常版本，隔离重启前后和不同运行时的同名设备。</summary>
    internal (long Structure, object Connections, bool Running, int Uptime, long Revision) SamplingKey =>
        (Structure, ConnectionKeys.GetValue(_connections, static _ => new object()), _running, _uptime, _graph.StatusRevision);

    /// <summary>结构重建时按已捕获的目标数量分配本窗口私有的数值槽位。</summary>
    internal GraphBaseline CreateBaseline() => new(_targets.Length);

    /// <summary>按本轮会话是否缺少静态结构决定快照内容。</summary>
    /// <param name="full">首次、重同步或拓扑变化时为真。</param>
    /// <param name="baseline">为空时维持原有每帧全部指标的协议。</param>
    /// <param name="index">设备在本窗口当前拓扑内的位置。</param>
    /// <returns>完整设备、旧版指标或变更行。差量模式下无变化返回空。</returns>
    internal object? Read(bool full, GraphBaseline? baseline, int index) =>
        _graph.ReadFrame(_running, _connections, _uptime, full, _targets, baseline, index);
}
