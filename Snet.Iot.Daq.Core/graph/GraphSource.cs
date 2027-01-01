using Snet.Iot.Daq.Core.handler;
using System.Collections.Concurrent;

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

    /// <summary>按本轮会话是否缺少静态结构决定快照内容。</summary>
    /// <param name="full">首次、重同步或拓扑变化时为真。</param>
    /// <returns>完整设备数据或与现有拓扑逐项对应的指标。</returns>
    internal object Read(bool full) => _graph.ReadFrame(_running, _connections, _uptime, full, _targets);
}
