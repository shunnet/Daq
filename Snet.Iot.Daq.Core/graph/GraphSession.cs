namespace Snet.Iot.Daq.Core.graph;

/// <summary>每个图谱窗口一份传输状态，调用方顺序取帧。首次、结构变化及重连时全量，其余帧只包含动态指标。</summary>
public sealed class GraphSession
{
    /// <summary>上一张完整帧中各设备的拓扑版本，顺序与浏览器持有的设备顺序一致。</summary>
    private long[]? _structure;

    /// <summary>本窗口每重发一次完整帧就递增一次，避免增量应用到过期基线。</summary>
    private long _version;

    /// <summary>接收端缺少结构、浏览器断线或 WebView 文档重新就绪时，下一帧强制下发完整拓扑。</summary>
    public void Resync() => _structure = null;

    /// <summary>按设备顺序和不可变图谱身份比较结构，不遍历地址、解析参数或序列化整棵树做比较。</summary>
    /// <param name="initialId">窗口打开时的设备标识。重发全量帧由客户端保留现有选择。</param>
    /// <param name="sources">当前所有设备的轻量运行时引用，取一次快照避免采样期间拓扑更换。</param>
    /// <returns>完整帧包含 devices；增量帧用同序 updates，接收方须验证版本和设备及目标数量。</returns>
    public object Next(string? initialId, IEnumerable<GraphSource> sources)
    {
        // 只枚举一次实时设备列表。增量帧按下标对应，设备增删、排序和转发变更均需重发完整帧。
        var current = sources.ToArray();
        var previous = _structure;
        bool full = previous is null || previous.Length != current.Length;
        if (!full)
        {
            for (int i = 0; i < current.Length; i++)
            {
                if (current[i].Structure == previous![i]) continue;
                full = true;
                break;
            }
        }

        var values = new object[current.Length];
        for (int i = 0; i < current.Length; i++) values[i] = current[i].Read(full);
        if (!full) return new { version = _version, updates = values };

        _structure = new long[current.Length];
        for (int i = 0; i < current.Length; i++) _structure[i] = current[i].Structure;
        return new { version = ++_version, initialId, devices = values };
    }
}
