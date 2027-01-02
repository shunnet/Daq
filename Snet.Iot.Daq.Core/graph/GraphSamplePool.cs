using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Snet.Iot.Daq.Core.graph;

/// <summary>
/// 同一运行时管理器内多个图谱窗口的短时采样副本。只共用连续刷新时的设备和分支计数，
/// 窗口的初始设备、语言、序号、传输行、重同步请求与差量基线始终独立。没有定时任务或设备订阅。
/// </summary>
internal sealed class GraphSamplePool
{
    /// <summary>宿主按对象引用隔离。弱键不阻止管理器卸载，值也不反向引用宿主和页面。</summary>
    private static readonly ConditionalWeakTable<object, GraphSamplePool> Hosts = new();

    /// <summary>最多合并一个刷新周期内相邻的 100 毫秒。命中时沿用原始采样时间，不延长有效期。</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(100);

    /// <summary>仅串行化同一宿主的多窗口采样和数值比较，不跨越序列化、浏览器交互或异步等待。</summary>
    private readonly Lock _gate = new();

    /// <summary>当前参与的窗口数。只剩一个时立即丢弃全部副本，后续直接走原单窗口路径。</summary>
    private int _windows;

    /// <summary>最近一次已完整发布的采样时刻。更新过程中置零，读取中断时不能复用部分更新的槽位。</summary>
    private long _timestamp;

    /// <summary>按宿主提供的顺序校验每台设备的结构、连接表标记和状态，不保存任何运行时引用。</summary>
    private (long Structure, object Connections, bool Running, int Uptime, long Revision)[] _keys = [];

    /// <summary>上一次计数的共享副本。只在设备或拓扑变化时重建容量，内容由锁保护。</summary>
    private GraphBaseline[] _samples = [];

    /// <summary>获取宿主的采样组并登记当前窗口。调用方释放图谱会话时对应调用一次 <see cref="Leave"/>。</summary>
    /// <param name="host">仅允许来自同一设备可见范围的窗口传入相同实例。</param>
    internal static GraphSamplePool Join(object host)
    {
        var pool = Hosts.GetValue(host, static _ => new GraphSamplePool());
        lock (pool._gate) pool._windows++;
        return pool;
    }

    /// <summary>退出一个窗口，解除无用的缓存。保留弱表中的空组以防并发打开时出现两个不同的组。</summary>
    internal void Leave()
    {
        lock (_gate)
        {
            if (--_windows > 1) return;
            _timestamp = 0;
            _keys = [];
            _samples = [];
        }
    }

    /// <summary>比较整张有序设备表。新增、移除、换序或任何运行状态变化都要求重新观测整帧。</summary>
    private bool Matches(GraphSource[] current)
    {
        if (_keys.Length != current.Length) return false;
        for (int i = 0; i < current.Length; i++)
            if (_keys[i] != current[i].SamplingKey) return false;
        return true;
    }

    /// <summary>连续差量刷新时读取最新计数。单窗口不申请共享槽位，所有窗口仅在首次观测某一时间戳时有资格复用。</summary>
    /// <param name="pool">同一宿主的采样组。未注册宿主的独立窗口传空。</param>
    /// <param name="current">本窗口已确认与自己的完整帧拓扑一致的设备列表。</param>
    /// <param name="baseline">本窗口独占的读数比较基线。</param>
    /// <param name="previous">本窗口上次采样时刻，防止连续请求读回同一份副本或重同步前的旧值。</param>
    /// <param name="changes">仅写入本窗口的差量行，后续传输不持有共享对象。</param>
    /// <returns>实际读取计数时的宿主单调时钟刻度。</returns>
    internal static long Read(GraphSamplePool? pool, GraphSource[] current, GraphBaseline[] baseline,
        long previous, List<object> changes)
    {
        if (pool is null || Volatile.Read(ref pool._windows) < 2)
            return ReadCurrent(current, baseline, changes);
        lock (pool._gate)
        {
            if (pool._windows < 2) return ReadCurrent(current, baseline, changes);
            if (pool._timestamp > previous && Stopwatch.GetElapsedTime(pool._timestamp) <= Lifetime && pool.Matches(current))
            {
                for (int i = 0; i < current.Length; i++)
                    if (baseline[i].ChangesFrom(i, pool._samples[i]) is { } row) changes.Add(row);
                return pool._timestamp;
            }

            pool._timestamp = 0;
            if (pool._keys.Length != current.Length)
            {
                pool._keys = new (long, object, bool, int, long)[current.Length];
                pool._samples = new GraphBaseline[current.Length];
            }
            for (int i = 0; i < current.Length; i++)
            {
                var key = current[i].SamplingKey;
                if (pool._keys[i].Structure != key.Structure) pool._samples[i] = current[i].CreateBaseline();
                pool._keys[i] = key;
            }
            var timestamp = ReadCurrent(current, baseline, changes);
            for (int i = 0; i < current.Length; i++) baseline[i].CopyTo(pool._samples[i]);
            return pool._timestamp = timestamp;
        }
    }

    /// <summary>直接读取各设备与转发连接，每个字段只读一次。空变化帧仍返回本次真实采样时刻。</summary>
    private static long ReadCurrent(GraphSource[] current, GraphBaseline[] baseline, List<object> changes)
    {
        var timestamp = Stopwatch.GetTimestamp();
        for (int i = 0; i < current.Length; i++)
            if (current[i].Read(false, baseline[i], i) is { } row) changes.Add(row);
        return timestamp;
    }
}
