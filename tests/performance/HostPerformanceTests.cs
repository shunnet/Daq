using Snet.Iot.Daq.Core.data;
using Snet.Model.@enum;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>常规测试只走两个极小的功能样本，长测和文件输出必须由专用脚本显式开启。</summary>
[Collection(nameof(WebBuiltInServiceTests))]
public sealed class HostPerformanceTests
{
    /// <summary>每个矩阵组合独占测试进程，按同一顺序运行预热、正常、慢速、失败、恢复和重配。</summary>
    [Fact]
    public async Task ForwardingMatrix()
    {
        var path = Environment.GetEnvironmentVariable("SNET_DAQ_PERF_CASE");
        if (string.IsNullOrEmpty(path))
        {
            foreach (var host in new[] { "Web", "Wpf" })
                await RunAsync(new(host, 1, 2, 2, 1, 0, 1), TextWriter.Null);
            return;
        }
        var config = JsonSerializer.Deserialize<PerformanceCase>(File.ReadAllText(path))!;
        Assert.True(config.Host is "Web" or "Wpf" && config.Targets is >= 1 and <= 4 &&
            config.Devices is >= 1 and <= 5000 && config.PointsPerDevice > 0 &&
            (long)config.Devices * config.PointsPerDevice <= 1_000_000 && config.Batches > 0 &&
            config.Seconds is >= 0 and <= 259200 && config.SlowMs is >= 1 and <= 10000);
        await using var output = new StreamWriter(File.Open(Path.ChangeExtension(path, ".jsonl"), FileMode.CreateNew)) { AutoFlush = true };
        await RunAsync(config, output);
    }

    /// <summary>所有设备同步发布一轮，等待每个目标回执。最长每 30 秒记录一个完整批次窗口，保留自然 GC。</summary>
    private static async Task RunAsync(PerformanceCase config, TextWriter output)
    {
        var token = TestContext.Current.CancellationToken;
        var targets = Enumerable.Range(0, config.Targets)
            .Select(i => new PluginConfigModel { Name = $"mq-{i}", Type = PluginType.Mq }).ToArray();
        var devices = new List<PerformanceDevice>();
        try
        {
            for (int i = 0; i < config.Devices; i++)
            {
                token.ThrowIfCancellationRequested();
                if (output != TextWriter.Null) CheckMemory();
                var device = new PerformanceDevice(config.Host, i, config.PointsPerDevice, targets);
                devices.Add(device);
                await device.StartAsync(targets);
            }
            foreach (var phase in new[] { "warmup", "normal", "slow", "failure", "recovery", "reconfigure" })
            {
                var start = Stopwatch.GetTimestamp();
                var window = new PerformanceWindow();
                int rounds = 0;
                bool again;
                do
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    var batch = Stopwatch.GetTimestamp();
                    if (phase == "reconfigure")
                        foreach (var device in devices) await device.ChangeAsync();
                    await Task.WhenAll(devices.Select(device => device.PublishAsync(phase, config.SlowMs, timeout.Token)));
                    window.Record(Stopwatch.GetElapsedTime(batch).TotalMilliseconds);
                    rounds++;
                    again = phase == "normal" && (config.Seconds == 0 ? rounds < config.Batches :
                        Stopwatch.GetElapsedTime(start).TotalSeconds < config.Seconds);
                    if (!again || window.ElapsedSeconds >= 30)
                    {
                        if (output != TextWriter.Null)
                        {
                            var summary = window.Summary(phase, config);
                            if (phase != "warmup") output.WriteLine(summary);
                            CheckMemory();
                        }
                        if (again) window = new PerformanceWindow();
                    }
                } while (again);
            }
        }
        finally { await Task.WhenAll(devices.Select(device => device.DisposeAsync().AsTask())); }
    }

    /// <summary>结合脚本的初始内存预算，在创建设备和完成窗口时检查最近一次 GC 观察到的系统负载。</summary>
    private static void CheckMemory()
    {
        var memory = GC.GetGCMemoryInfo();
        if (memory.HighMemoryLoadThresholdBytes > 0 && memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes)
            throw new InvalidOperationException("系统内存达到 GC 高负载阈值，停止压测并释放设备。");
    }
}
