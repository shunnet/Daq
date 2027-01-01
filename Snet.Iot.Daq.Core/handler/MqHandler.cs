using Snet.Core.extend;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@event;
using Snet.Model.@interface;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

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
        public static MqHandler CreateScoped(PluginConfigModel config) => new(config.ConnectionSnapshot());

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
        /// 2. 在检查状态前注册事件，未连接时执行打开操作<br/>
        /// 3. 使用 per-guid 字典管理事件委托，确保多设备场景下事件正确注册和注销
        /// </summary>
        /// <param name="guid">设备唯一标识符</param>
        /// <param name="token">设备订阅停止时一并取消可中断的连接操作，独立调用保持原行为。</param>
        /// <returns>MQ 实例和操作结果的元组</returns>
        /// <remarks>该私有返回值由调用方就地等待一次。同步状态检查不分配 Task，异步连接由框架回收状态机。</remarks>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<(IMq operate, OperateResult result)> OpenAsync(string guid, CancellationToken token = default)
        {
            await _openGate.WaitAsync(token);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                if (!icoMq.TryGetValue(guid, out IMq? operate))
                {
                    IMq? newOperate = await basics.CreateNewObjectAsync<IMq>();
                    if (newOperate is null)
                        return (default!, OperateResult.CreateFailureResult("插件尚未加载".GetLanguageValue(Core.LanguageOperate) ?? "插件尚未加载"));
                    if (Volatile.Read(ref disposed) != 0)
                    {
                        await newOperate.DisposeAsync();
                        throw new ObjectDisposedException(GetType().Name);
                    }
                    // 创建和清理共用 _openGate；持有期间只有当前调用可以写入连接缓存。
                    icoMq[guid] = operate = newOperate;
                }

                // 首次检查时插件可能已连接。保持同一实例的事件注册，避免重连间隙丢消息或重复绑定。
                if (!_dataHandlers.ContainsKey(guid) || !_infoHandlers.ContainsKey(guid))
                    RegisterEvents(guid, operate);

                token.ThrowIfCancellationRequested();
                OperateResult result = await operate.GetStatusAsync(token);
                if (!result.Status) result = await operate.OnAsync(token);
                return (operate, result);
            }
            finally { _openGate.Release(); }
        }

        /// <summary>把捕获 Guid 的事件委托限制在首次绑定路径，避免每次状态查询都为捕获参数分配闭包。
        /// 仅在持有连接门时调用。若上次部分注册失败，补齐缺少的委托即可。</summary>
        /// <param name="guid">当前目标标识，用于向宿主报告真实来源。</param>
        /// <param name="operate">本目标正在复用的插件连接。</param>
        private void RegisterEvents(string guid, IMq operate)
        {
            if (!_dataHandlers.ContainsKey(guid))
            {
                EventHandlerAsync<EventDataResult> data = (_, e) => OnDataEventHandlerAsync(guid, e);
                operate.OnDataEventAsync += data;
                _dataHandlers[guid] = data;
            }
            if (!_infoHandlers.ContainsKey(guid))
            {
                EventHandlerAsync<EventInfoResult> info = (_, e) => OnInfoEventHandlerAsync(guid, e);
                operate.OnInfoEventAsync += info;
                _infoHandlers[guid] = info;
            }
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

        /// <summary>最近一次目标调用耗时（毫秒），包含按需连接和插件发送。多目标共用的序列化不重复计时。</summary>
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
        public Task<OperateResult> ProduceAsync(string guid, IAddressModel address, AddressValue value, string? deviceSnPrefix = null)
            => ProduceCoreAsync(guid, address, value, deviceSnPrefix, null, default).AsTask();

        /// <summary>
        /// 在单个驱动批次内按绑定顺序逐目标发送，同一点位只序列化一次。各插件的连接、计数及失败回调独立，
        /// 停采时等待当前插件退出，不再调用后续目标。报文仅属于当前采样，不跨点位或跨批次缓存。
        /// </summary>
        /// <param name="handlers">单设备独占的连接缓存，由本设备唯一消费者更新。</param>
        /// <param name="plugins">当前逻辑点绑定的目标，已与编辑中的项目配置隔离。</param>
        /// <param name="address">绑定的逻辑地址，决定主题、SN 和精简格式。</param>
        /// <param name="value">采集值，保持原始 SN 不变。</param>
        /// <param name="deviceSnPrefix">当前设备的完整路径前缀。</param>
        /// <param name="report">宿主在每次发送完成后沿用原有的状态通知或失败日志。</param>
        /// <param name="token">本批次所属订阅的停止令牌。</param>
        /// <param name="unpackedAddress">解包时用于错误定位的子点名称。子点沿用采样编码，无须为每条消息另建绑定模型。</param>
        public static async ValueTask ForwardAsync(ConcurrentDictionary<string, MqHandler> handlers,
            List<PluginConfigModel> plugins, IAddressModel address, AddressValue value, string deviceSnPrefix,
            Func<PluginConfigModel, string, OperateResult, CancellationToken, Task> report, CancellationToken token,
            string? unpackedAddress = null)
        {
            if (plugins.Count == 0 || token.IsCancellationRequested) return;
            var payload = SerializeValue(address, value, deviceSnPrefix);
            var encoding = unpackedAddress is null ? address.EncodingType : value.EncodingType;
            var name = unpackedAddress ?? address.Address;
            foreach (var plugin in plugins)
            {
                if (token.IsCancellationRequested) return;
                if (!handlers.TryGetValue(plugin.Guid, out var handler))
                    handlers[plugin.Guid] = handler = CreateScoped(plugin);
                var result = await handler.ProduceCoreAsync(plugin.Guid, address, value, deviceSnPrefix, payload, token, encoding);
                await report(plugin, name, result, token);
            }
        }

        /// <summary>批次退出后仅摘下已删除或参数变更的连接，仍被其他点位引用的相同目标保留计数。
        /// 此处只做同步变更；宿主必须在释放配置读锁后再异步清理返回的旧处理器。</summary>
        /// <param name="handlers">当前设备独占的连接缓存，调用时无进行中的发送。</param>
        /// <param name="next">即将生效的完整绑定，包含未变化的其他点位。</param>
        /// <returns>需要由调用方异步释放的失效处理器。</returns>
        public static List<MqHandler> DetachRetired(ConcurrentDictionary<string, MqHandler> handlers,
            ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> next)
        {
            if (handlers.IsEmpty) return [];
            var retained = new Dictionary<string, PluginConfigModel>(StringComparer.Ordinal);
            foreach (var (_, list) in next)
                foreach (var target in list) retained.TryAdd(target.Guid, target);
            var retired = new List<MqHandler>();
            foreach (var (id, handler) in handlers)
            {
                if (retained.TryGetValue(id, out var target)
                    && DeviceSettings.SameTarget(handler.basics, target)) continue;
                if (handlers.TryRemove(id, out var old)) retired.Add(old);
            }
            return retired;
        }

        /// <summary>兼容原有单目标接口。共用报文已在循环前生成，单目标调用仍在成功建立连接后序列化。</summary>
        /// <remarks>直接转交每个插件返回的原始结果，不缓存、替换或复写结果对象。公开方法仍返回可重复等待的 Task。</remarks>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<OperateResult> ProduceCoreAsync(string guid, IAddressModel address, AddressValue value,
            string? deviceSnPrefix, string? payload, CancellationToken token, EncodingType encoding = default)
        {
            var started = Stopwatch.GetTimestamp();
            var success = false;
            try
            {
                var open = await OpenAsync(guid, token);
                if (!open.result.Status) return open.result;
                token.ThrowIfCancellationRequested();
                var result = payload is null
                    ? await ProduceValueAsync(open.operate, address, value, deviceSnPrefix)
                    : await open.operate.ProduceAsync(address.Topic, payload, encoding.GetEncoding(), token);
                success = result.Status;
                if (success) Interlocked.Increment(ref _sentCount);
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 设备主动停采时由当前消费者退出，不能作为插件故障继续上报。
                throw;
            }
            catch (Exception ex) when (payload is not null)
            {
                // 仅隔离转发循环中的插件异常，避免中断同一采样的后续目标。公开单目标接口仍向调用方传递异常。
                return OperateResult.CreateFailureResult(ex.GetType().Name);
            }
            finally
            {
                RecordSendResult(started, success);
            }
        }

        /// <summary>记录一次单条或批量发送的最终状态，部分失败也会中断连续在线计时。</summary>
        /// <param name="started">本次调用开始时的高精度计时器刻度。</param>
        /// <param name="success">是否已成功提交本次调用中的所有消息。</param>
        private void RecordSendResult(long started, bool success)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Interlocked.Exchange(ref _lastAttempt, now);
            Interlocked.Exchange(ref _lastDurationMs, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (success) Interlocked.CompareExchange(ref _onlineSince, now, 0);
            else Interlocked.Exchange(ref _onlineSince, 0);
            Volatile.Write(ref _lastSend, success ? 1 : -1);
        }

        /// <summary>测试与正式转发共用地址的主题、序列化规则和字符编码，避免测试结果与实际报文不一致。</summary>
        /// <param name="mq">已经打开的传输插件。</param>
        /// <param name="address">当前逻辑点位的发送配置。</param>
        /// <param name="value">驱动返回的原始采样。</param>
        /// <param name="deviceSnPrefix">可选的设备完整路径前缀。</param>
        /// <returns>传输插件的原始发送结果。</returns>
        internal static Task<OperateResult> ProduceValueAsync(IMq mq, IAddressModel address, AddressValue value,
            string? deviceSnPrefix = null)
            => mq.ProduceAsync(address.Topic, SerializeValue(address, value, deviceSnPrefix), address.EncodingType.GetEncoding());

        /// <summary>构造发送快照，只替换消息 SN。原采样对象可能同时被其他订阅者使用，不允许修改。</summary>
        /// <param name="address">消息对应的逻辑点位配置；解包后仍使用原配置的 SN。</param>
        /// <param name="value">待序列化的采样值。</param>
        /// <param name="deviceSnPrefix">设备路径前缀。</param>
        /// <returns>精简或完整格式的 JSON 消息。</returns>
        internal static string SerializeValue(IAddressModel address, AddressValue value, string? deviceSnPrefix)
        {
            string sn = string.IsNullOrEmpty(deviceSnPrefix) ? value.SN :
                address is AddressModelCore point ? point.ForwardingSn(deviceSnPrefix) : deviceSnPrefix + address.Guid;
            if (address.SimplifyValue) return SerializeSimplified(value, sn);
            if (string.IsNullOrEmpty(deviceSnPrefix)) return value.ToJson(true);

            // AddressValue 的构造函数会生成临时随机 SN 和时间，实际发送时两者都会被覆盖。
            // 借出前清空槽位，动态结果的 JSON 转换器即使在同一线程重入，也只能使用另一份模型。
            var snapshot = _fullPayload ?? new AddressValue();
            _fullPayload = null;
            try
            {
                snapshot.Quality = value.Quality;
                snapshot.ResultValue = value.ResultValue;
                snapshot.OriginalValue = value.OriginalValue;
                snapshot.Message = value.Message;
                snapshot.Time = value.Time;
                snapshot.SET(value);
                snapshot.SN = sn;
                return snapshot.ToJson(true);
            }
            finally
            {
                // 不把地址参数、值、原始字节及插件自定义对象留在线程池中，序列化异常也必须归还空模型。
                snapshot.SET(EmptyAddress);
                snapshot.ResultValue = snapshot.OriginalValue = snapshot.Message = null;
                _fullPayload = snapshot;
            }
        }

        /// <summary>按 SDK 的 SET 契约清空所有继承自地址的引用。只作为复制源，不参与报文生成或发送。</summary>
        private static readonly AddressDetails EmptyAddress = new() { SN = string.Empty, AddressName = string.Empty };

        /// <summary>每个线程最多保留一个空的完整消息模型。仅在同步序列化期间借用，绝不跨 await 使用。</summary>
        [ThreadStatic]
        private static AddressValue? _fullPayload;

        /// <summary>每个线程最多保留一个空的精简消息模型，所有动态内容在返回字符串之前已写入。</summary>
        [ThreadStatic]
        private static AddressValueSimplify? _simplifiedPayload;

        /// <summary>使用与 AddressValue.GetSimplify 相同的模型及字段规则，复用模型但不缓存采样结果。
        /// VAL 是原值的紧凑 JSON 字符串，空值保留 null，时间为原始 Ticks。外层继续由 Snet 的缩进序列化器处理。</summary>
        /// <param name="value">当前采样，支持原有动态对象、数组、字符串和特殊浮点数。</param>
        /// <param name="sn">本次设备路径和逻辑地址生成的标识，或原始采样 SN。</param>
        /// <returns>可由所有目标安全共享的独立消息字符串。</returns>
        private static string SerializeSimplified(AddressValue value, string sn)
        {
            var payload = _simplifiedPayload ?? new AddressValueSimplify();
            _simplifiedPayload = null;
            try
            {
                payload.SN = sn;
                payload.Add = value.AddressName;
                payload.L = value.Length;
                payload.ENC = value.EncodingType;
                payload.Q = value.Quality;
                payload.VAL = value.ResultValue?.ToJson();
                payload.Msg = value.Message;
                payload.Ts = value.Time.Ticks;
                payload.DT = value.AddressDataType;
                return payload.ToJson(true);
            }
            finally
            {
                payload.SN = payload.Add = payload.VAL = payload.Msg = null;
                _simplifiedPayload = payload;
            }
        }

        /// <summary>
        /// 批量并行生产多条消息<br/>
        /// 限制同时在途的消息数，逐条统计成功量，整批完成后归并失败明细。
        /// </summary>
        /// <param name="guid">传输设备唯一标识符</param>
        /// <param name="values">地址与值的映射字典</param>
        /// <returns>操作结果，包含批量生产状态，失败时返回详细错误信息</returns>
        public async Task<OperateResult> ProduceAsync(string guid, IDictionary<IAddressModel, AddressValue> values)
        {
            if (values.Count == 0) return OperateResult.CreateSuccessResult("Produce success");

            var started = Stopwatch.GetTimestamp();
            var success = false;
            try
            {
                var open = await OpenAsync(guid);
                if (!open.result.Status) return open.result;

                ConcurrentBag<string> errors = new();
                // 仅为有限数量的并发工作项创建任务，避免大批量点位同时序列化并占用插件发送队列。
                await Parallel.ForEachAsync(values, async (item, _) =>
                {
                    try
                    {
                        var result = await ProduceValueAsync(open.operate, item.Key, item.Value);
                        if (result.GetDetails(out string? message)) Interlocked.Increment(ref _sentCount);
                        else errors.Add($"{item.Key.Address} {message}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{item.Key.Address} {ex.Message}");
                    }
                });

                success = errors.IsEmpty;
                return success
                    ? OperateResult.CreateSuccessResult("Produce success")
                    : OperateResult.CreateFailureResult(string.Join(Environment.NewLine, errors));
            }
            finally
            {
                RecordSendResult(started, success);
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
