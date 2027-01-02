using Snet.Iot.Daq.Core.data;
using Snet.Log;
using Snet.Model.data;
using System.Buffers;
using System.Diagnostics;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 设备内一个目标的有序发送通路。单个消费循环组装消息块，目标任务只读已移交的块。
/// 不同目标没有共同的发送锁，插件同步阻塞也不会占住解包线程。
/// </summary>
/// <param name="plugin">本轮路由独占的插件配置。</param>
/// <param name="handler">当前设备独占的消息连接。</param>
/// <param name="report">宿主结果通知，保留原日志、节流和状态处理。</param>
/// <param name="token">本轮订阅的停止信号。</param>
internal sealed class ForwardingLane(PluginConfigModel plugin, MqHandler handler,
    Func<PluginConfigModel, string, OperateResult, CancellationToken, Task> report, CancellationToken token)
{
    /// <summary>限制单块消息数和估算字节数。超大单条直接独占一块，保持插件的一次调用语义。</summary>
    private const int BlockSize = 512, BlockBytes = 512 * 1024, MaxBytes = 4 * 1024 * 1024;

    /// <summary>缓冲区仅由组装方访问，空闲时不保留已用报文。</summary>
    private ForwardingMessage[]? _buffer;
    private int _count;
    private long _bytes, _pendingBytes, _busySince;

    /// <summary>只查询本轮处理器已就绪的连接能力。首次接纳和重连期间不提前打开插件。</summary>
    internal bool CanSendUtf8 => handler.CanSendUtf8(plugin.Guid);

    /// <summary>当前目标的队尾。每次派发串接前一次任务，停采时等待末尾即覆盖全部在途调用。</summary>
    internal Task Tail { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 单消费者同步追加到当前块。仅在开启新块且通路积压时返回假，此时尚未写入报文，
    /// 由调用方等待该通路后从同一条继续，不能重复发送已接纳此点的前序目标。
    /// </summary>
    /// <param name="message">本点已经构建好的报文，不再访问驱动的可变采样。</param>
    /// <param name="batch">在发送块移交时保留的批次凭据。</param>
    internal bool TryAppend(in ForwardingMessage message, AcquisitionBatch batch)
    {
        if (_buffer is null)
        {
            // 只等待本次实际命中的目标，旧批次中不相关的故障目标不能阻止其他地址发送。
            if (!Tail.IsCompleted && (Volatile.Read(ref _pendingBytes) >= MaxBytes ||
                Stopwatch.GetElapsedTime(_busySince) >= TimeSpan.FromSeconds(5)))
                return false;
            token.ThrowIfCancellationRequested();
            // 单点事件只借小数组。目标稀疏时也不因一条报文固定占用整块内存。
            _buffer = ArrayPool<ForwardingMessage>.Shared.Rent(Math.Clamp(batch.Points, 1, BlockSize));
        }
        _buffer[_count++] = message;
        _bytes += 32L + 2L * message.Payload.Length;
        if (_count >= _buffer.Length || _bytes >= BlockBytes) Flush(batch);
        return true;
    }

    /// <summary>移交当前块和批次引用。只有组装方可修改队尾，不在每个点位上加锁。</summary>
    internal void Flush(AcquisitionBatch batch)
    {
        if (_buffer is null) return;
        if (Tail.IsCompleted) _busySince = Stopwatch.GetTimestamp();
        batch.Retain();
        Interlocked.Add(ref _pendingBytes, _bytes);
        Tail = SendAsync(Tail, _buffer, _count, _bytes, batch);
        _buffer = null;
        _count = 0;
        _bytes = 0;
    }

    /// <summary>等待同目标上一块完成，再在后台顺序发送。停止时不再发下一条，但仍等待当前调用退出后才归还缓冲。</summary>
    private async Task SendAsync(Task previous, ForwardingMessage[] messages, int count, long bytes, AcquisitionBatch batch)
    {
        try
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            for (int i = 0; i < count && !token.IsCancellationRequested; i++)
            {
                var message = messages[i];
                try
                {
                    var result = await handler.ProducePayloadAsync(plugin.Guid, message.Topic, message.Payload, message.Encoding, token)
                        .ConfigureAwait(false);
                    if (!result.Status) batch.Fail();
                    await report(plugin, message.Address, result, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    // 宿主通知也可能抛错，不能让一个回调中断这个目标的后续点位。
                    batch.Fail();
                    try { await LogHelper.ErrorAsync($"[ MQ ] {plugin.Name} / {message.Address}: {ex.Message}"); }
                    catch (Exception logError) { Trace.TraceError(logError.Message); }
                }
            }
        }
        finally
        {
            Array.Clear(messages, 0, count);
            ArrayPool<ForwardingMessage>.Shared.Return(messages);
            Interlocked.Add(ref _pendingBytes, -bytes);
            batch.Dispose();
        }
    }
}
