using System.Diagnostics;

namespace Snet.Iot.Daq.Core.graph;

/// <summary>每个图谱窗口一份传输状态，调用方顺序取帧。首次、结构变化及重连时全量，其余帧只包含动态指标。</summary>
public sealed class GraphSession : IDisposable
{
    /// <summary>同一宿主内共用单调时钟原点。传输相对毫秒，避免操作系统校时、浏览器收帧抖动或原始 tick 精度影响分母。</summary>
    private static readonly long ClockOrigin = Stopwatch.GetTimestamp();

    /// <summary>选择共享采样的窗口注册到宿主，未注册的桌面单窗口保持直接读取。</summary>
    private GraphSamplePool? _pool;

    /// <summary>本窗口上一帧实际读取计数的时刻，包含全量和空变化帧。</summary>
    private long _lastSample;

    /// <summary>独立窗口。保留无参构造与原有调用方式，不创建任何宿主级状态。</summary>
    public GraphSession() { }

    /// <summary>允许同一宿主的不同窗口复用邻近采样。每个窗口仍需建立自己的会话，关闭时释放注册。</summary>
    /// <param name="host">提供相同设备可见范围的运行时管理器实例，禁止按设备名称或用户提交的字符串分组。</param>
    public GraphSession(object host) => _pool = GraphSamplePool.Join(host);

    /// <summary>只注销本窗口，不清空其他窗口基线。重复释放无副作用，也不会停止设备或转发连接。</summary>
    public void Dispose() => Interlocked.Exchange(ref _pool, null)?.Leave();

    /// <summary>上一张完整帧中各设备的拓扑版本，顺序与浏览器持有的设备顺序一致。</summary>
    private long[]? _structure;

    /// <summary>本窗口每重发一次完整帧就递增一次，避免增量应用到过期基线。</summary>
    private long _version;

    /// <summary>当前结构下每台设备的纯数值基线，旧版按行更新协议不需要。</summary>
    private GraphBaseline[]? _baseline;

    /// <summary>重同步可与桌面后台取帧交错。只在开始取帧时消费请求，避免当前帧完成时覆盖新请求。</summary>
    private int _resync;

    /// <summary>差量帧的连续序号。重新同步不回绕，宿主可据此忽略旧文档或超时帧的确认。</summary>
    public long Sequence { get; private set; }

    /// <summary>接收端缺少结构、浏览器断线或 WebView 文档重新就绪时，下一帧强制下发完整拓扑。</summary>
    public void Resync() => Interlocked.Exchange(ref _resync, 1);

    /// <summary>按设备顺序和不可变图谱身份比较结构，不遍历地址、解析参数或序列化整棵树做比较。</summary>
    /// <param name="initialId">窗口打开时的设备标识。重发全量帧由客户端保留现有选择。</param>
    /// <param name="sources">当前所有设备的轻量运行时引用，取一次快照避免采样期间拓扑更换。</param>
    /// <returns>完整帧包含 devices；增量帧用同序 updates，接收方须验证版本和设备及目标数量。</returns>
    public object Next(string? initialId, IEnumerable<GraphSource> sources)
        => Capture(initialId, sources.ToArray(), false);

    /// <summary>
    /// 只传发生变化的设备及分支字段，空变化帧仍推进采样时间。每个窗口须串行取帧，
    /// 传输失败或接收端拒收后调用 <see cref="Resync"/>，禁止跳过一帧继续套用旧基线。
    /// </summary>
    /// <param name="initialId">仅首次打开窗口时使用的设备标识。</param>
    /// <param name="sources">当前设备序列，桌面宿主在界面线程上取得数组后交由后台采样。</param>
    /// <returns>全量帧包含 devices，后续帧包含按拓扑下标排序的 changes。两种帧均附带连续序号。</returns>
    public object NextDelta(string? initialId, IEnumerable<GraphSource> sources)
        => Capture(initialId, sources as GraphSource[] ?? sources.ToArray(), true);

    /// <summary>两种协议共用结构判断和数值读取，切换协议时须先发送完整基线。</summary>
    private object Capture(string? initialId, GraphSource[] current, bool compact)
    {
        bool reset = Interlocked.Exchange(ref _resync, 0) != 0;
        var previous = _structure;
        bool full = reset || compact != (_baseline is not null) || previous is null || previous.Length != current.Length;
        if (!full)
        {
            for (int i = 0; i < current.Length; i++)
            {
                if (current[i].Structure == previous![i]) continue;
                full = true;
                break;
            }
        }

        // 在读取本轮计数前统一打点。空变化帧同样有采样时间，不能累加上一次空闲间隔。
        // 重同步和正常拓扑变化分别标记，后者允许未替换连接保留速率基线。
        var origin = ClockOrigin;
        double sampledMs;
        if (compact && !full)
        {
            // 传输行与基线分离，允许宿主在序列化之后释放本帧，空闲设备不产生行对象。
            var changes = new List<object>();
            _lastSample = GraphSamplePool.Read(_pool, current, _baseline!, _lastSample, changes);
            sampledMs = Stopwatch.GetElapsedTime(origin, _lastSample).TotalMilliseconds;
            return new { version = _version, sequence = ++Sequence, sampledMs, changes };
        }

        var values = new object[current.Length];
        var baseline = compact ? new GraphBaseline[current.Length] : null;
        // 完整帧与旧协议始终直接读取。重同步后的首帧不会采用缓存中的旧状态。
        _lastSample = Stopwatch.GetTimestamp();
        sampledMs = Stopwatch.GetElapsedTime(origin, _lastSample).TotalMilliseconds;
        for (int i = 0; i < current.Length; i++)
        {
            if (baseline is not null) baseline[i] = current[i].CreateBaseline();
            values[i] = current[i].Read(full, baseline?[i], i)!;
        }
        if (!full) return new { version = _version, sampledMs, updates = values };

        _baseline = baseline;
        _structure = new long[current.Length];
        for (int i = 0; i < current.Length; i++) _structure[i] = current[i].Structure;
        if (compact) return new { version = ++_version, sequence = ++Sequence, sampledMs, reset, initialId, devices = values };
        return new { version = ++_version, sampledMs, reset, initialId, devices = values };
    }
}
