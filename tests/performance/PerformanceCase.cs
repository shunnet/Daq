namespace Snet.Iot.Daq.Tests;

/// <summary>单次测试的固定负载。Seconds 非零时按时长运行正常阶段，其余阶段各一批。</summary>
internal sealed record PerformanceCase(string Host, int Devices, int PointsPerDevice, int Targets, int Batches,
    int Seconds, int SlowMs);
