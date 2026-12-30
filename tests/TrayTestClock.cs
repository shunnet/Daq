namespace Snet.Iot.Daq.Tests;

/// <summary>控制采样时刻，避免依赖测试机调度或系统校时。</summary>
internal sealed class TrayTestClock : TimeProvider
{
    /// <summary>从任意原点起经过的毫秒数。</summary>
    public long Milliseconds { get; set; }
    /// <summary>单调时钟以毫秒为最小单位。</summary>
    public override long TimestampFrequency => 1000;
    /// <summary>读取测试指定的当前时刻。</summary>
    public override long GetTimestamp() => Milliseconds;
}
