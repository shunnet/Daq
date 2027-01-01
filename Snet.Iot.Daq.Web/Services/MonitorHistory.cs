using Snet.Iot.Daq.Core.monitoring;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 系统监控的定长环形缓冲区。写入和读取仅在复制数据期间互斥，慢速浏览器不阻塞主机采样。
/// 序号独立于系统时钟，时钟校准和旧样本淘汰均不会破坏各会话的读取进度。
/// </summary>
internal sealed class MonitorHistory
{
    private readonly MonitorSampler.MonitorSample[] _samples = new MonitorSampler.MonitorSample[MonitorChart.Capacity];
    private readonly Lock _gate = new();
    private long _sequence;

    /// <summary>写入一个不可变快照，缓冲区满时覆盖最早的一帧。</summary>
    public void Add(MonitorSampler.MonitorSample sample)
    {
        lock (_gate)
        {
            _samples[_sequence % _samples.Length] = sample;
            _sequence++;
        }
    }

    /// <summary>按时间顺序读取未发送的帧。每帧依次为时间戳、处理器、显卡和内存，缺测值保留为空。</summary>
    /// <param name="cursor">浏览器已接收的最后序号。首次进入时为零。</param>
    /// <param name="latest">本次读取的最后序号，仅在浏览器确认绘制后推进游标。</param>
    /// <param name="totalRamMb">最新一帧的物理内存总量，供数值提示使用。</param>
    public double?[] ReadAfter(long cursor, out long latest, out double totalRamMb)
    {
        lock (_gate)
        {
            latest = _sequence;
            totalRamMb = latest == 0 ? 0 : _samples[(latest - 1) % _samples.Length].TotalRamMb;
            long start = Math.Clamp(cursor, Math.Max(0, latest - _samples.Length), latest);
            if (start == latest) return [];

            var result = new double?[(latest - start) * 4];
            int index = 0;
            for (long i = start; i < latest; i++)
            {
                var sample = _samples[i % _samples.Length];
                result[index++] = sample.Timestamp.ToUnixTimeMilliseconds();
                result[index++] = Round(sample.CpuUsage);
                result[index++] = Round(sample.Gpu);
                result[index++] = Round(sample.RamUsage);
            }
            return result;
        }

        static double? Round(double? value) => value.HasValue ? Math.Round(value.Value, 2) : null;
    }
}
