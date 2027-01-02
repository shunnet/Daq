namespace Snet.Iot.Daq.handler;

/// <summary>
/// 桌面图谱单窗口的消息流控，只在调度线程访问。浏览器确认当前帧前不再采样或投递新帧。
/// 确认超时只发小型探测消息，避免渲染器挂起时积压整张设备拓扑。
/// </summary>
internal sealed class GraphDelivery
{
    private long _pending;
    private long _sentAt;

    /// <summary>等待浏览器确认的序号。零表示可以发送新帧。</summary>
    internal long Pending => _pending;

    /// <summary>登记已发送帧的单调时间，后续只接受相同序号的确认。</summary>
    internal void Sent(long sequence, long now)
    {
        _pending = sequence;
        _sentAt = now;
    }

    /// <summary>只允许最新确认解锁，超时探测和原确认可能先后到达。</summary>
    internal void Acknowledge(long sequence)
    {
        if (sequence == _pending) _pending = 0;
    }

    /// <summary>每五秒至多探测一次，超时恢复后须以完整帧重建浏览器基线。</summary>
    internal bool ProbeDue(long now)
    {
        if (_pending == 0 || now - _sentAt < 5000) return false;
        _sentAt = now;
        return true;
    }
}
