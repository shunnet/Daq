using Snet.Core.extend;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@event;
using Snet.Model.@interface;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Snet.Iot.Daq.Core.handler
{
    /// <summary>
    /// 消息传输处理器<br/>
    /// 管理 IMq 实例的生命周期，执行生产、消费等消息传输操作。
    /// 每个传输设备通过 guid 唯一标识，内部使用 ConcurrentDictionary 缓存已打开的实例。
    /// </summary>
    public class MqHandler : CoreUnify<MqHandler, PluginConfigModel>, IDisposable, IAsyncDisposable
    {
        /// <summary>MQ 消息 SN 的层级分隔符，与 OPC UA 节点标识使用同一个字符。</summary>
        private const string SnSeparator = "·";

        /// <summary>从项目和设备名称生成 SN 前缀；设备配置变更时计算一次，采集时直接复用。</summary>
        /// <param name="hierarchy">从根项目到设备的名称快照。</param>
        /// <returns>以分隔符结尾的前缀；名称里的分隔符和百分号经过转义，避免不同层级产生相同 SN。</returns>
        public static string CreateDeviceSnPrefix(IReadOnlyList<string> hierarchy) => hierarchy.Count == 0
            ? string.Empty
            : string.Join(SnSeparator, hierarchy.Select(static name => name.Replace("%", "%25").Replace(SnSeparator, "%C2%B7"))) + SnSeparator;

        /// <summary>
        /// 有参构造函数
        /// </summary>
        /// <param name="basics">插件配置基础数据，包含传输设备类型、连接参数等</param>
        public MqHandler(PluginConfigModel basics) : base(basics) { }

        /// <summary>创建设备独占的 MQ 处理器；多个设备使用同一配置时，停止其中一个不能关闭其他设备的连接。</summary>
        /// <param name="config">消息插件配置；只复制建立连接所需的身份和参数，连接在首次操作时创建。</param>
        /// <returns>由单个设备运行时拥有并负责释放的处理器，不放入全局实例缓存。</returns>
        public static MqHandler CreateScoped(PluginConfigModel config) => new(new PluginConfigModel
        {
            Guid = config.Guid,
            SN = config.SN,
            Name = config.Name,
            Type = config.Type,
            Param = config.Param
        });

        /// <summary>
        /// 已打开的 MQ 实例缓存<br/>
        /// Key = 设备 guid，Value = 对应的 IMq 实例
        /// </summary>
        private readonly ConcurrentDictionary<string, IMq> icoMq = new();
        /// <summary>释放为终态；禁止处理器在释放完成后再次创建连接。</summary>
        private int disposed;
        /// <summary>仅用于发布唯一释放任务；插件调用与异步等待均在锁外执行。</summary>
        private readonly object disposalGate = new();
        private Task? disposalTask;

        /// <summary>
        /// 每个 guid 对应的数据事件委托缓存<br/>
        /// 修复：原先使用单个共享字段，多设备场景下会导致事件泄漏和委托覆盖
        /// </summary>
        private readonly ConcurrentDictionary<string, EventHandlerAsync<EventDataResult>> _dataHandlers = new();

        /// <summary>
        /// 每个 guid 对应的信息事件委托缓存<br/>
        /// 修复：原先使用单个共享字段，多设备场景下会导致事件泄漏和委托覆盖
        /// </summary>
        private readonly ConcurrentDictionary<string, EventHandlerAsync<EventInfoResult>> _infoHandlers = new();

        /// <summary>
        /// 数据事件回调：将底层 IMq 的数据事件转发到上层
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">数据事件结果</param>
        /// <param name="guid">触发事件的设备 guid</param>
        private async Task Operate_OnDataEventAsync(object? sender, EventDataResult e, string guid)
        {
            await OnDataEventHandlerAsync(guid, e);
        }

        /// <summary>
        /// 信息事件回调：将底层 IMq 的信息事件转发到上层
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">信息事件结果</param>
        /// <param name="guid">触发事件的设备 guid</param>
        private async Task Operate_OnInfoEventAsync(object? sender, EventInfoResult e, string guid)
        {
            await OnInfoEventHandlerAsync(guid, e);
        }

        /// <summary>同步兼容入口，等待同一释放任务结束。UI 线程应使用 DisposeAsync，避免阻塞需要该线程完成的插件操作。</summary>
        public override void Dispose() => GetDisposalTask().GetAwaiter().GetResult();

        /// <summary>终止连接创建，等待当前打开操作退出，退订事件并释放全部连接；重复调用等待同一任务。</summary>
        /// <returns>所有连接和基类缓存清理完成后的任务；插件异常汇总为 AggregateException。</returns>
        public override ValueTask DisposeAsync() => new(GetDisposalTask());

        /// <summary>先发布唯一任务和终态，再在锁外执行清理，避免同步回调重入时重复释放。</summary>
        private Task GetDisposalTask()
        {
            TaskCompletionSource completion;
            lock (disposalGate)
            {
                if (disposalTask is not null) return disposalTask;
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                disposalTask = completion.Task;
                Volatile.Write(ref disposed, 1);
            }
            _ = CompleteDisposalAsync(completion);
            return completion.Task;
        }

        /// <summary>由公开释放任务拥有的清理流程；一个插件失败仍继续释放其他连接，并最终报告汇总异常。</summary>
        /// <param name="completion">将成功或失败传递给全部释放调用方的完成源。</param>
        private async Task CompleteDisposalAsync(TaskCompletionSource completion)
        {
            try
            {
                await _openGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var errors = new List<Exception>();
                    foreach (var item in icoMq.ToArray())
                    {
                        if (!icoMq.TryRemove(item.Key, out var connection)) continue;
                        try
                        {
                            if (_dataHandlers.TryRemove(item.Key, out var dataHandler)) connection.OnDataEventAsync -= dataHandler;
                            if (_infoHandlers.TryRemove(item.Key, out var infoHandler)) connection.OnInfoEventAsync -= infoHandler;
                        }
                        catch (Exception ex) { errors.Add(ex); }
                        try { await connection.DisposeAsync().ConfigureAwait(false); }
                        catch (Exception ex) { errors.Add(ex); }
                    }
                    _dataHandlers.Clear();
                    _infoHandlers.Clear();

                    try { await base.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception ex) { errors.Add(ex); }
                    if (errors.Count > 0) throw new AggregateException("插件连接释放失败", errors);
                }
                finally { _openGate.Release(); }
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        }

        /// <summary>连接创建与释放共用的异步门，不能在处理器释放后留下迟到的新连接。</summary>
        private readonly SemaphoreSlim _openGate = new(1, 1);

        /// <summary>
        /// 打开或获取指定 guid 的 MQ 实例<br/>
        /// 1. 若缓存中不存在则通过插件工厂创建新实例<br/>
        /// 2. 检查连接状态，未连接时注册事件并执行打开操作<br/>
        /// 3. 使用 per-guid 字典管理事件委托，确保多设备场景下事件正确注册和注销
        /// </summary>
        /// <param name="guid">设备唯一标识符</param>
        /// <returns>MQ 实例和操作结果的元组</returns>
        private async Task<(IMq operate, OperateResult result)> OpenAsync(string guid)
        {
            await _openGate.WaitAsync();
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                if (!icoMq.TryGetValue(guid, out IMq? operate))
                {
                    IMq? newOperate = await basics.CreateNewObjectAsync<IMq>();
                    if (newOperate is null)
                        return (default!, OperateResult.CreateFailureResult("插件尚未加载".GetLanguageValue(Core.LanguageOperate)));
                    if (Volatile.Read(ref disposed) != 0)
                    {
                        await newOperate.DisposeAsync();
                        throw new ObjectDisposedException(GetType().Name);
                    }
                    operate = icoMq.GetOrAdd(guid, newOperate!);
                    // 若竞态导致当前实例未被采用，释放多余实例
                    if (!ReferenceEquals(operate, newOperate) && newOperate != null)
                    {
                        await newOperate.DisposeAsync();
                    }
                }

                if (operate == null)
                {
                    return (default, OperateResult.CreateFailureResult("插件尚未加载".GetLanguageValue(Core.LanguageOperate)));
                }

                // 获取驱动状态
                OperateResult result = await operate.GetStatusAsync();

                // 未连接时执行事件注册和打开操作
                if (!result.Status)
                {
                    // 注销该 guid 旧的数据事件处理程序，避免重复订阅
                    if (_dataHandlers.TryRemove(guid, out var oldDataHandler))
                        operate.OnDataEventAsync -= oldDataHandler;

                    // 创建并缓存该 guid 专属的数据事件委托
                    EventHandlerAsync<EventDataResult> newDataHandler = async (sender, e) => await Operate_OnDataEventAsync(sender, e, guid);
                    _dataHandlers[guid] = newDataHandler;
                    operate.OnDataEventAsync += newDataHandler;

                    // 注销该 guid 旧的信息事件处理程序，避免重复订阅
                    if (_infoHandlers.TryRemove(guid, out var oldInfoHandler))
                        operate.OnInfoEventAsync -= oldInfoHandler;

                    // 创建并缓存该 guid 专属的信息事件委托
                    EventHandlerAsync<EventInfoResult> newInfoHandler = async (sender, e) => await Operate_OnInfoEventAsync(sender, e, guid);
                    _infoHandlers[guid] = newInfoHandler;
                    operate.OnInfoEventAsync += newInfoHandler;

                    // 执行打开操作
                    result = await operate.OnAsync();
                }
                return (operate, result);
            }
            finally { _openGate.Release(); }
        }

        /// <summary>该设备本次连接成功提交给插件的消息总数，供图谱按观察间隔计算实际速率。</summary>
        public long SentCount => Interlocked.Read(ref _sentCount);
        private long _sentCount;

        /// <summary>最近一次发送的结果。尚未尝试时为空，连接失败或插件抛出异常时为 false。</summary>
        public bool? LastSendSucceeded => Volatile.Read(ref _lastSend) switch { 0 => null, 1 => true, _ => false };
        private int _lastSend;
        private long _lastAttempt;
        private long _onlineSince;
        private long _lastDurationMs;

        /// <summary>最近一次发送完成时间，使用 Unix 毫秒，零表示尚未发送。</summary>
        internal long LastAttempt => Interlocked.Read(ref _lastAttempt);

        /// <summary>连续发送成功的起始时间，失败时清零。仅依据插件返回值，不主动探测 Broker。</summary>
        internal long OnlineSince => Interlocked.Read(ref _onlineSince);

        /// <summary>最近一次调用的端到端耗时（毫秒），包含按需连接、序列化和插件发送。</summary>
        internal long LastDurationMs => Interlocked.Read(ref _lastDurationMs);

        /// <summary>
        /// 向指定主题生产单条消息<br/>
        /// 根据地址配置决定是否精简数据，序列化后发送
        /// </summary>
        /// <param name="guid">传输设备唯一标识符</param>
        /// <param name="address">地址模型，包含主题、精简值设置、编码类型等</param>
        /// <param name="value">待发送的地址值数据</param>
        /// <param name="deviceSnPrefix">设备的完整路径前缀；为空时保留采样原有 SN。</param>
        /// <returns>操作结果，包含生产成功/失败状态</returns>
        public async Task<OperateResult> ProduceAsync(string guid, IAddressModel address, AddressValue value, string? deviceSnPrefix = null)
        {
            var started = Stopwatch.GetTimestamp();
            var success = false;
            try
            {
                var open = await OpenAsync(guid);
                if (!open.result.Status) return open.result;

                string content = SerializeValue(address, value, deviceSnPrefix);
                var result = await open.operate.ProduceAsync(address.Topic, content, address.EncodingType.GetEncoding());
                success = result.Status;
                if (success) Interlocked.Increment(ref _sentCount);
                return result;
            }
            finally
            {
                // 不拦截驱动异常，调用方仍按原有路径记录失败原因。
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Interlocked.Exchange(ref _lastAttempt, now);
                Interlocked.Exchange(ref _lastDurationMs, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (success) Interlocked.CompareExchange(ref _onlineSince, now, 0);
                else Interlocked.Exchange(ref _onlineSince, 0);
                Volatile.Write(ref _lastSend, success ? 1 : -1);
            }
        }

        /// <summary>构造发送快照，只替换消息 SN。原采样对象可能同时被其他订阅者使用，不允许修改。</summary>
        /// <param name="address">消息对应的逻辑点位配置；解包后仍使用原配置的 SN。</param>
        /// <param name="value">待序列化的采样值。</param>
        /// <param name="deviceSnPrefix">设备路径前缀。</param>
        /// <returns>精简或完整格式的 JSON 消息。</returns>
        internal static string SerializeValue(IAddressModel address, AddressValue value, string? deviceSnPrefix)
        {
            string sn = string.IsNullOrEmpty(deviceSnPrefix) ? value.SN : deviceSnPrefix + address.Guid;
            if (address.SimplifyValue)
            {
                var payload = value.GetSimplify();
                payload.SN = sn;
                return payload.ToJson(true);
            }
            if (string.IsNullOrEmpty(deviceSnPrefix)) return value.ToJson(true);
            var snapshot = new AddressValue
            {
                Quality = value.Quality,
                ResultValue = value.ResultValue,
                OriginalValue = value.OriginalValue,
                Message = value.Message,
                Time = value.Time
            }.SET(value);
            snapshot.SN = sn;
            return snapshot.ToJson(true);
        }

        /// <summary>
        /// 批量并行生产多条消息<br/>
        /// 使用 Task.WhenAll 并行发送，ConcurrentBag 收集错误，确保线程安全
        /// </summary>
        /// <param name="guid">传输设备唯一标识符</param>
        /// <param name="values">地址与值的映射字典</param>
        /// <returns>操作结果，包含批量生产状态，失败时返回详细错误信息</returns>
        public async Task<OperateResult> ProduceAsync(string guid, IDictionary<IAddressModel, AddressValue> values)
        {
            //打开
            (IMq operate, OperateResult result) open = await OpenAsync(guid);

            //状态
            if (!open.result.Status)
            {
                return open.result;
            }

            IMq mq = open.operate;
            ConcurrentBag<string> errors = new();
            List<Task> tasks = new(values.Count);
            foreach (var item in values)
            {
                var key = item.Key;
                var value = item.Value;

                tasks.Add(ProduceSingleAsync(mq, key, value, errors));
            }
            await Task.WhenAll(tasks);
            if (!errors.IsEmpty)
            {
                return OperateResult.CreateFailureResult(string.Join(Environment.NewLine, errors));
            }
            return OperateResult.CreateSuccessResult("Produce success");
        }

        /// <summary>
        /// 单条生产（提取自批量循环，避免 Task.Run 包装 IO 密集型操作）
        /// </summary>
        private static async Task ProduceSingleAsync(IMq mq, IAddressModel key, AddressValue value, ConcurrentBag<string> errors)
        {
            try
            {
                string content = SerializeValue(key, value, null);

                var result = await mq.ProduceAsync(key.Topic, content, key.EncodingType.GetEncoding());

                if (!result.GetDetails(out string? msg))
                {
                    errors.Add($"{key.Address} {msg}");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{key.Address} {ex.Message}");
            }
        }

        /// <summary>
        /// 从指定主题消费消息<br/>
        /// 订阅后设备将持续推送该主题的消息到数据事件
        /// </summary>
        /// <param name="guid">传输设备唯一标识符</param>
        /// <param name="topic">订阅的消息主题</param>
        /// <returns>操作结果，包含消费订阅成功/失败状态</returns>
        public async Task<OperateResult> ConsumerAsync(string guid, string topic)
        {
            // 打开或获取传输设备实例
            (IMq operate, OperateResult result) open = await OpenAsync(guid);

            if (!open.result.Status)
            {
                return open.result;
            }

            // 执行消费订阅
            return await open.operate.ConsumeAsync(topic);
        }
    }
}
