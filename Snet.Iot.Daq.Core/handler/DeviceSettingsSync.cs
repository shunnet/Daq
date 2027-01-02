using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using System.Collections.Concurrent;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 单台设备的配置同步。宿主的操作门串行管理启停与改配，批次门只协调运行中切换转发目标。
/// Web 传入项目树锁，WPF 由调度线程读取配置。两端均不得持有项目树锁等待驱动或消息插件。
/// </summary>
public sealed class DeviceSettingsSync
{
    /// <summary>读项目树时与宿主的编辑操作互斥，WPF 由调度线程保证读取期间不会收到新的编辑。</summary>
    private readonly object _treeLock;

    /// <summary>宿主现有的启停操作门。排队等待发送时暂时归还给停采、释放和后续同步命令。</summary>
    private readonly SemaphoreSlim _operationGate;

    /// <summary>仅在操作门内递增。等待时若另一次配置同步已开始，旧请求不得覆盖较新的项目节点。</summary>
    private long _revision;

    /// <summary>一次驱动事件可能包含多张地址表。只有整批消费完毕，才能替换配置及关闭旧连接。</summary>
    private readonly SemaphoreSlim _batchGate = new(1, 1);

    /// <summary>只保护接纳计数和归零通知。消息目标完成时不需要取得批次门或宿主操作门。</summary>
    private readonly Lock _admissionLock = new();

    /// <summary>已接纳且尚未完成全部目标发送的批次数，包括还在目标队列中等待的批次。</summary>
    private int _admitted;

    /// <summary>仅在配置确实需要等待旧批次时创建，正常转发不为每个批次分配完成源。</summary>
    private TaskCompletionSource? _drained;

    /// <summary>最近一次成功发布的两份摘要。未提交的编辑不能提前改变正在运行的转发规则。</summary>
    private (string Acquisition, string Forwarding) _signature;

    /// <summary>路径冲突变化需要重建 UA 注册，与设备自身的配置变更分开判断。</summary>
    private bool _blocked;

    /// <summary>创建与单台设备同寿命的同步器。</summary>
    /// <param name="operationGate">当前设备独占的操作门，调用 ApplyAsync 前由宿主取得。</param>
    /// <param name="projectTreeLock">多线程宿主读写项目树时共用的锁。由调度线程独占时可省略。</param>
    public DeviceSettingsSync(SemaphoreSlim operationGate, object? projectTreeLock = null)
    {
        _operationGate = operationGate;
        _treeLock = projectTreeLock ?? new object();
    }

    /// <summary>Web 构造函数已经按当前项目建立初始快照，首次同步时可复用其图谱和地址副本。</summary>
    /// <param name="operationGate">当前设备独占的操作门，调用 ApplyAsync 前由宿主取得。</param>
    /// <param name="projectTreeLock">与宿主共用的项目树锁，构造时已持有该锁。</param>
    /// <param name="node">用于建立初始图谱的项目设备。</param>
    /// <param name="bindings">初始图谱实际使用的地址映射。</param>
    public DeviceSettingsSync(SemaphoreSlim operationGate, object projectTreeLock, IProjectTreeViewModel node,
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> bindings) : this(operationGate, projectTreeLock)
        => _signature = DeviceSettings.Signatures(node, bindings);

    /// <summary>只在启动尚未返回期间发布取消源。停止请求不需要等待被订阅操作占有的操作门。</summary>
    private CancellationTokenSource? _starting;
    private int _stopRequests;

    /// <summary>在操作门内、首次异步打开前登记订阅。已开始排队的停采请求也能打断这一轮启动。</summary>
    public CancellationTokenSource BeginSubscription()
    {
        var session = new CancellationTokenSource();
        Interlocked.Exchange(ref _starting, session);
        if (Volatile.Read(ref _stopRequests) > 0) session.Cancel();
        return session;
    }

    /// <summary>订阅完成或失败后，停止命令重新按原有操作门串行执行。</summary>
    public void EndSubscription() => Interlocked.Exchange(ref _starting, null);

    /// <summary>
    /// 停采、重启与释放共用的操作入口。部分驱动会在订阅返回前同步推送大量批次，
    /// 先取消尚在启动的订阅，解除等待容量与等待停采互相依赖的情况。调用方负责归还操作门。
    /// </summary>
    public async Task EnterStopAsync()
    {
        Interlocked.Increment(ref _stopRequests);
        try
        {
            CancelSubscription(Volatile.Read(ref _starting));
            await _operationGate.WaitAsync();
        }
        finally { Interlocked.Decrement(ref _stopRequests); }
    }

    /// <summary>插件可能在令牌上注册任意清理逻辑。记录回调异常，仍须继续等待消费任务并释放连接。</summary>
    public static void CancelSubscription(CancellationTokenSource? session)
    {
        try { session?.Cancel(); }
        catch (ObjectDisposedException) { /* 启动恰好已经失败并释放本代取消源。 */ }
        catch (AggregateException ex) { System.Diagnostics.Trace.TraceError(ex.Flatten().Message); }
    }

    /// <summary>首次同步才按项目配置执行随软件启动，预建快照不视作已同步。</summary>
    public bool Initialized { get; private set; }

    /// <summary>托盘依据当前转发签名判断是否需要重新读取绑定关系。</summary>
    public string? ForwardingSignature => _signature.Forwarding;

    /// <summary>开始处理本次驱动事件。取消等待后未取得批次门，调用方无需释放。</summary>
    /// <param name="token">本次订阅的停止令牌。</param>
    public Task BeginBatchAsync(CancellationToken token) => _batchGate.WaitAsync(token);

    /// <summary>驱动事件已处理完毕，调用方须在 finally 中释放，包含失败及取消路径。</summary>
    public void EndBatch() => _batchGate.Release();

    /// <summary>
    /// 接纳一个使用当前配置的批次。只在计数时持有批次门，允许后续批次继续排队。
    /// 取得资格后当前配置在最后一个目标完成前保持有效，取消或入队失败也必须归还一次。
    /// </summary>
    /// <param name="token">本次订阅的停止令牌。等待被取消时不增加计数。</param>
    internal async ValueTask AdmitAsync(CancellationToken token)
    {
        await _batchGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            lock (_admissionLock) _admitted++;
        }
        finally { _batchGate.Release(); }
    }

    /// <summary>
    /// 当前批次的最后一个目标已退出。完成通知移到锁外，避免在消息消费者中同步执行配置切换。
    /// 配置同步等待期间可能持有批次门，归还路径不能再等待该门。
    /// </summary>
    internal void CompleteBatch()
    {
        TaskCompletionSource? drained;
        lock (_admissionLock)
        {
            if (_admitted == 0) throw new InvalidOperationException("当前设备没有待完成的转发批次");
            if (--_admitted != 0) return;
            drained = _drained;
            _drained = null;
        }
        drained?.TrySetResult();
    }

    /// <summary>只在持有批次门时检查，门内不能接纳新的批次，因此归零后直到发布结束均保持空闲。</summary>
    private bool HasAdmittedBatches
    {
        get { lock (_admissionLock) return _admitted != 0; }
    }

    /// <summary>持有批次门时等待所有旧目标退出。取消只终止本次等待，不能伪造其他目标已完成。</summary>
    private Task WaitForAdmittedBatchesAsync(CancellationToken stopping)
    {
        Task pending;
        lock (_admissionLock)
        {
            if (_admitted == 0) return Task.CompletedTask;
            pending = (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        return pending.WaitAsync(stopping);
    }

    /// <summary>
    /// 在途发送可能要等停采令牌才能完成，排队时必须允许停采命令进入。
    /// 到达批次边界后仅尝试立即取回操作门，避免连续批次抢先。若有其他命令在执行，
    /// 必须先放开批次门再等待操作门，否则重启期间新订阅的消费者可能无法处理首批数据。
    /// </summary>
    /// <param name="stopping">管理器等待配置同步退出之前发出的全局停采信号。</param>
    /// <returns>返回时宿主一定重新持有操作门。真表示还持有批次门，假表示本轮需要重新判断。</returns>
    private async Task<bool> WaitBetweenBatchesAsync(CancellationToken stopping)
    {
        _operationGate.Release();
        var held = false;
        var resumed = false;
        try
        {
            await _batchGate.WaitAsync(stopping);
            held = true;
            await WaitForAdmittedBatchesAsync(stopping);
            stopping.ThrowIfCancellationRequested();
            resumed = _operationGate.Wait(0);
            return resumed;
        }
        finally
        {
            if (!resumed)
            {
                // 停采或重启可能正持有操作门并等待消费者退出。取消等待时也必须按相同顺序归还。
                if (held) _batchGate.Release();
                await _operationGate.WaitAsync();
            }
        }
    }

    /// <summary>
    /// 设备操作门内比较配置，必要时先等待消费或停采，再读取最新版本。
    /// 仅在变更时创建与项目树隔离的地址副本，提交失败时保留原摘要，允许下次重试。
    /// </summary>
    /// <param name="node">本次刷新对应的设备节点。</param>
    /// <param name="duplicatePaths">本次项目同步中无法唯一确定的设备路径。</param>
    /// <param name="disposed">归还操作门后设备可能已释放，需在继续提交前重新检查。</param>
    /// <param name="hasDriver">检查当前是否仍持有需要在重配采集时停止的驱动。</param>
    /// <param name="stopAsync">宿主原有停采与清理流程，调用时已退出项目树锁及批次门。</param>
    /// <param name="publish">同步发布内存快照及宿主元数据。无变更时只刷新元数据，不保留项目树引用的地址表。</param>
    /// <param name="stopping">宿主整体停采或退出时取消对在途转发的等待，先停旧订阅再提交，不重新启动。</param>
    /// <returns>是否需要按原运行状态恢复采集。设备已释放或请求过期时返回空。</returns>
    public async Task<bool?> ApplyAsync(IProjectTreeViewModel node, IReadOnlySet<string> duplicatePaths,
        Func<bool> disposed, Func<bool> hasDriver, Func<Task> stopAsync,
        Action<DeviceChangeKind, ConcurrentDictionary<IAddressModel, List<PluginConfigModel>>, bool> publish,
        CancellationToken stopping = default)
    {
        var revision = ++_revision;
        var stopped = false;
        var waitForBatch = false;
        while (true)
        {
            var held = false;
            if (waitForBatch)
            {
                try { held = await WaitBetweenBatchesAsync(stopping); }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    // 管理器需先等待配置同步才会逐台停采。此时已取回操作门，先按原契约停止本设备，
                    // 等待正在发送的插件退出，再读取最后一版绑定，避免停采时漏掉已保存的修改。
                    if (revision != _revision || disposed()) return null;
                    if (hasDriver()) await stopAsync();
                    stopped = true;
                    waitForBatch = false;
                }
            }
            try
            {
                if (revision != _revision || disposed()) return null;
                lock (_treeLock)
                {
                    var bindings = node.Details.ToAddressMqDictionary();
                    var signature = DeviceSettings.Signatures(node, bindings);
                    var blocked = duplicatePaths.Contains(MqHandler.CreateDeviceSnPrefix(node.GetHierarchyNames()));
                    var change = DeviceSettings.Classify(_signature, signature, blocked != _blocked);
                    if (change != DeviceChangeKind.Acquisition || stopped || !hasDriver())
                    {
                        if (change == DeviceChangeKind.Forwarding && !held)
                        {
                            // 空闲时无须重复遍历点表。若当前仍有发送，只登记等待，退出项目树锁后再异步取得批次门。
                            held = _batchGate.Wait(0);
                            if (!held || HasAdmittedBatches)
                            {
                                // 短暂取得门时仍可能有目标正在发送。先由 finally 释放门，再让出操作门等待归零。
                                // 宿主已要求全停且停采流程已返回，不能在已取消的令牌上反复重试。
                                if (stopped && stopping.IsCancellationRequested) return null;
                                waitForBatch = true;
                                continue;
                            }
                        }
                        if (change != DeviceChangeKind.None) bindings = DeviceSettings.Snapshot(bindings);
                        publish(change, bindings, blocked);
                        _signature = signature;
                        _blocked = blocked;
                        Initialized = true;
                        return stopped && !stopping.IsCancellationRequested;
                    }
                }
            }
            finally { if (held) _batchGate.Release(); }

            // 等待转发期间配置也可能变成采集变更，停采会等待消费者退出，不能占用其所需的批次门。
            await stopAsync();
            stopped = true;
            waitForBatch = false;
        }
    }
}
