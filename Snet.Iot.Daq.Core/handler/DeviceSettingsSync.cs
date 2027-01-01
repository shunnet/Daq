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
    /// 在途发送可能要等停采令牌才能完成，排队时必须允许停采命令进入。
    /// 到达批次边界后仅尝试立即取回操作门，避免连续批次抢先。若有其他命令在执行，
    /// 必须先放开批次门再等待操作门，否则重启期间新订阅的消费者可能无法处理首批数据。
    /// </summary>
    /// <param name="stopping">管理器等待配置同步退出之前发出的全局停采信号。</param>
    /// <returns>返回时宿主一定重新持有操作门。真表示还持有批次门，假表示本轮需要重新判断。</returns>
    private async Task<bool> WaitBetweenBatchesAsync(CancellationToken stopping)
    {
        _operationGate.Release();
        var resumed = false;
        try
        {
            await _batchGate.WaitAsync(stopping);
            resumed = _operationGate.Wait(0);
            if (!resumed) _batchGate.Release();
            return resumed;
        }
        finally
        {
            if (!resumed) await _operationGate.WaitAsync();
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
                            if (!held)
                            {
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
