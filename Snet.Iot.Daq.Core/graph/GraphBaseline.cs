namespace Snet.Iot.Daq.Core.graph;

/// <summary>
/// 单台设备的数值基线。每个窗口独占一份，多窗口采样时额外保存一份纯数值副本，不持有设备、连接及上次发送的帧。
/// 设备字段顺序与 communication.js 中的设备掩码一致，之后每个分支独占六个槽位。
/// </summary>
internal sealed class GraphBaseline(int targetCount)
{
    private const int DeviceFields = 14;
    private const int TargetFields = 6;
    private readonly long?[] _values = new long?[DeviceFields + targetCount * TargetFields];

    /// <summary>把刚采样的全部计数复制到同一拓扑的共享槽位，绝不共享窗口的可写数组。</summary>
    /// <param name="destination">与本设备分支顺序和数量一致的共享槽位。</param>
    internal void CopyTo(GraphBaseline destination) => _values.AsSpan().CopyTo(destination._values);

    /// <summary>使用同一批已观测计数，按当前窗口上一次已发的数值做比较。慢窗口、重连窗口和新窗口互不影响。</summary>
    /// <param name="device">设备在当前结构中的位置。</param>
    /// <param name="sample">同宿主、同设备、同结构且尚未过期的数值副本。</param>
    /// <returns>协议与直接读取转发计数完全一致，无变化时返回空。</returns>
    internal List<long?>? ChangesFrom(int device, GraphBaseline sample)
    {
        List<long?>? row = null;
        Capture(device, -1, sample._values.AsSpan(0, DeviceFields), false, ref row);
        for (int offset = DeviceFields, target = 0; offset < _values.Length; offset += TargetFields, target++)
            Capture(device, target, sample._values.AsSpan(offset, TargetFields), false, ref row);
        return row;
    }

    /// <summary>
    /// 按字段位图追加发生变化的数值。行首为设备下标和掩码，之后依次为变更值、分支下标和掩码及分支变更值。
    /// 掩码区分“本帧未变”和“明确清空”。无任何变化时保留空引用，无需为该设备分配传输行。
    /// </summary>
    /// <param name="device">设备在本次全量拓扑内的位置。</param>
    /// <param name="target">分支位置，负数代表设备自身。设备必须先于分支比较。</param>
    /// <param name="values">与接收端协议顺序一致的当前读数。开关使用 0 和 1，频率以毫赫兹表示。</param>
    /// <param name="full">完整帧只登记基线，不生成变更行。</param>
    /// <param name="row">本帧当前设备的变更行，只由调用方持有。</param>
    internal void Capture(int device, int target, ReadOnlySpan<long?> values, bool full, ref List<long?>? row)
    {
        var previous = target < 0 ? _values.AsSpan(0, DeviceFields)
            : _values.AsSpan(DeviceFields + target * TargetFields, TargetFields);
        if (full)
        {
            values.CopyTo(previous);
            return;
        }
        int mask = 0;
        for (int i = 0; i < values.Length; i++)
            if (previous[i] != values[i]) mask |= 1 << i;
        if (mask == 0) return;

        row ??= new List<long?>(16) { device, 0 };
        if (target < 0) row[1] = mask;
        else
        {
            row.Add(target);
            row.Add(mask);
        }
        for (int i = 0; i < values.Length; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            row.Add(values[i]);
            previous[i] = values[i];
        }
    }
}
