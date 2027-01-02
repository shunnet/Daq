using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Model.data;
using Snet.Model.@enum;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>
/// 通过实际入口验证设备在途额度、配置归属和统计。跨设备点数预算是进程共享的，
/// 使用现有非并行集合，避免其他宿主回归的在途点数影响单设备边界断言。
/// </summary>
[Collection(nameof(WebBuiltInServiceTests))]
public sealed class AcquisitionQueueTests : IDisposable
{
    /// <summary>保留真实目标引用，模拟多个目标分批退出。其余步骤均通过公开队列接口完成。</summary>
    private static readonly Action<AcquisitionBatch> Retain =
        typeof(AcquisitionBatch).GetMethod("Retain", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<AcquisitionBatch>>();

    /// <summary>每个用例独占设备操作门和配置同步器。</summary>
    private readonly SemaphoreSlim _operation = new(1, 1);

    /// <summary>控制配置切换与接纳的顺序，验证取消及最后一次归还都能唤醒等待者。</summary>
    private readonly DeviceSettingsSync _settings;

    /// <summary>单次订阅使用的正式接纳、启动和统计入口。</summary>
    private readonly AcquisitionQueue _queue;

    /// <summary>宿主实际使用的事件通道。测试结束时取消仍未被读取的消息。</summary>
    private readonly Channel<EventDataResult> _channel = AcquisitionQueue.CreateChannel();

    /// <summary>仅限制错误实现导致的死锁，不通过等待耗时推断背压或取消是否生效。</summary>
    private readonly CancellationTokenSource _timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    /// <summary>为每个测试创建一台独立的模拟设备，不启动驱动和外部服务。</summary>
    public AcquisitionQueueTests()
    {
        _timeout.CancelAfter(TimeSpan.FromSeconds(15));
        _settings = new DeviceSettingsSync(_operation);
        _queue = new AcquisitionQueue(_settings);
    }

    /// <summary>失败路径同样关闭入口并归还尚在通道中的批次，防止进程级点位额度污染后续测试。</summary>
    public void Dispose()
    {
        _timeout.Cancel();
        _channel.Writer.TryComplete();
        AcquisitionQueue.CancelPending(_channel.Reader);
        _timeout.Dispose();
        _operation.Dispose();
    }

    /// <summary>按单表和多表两种驱动形态构造事件。大批次重复引用只读点表，每次出现都代表一次采样。</summary>
    private static EventDataResult Sample(int points)
    {
        static ConcurrentDictionary<string, AddressValue> Table(int count)
        {
            var table = new ConcurrentDictionary<string, AddressValue>();
            for (int i = 0; i < count; i++) table[$"D{i}"] = new AddressValue { ResultValue = i };
            return table;
        }

        if (points <= 128) return new EventDataResult(true, string.Empty, Table(points));
        var tables = Enumerable.Repeat(Table(128), points / 128).ToList();
        if (points % 128 != 0) tables.Add(Table(points % 128));
        return new EventDataResult(true, string.Empty, tables);
    }

    /// <summary>读取正式写端登记的事件。读端必须复用原批次，避免重复接纳或重复占用点位额度。</summary>
    private async Task<AcquisitionBatch> ReadAsync()
    {
        var item = await _channel.Reader.ReadAsync(_timeout.Token);
        var batch = await _queue.StartAsync(item, _timeout.Token);
        Assert.Same(item, batch);
        return batch;
    }

    /// <summary>第 65 批即使有空通道槽位，也必须等已取走的第一个批次归还。关闭后只取消尚未消费的批次。</summary>
    [Fact]
    public async Task BatchLimitIncludesWorkAlreadyRemovedFromTheChannel()
    {
        var data = Sample(1);
        for (int i = 0; i < 64; ++i)
            await _queue.WriteAsync(_channel.Writer, data, _timeout.Token);

        Task next;
        using (var first = await ReadAsync())
        {
            Assert.Same(data.ResultData, first.ResultData);
            next = _queue.WriteAsync(_channel.Writer, data, _timeout.Token).AsTask();
            Assert.False(next.IsCompleted);
            var full = _queue.Metrics.Snapshot();
            Assert.Equal(64, full.PendingBatches);
            Assert.Equal(64, full.AcceptedBatches);
            Assert.Equal(0, full.FinishedBatches);
        }

        await next;
        Assert.True(_channel.Writer.TryComplete());
        AcquisitionQueue.CancelPending(_channel.Reader);
        AcquisitionQueue.CancelPending(_channel.Reader);
        var done = _queue.Metrics.Snapshot();
        Assert.Equal(64, done.PeakPendingBatches);
        Assert.Equal(65, done.AcceptedBatches);
        Assert.Equal(65, done.FinishedBatches);
        Assert.Equal(64, done.CancelledBatches);
        Assert.Equal(0, done.FailedBatches);
        Assert.Equal(0, done.PendingBatches);
        Assert.Equal(0, done.PendingPoints);
        Assert.True(_channel.Reader.Completion.IsCompletedSuccessfully);
    }

    /// <summary>达到跨设备预算后，释放大批次必须唤醒其他设备，不能等它自己的慢目标恢复。</summary>
    [Fact]
    public async Task SharedCapacityReleasedByAnotherDeviceWakesBlockedWriter()
    {
        var other = new AcquisitionQueue(new DeviceSettingsSync(_operation));
        using var slow = await _queue.StartAsync(Sample(1), _timeout.Token);
        Task pending;
        using (var large = await other.StartAsync(Sample(131072), _timeout.Token))
        {
            pending = _queue.WriteAsync(_channel.Writer, Sample(1), _timeout.Token).AsTask();
            Assert.False(pending.IsCompleted);
        }
        await pending.WaitAsync(_timeout.Token);
        using var healthy = await ReadAsync();
        Assert.Equal(2, _queue.Metrics.Snapshot().PendingBatches);
    }

    /// <summary>两批各含多张点表，累计恰好 16384 点可以全部进入。再加一点必须等待任意一批结束。</summary>
    [Fact]
    public async Task PointLimitCountsAllTablesAndAllowsTheExactBoundary()
    {
        var half = Sample(8192);
        await _queue.WriteAsync(_channel.Writer, half, _timeout.Token);
        await _queue.WriteAsync(_channel.Writer, half, _timeout.Token);
        Task next;
        using (await ReadAsync())
        {
            next = _queue.WriteAsync(_channel.Writer, Sample(1), _timeout.Token).AsTask();
            Assert.False(next.IsCompleted);
            var full = _queue.Metrics.Snapshot();
            Assert.Equal(2, full.PendingBatches);
            Assert.Equal(16384, full.PendingPoints);
        }
        await next;
        Assert.Equal(8193, _queue.Metrics.Snapshot().PendingPoints);
        using (var second = await ReadAsync()) Assert.Same(half.ResultData, second.ResultData);
        using (await ReadAsync()) Assert.Equal(1, _queue.Metrics.Snapshot().PendingPoints);
        var done = _queue.Metrics.Snapshot();
        Assert.Equal(16384, done.PeakPendingPoints);
        Assert.Equal(16385, done.FinishedPoints);
        Assert.Equal(0, done.PendingPoints);
        Assert.Equal(0, done.CancelledBatches);
    }

    /// <summary>超大单批只能独占空设备。普通批次不能与其重叠，也不能因为超过单设备点位上限而永远无法进入。</summary>
    [Fact]
    public async Task OversizedBatchWaitsForAnEmptyDeviceAndThenRunsExclusively()
    {
        Task oversized;
        using (await _queue.StartAsync(Sample(1), _timeout.Token))
        {
            oversized = _queue.WriteAsync(_channel.Writer, Sample(16385), _timeout.Token).AsTask();
            Assert.False(oversized.IsCompleted);
        }

        await oversized;
        Task next;
        using (await ReadAsync())
        {
            next = _queue.WriteAsync(_channel.Writer, Sample(1), _timeout.Token).AsTask();
            Assert.False(next.IsCompleted);
            Assert.Equal(16385, _queue.Metrics.Snapshot().PendingPoints);
        }
        await next;
        using (await ReadAsync()) Assert.Equal(1, _queue.Metrics.Snapshot().PendingPoints);
        var done = _queue.Metrics.Snapshot();
        Assert.Equal(1, done.PeakPendingBatches);
        Assert.Equal(16385, done.PeakPendingPoints);
        Assert.Equal(3, done.AcceptedBatches);
        Assert.Equal(3, done.FinishedBatches);
        Assert.Equal(0, done.PendingBatches);
    }

    /// <summary>容量不足和已预留容量但正在等配置门两种取消路径，都不能占用后续超大批次的额度。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingBeforeAdmissionReturnsOnlyTheCapacityActuallyReserved(bool blockSettings)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        AcquisitionBatch? active = null;
        if (blockSettings) await _settings.BeginBatchAsync(_timeout.Token);
        else active = await _queue.StartAsync(Sample(16384), _timeout.Token);
        try
        {
            var waiting = _queue.WriteAsync(_channel.Writer, Sample(1), stop.Token).AsTask();
            Assert.False(waiting.IsCompleted);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            var cancelled = _queue.Metrics.Snapshot();
            Assert.Equal(blockSettings ? 0 : 1, cancelled.AcceptedBatches);
            Assert.Equal(blockSettings ? 0 : 16384, cancelled.PendingPoints);
            Assert.Equal(1, cancelled.CancelledBatches);
            Assert.Equal(0, cancelled.FailedBatches);
            Assert.False(_channel.Reader.TryRead(out _));
        }
        finally
        {
            if (blockSettings) _settings.EndBatch();
            active?.Dispose();
        }

        using (await _queue.StartAsync(Sample(16385), _timeout.Token))
            Assert.Equal(16385, _queue.Metrics.Snapshot().PendingPoints);
        Assert.Equal(0, _queue.Metrics.Snapshot().PendingBatches);
    }

    /// <summary>通道写入被取消或写入已关闭的通道时，生产者归还已接纳的批次。仍在通道的旧消息由停采端归还。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedOrCancelledChannelWriteReleasesTheAcceptedBatch(bool alreadyClosed)
    {
        var channel = Channel.CreateBounded<EventDataResult>(1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        try
        {
            if (alreadyClosed) Assert.True(channel.Writer.TryComplete());
            else await _queue.WriteAsync(channel.Writer, Sample(2), _timeout.Token);
            var write = _queue.WriteAsync(channel.Writer, Sample(3), stop.Token).AsTask();
            if (alreadyClosed)
            {
                await Assert.ThrowsAsync<ChannelClosedException>(() => write);
            }
            else
            {
                Assert.False(write.IsCompleted);
                Assert.Equal(5, _queue.Metrics.Snapshot().PendingPoints);
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            }
            var failedWrite = _queue.Metrics.Snapshot();
            Assert.Equal(1, failedWrite.FinishedBatches);
            Assert.Equal(1, failedWrite.CancelledBatches);
            Assert.Equal(alreadyClosed ? 0 : 2, failedWrite.PendingPoints);
        }
        finally
        {
            channel.Writer.TryComplete();
            AcquisitionQueue.CancelPending(channel.Reader);
        }

        var done = _queue.Metrics.Snapshot();
        Assert.Equal(done.AcceptedBatches, done.FinishedBatches);
        Assert.Equal(done.AcceptedBatches, done.CancelledBatches);
        Assert.Equal(0, done.PendingBatches);
        Assert.Equal(0, done.PendingPoints);
        using (await _queue.StartAsync(Sample(16385), _timeout.Token))
            Assert.Equal(1, _queue.Metrics.Snapshot().PendingBatches);
    }

    /// <summary>消费者退出后两份目标引用仍保留原配置和预算。最后一份引用归还才允许热更新并累计一次失败。</summary>
    [Fact]
    public async Task LastTargetReleasesTheBatchBudgetAndAllowsConfigurationPublication()
    {
        var point = new AddressModelCore { Address = "D0", Length = 1, Topic = "before" };
        var device = new ProjectTreeViewModelCore(new PluginConfigModel { Name = "driver" }) { Name = "device" };
        var target = new PluginConfigModel { Name = "sink", Type = PluginType.Mq };
        device.Details.Add(new ProjectDetailsTreeViewModelCore(point, [new ProjectDetailsTreeViewModelCore(target)]));
        string? published = null;
        async Task ApplyAsync()
        {
            await _operation.WaitAsync(_timeout.Token);
            try
            {
                await _settings.ApplyAsync(device, new HashSet<string>(), () => false, () => _settings.Initialized,
                    () => throw new InvalidOperationException("修改主题不应停止采集"),
                    (_, bindings, _) => published = bindings.Keys.Single().Topic, _timeout.Token);
            }
            finally { _operation.Release(); }
        }

        await ApplyAsync();
        await _queue.WriteAsync(_channel.Writer, Sample(9), _timeout.Token);
        var batch = await ReadAsync();
        Retain(batch);
        Retain(batch);
        Task update;
        try
        {
            try
            {
                using (batch)
                {
                    batch.Fail();
                    point.Topic = "after";
                    update = ApplyAsync();
                    Assert.False(update.IsCompleted);
                }
                Assert.Equal(9, _queue.Metrics.Snapshot().PendingPoints);
                batch.Fail();
            }
            finally { batch.Dispose(); }
            Assert.Equal("before", published);
            Assert.False(update.IsCompleted);
            Assert.Equal(0, _queue.Metrics.Snapshot().FinishedBatches);
        }
        finally { batch.Dispose(); }

        await update.WaitAsync(_timeout.Token);
        Assert.Equal("after", published);
        var done = _queue.Metrics.Snapshot();
        Assert.Equal(1, done.FinishedBatches);
        Assert.Equal(1, done.FailedBatches);
        Assert.Equal(0, done.CancelledBatches);
        Assert.Equal(0, done.PendingBatches);
        Assert.Equal(0, done.PendingPoints);
    }
}
