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
using System.Text;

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
                    Volatile.Write(ref _primary, null);
                    _states.Clear();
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

        /// <summary>按目标保存连接状态。事件与连接实例一同移除，禁止跨设备或热更新后复用旧状态。</summary>
        private readonly ConcurrentDictionary<string, MqConnectionState> _states = new();

        /// <summary>
        /// 设备独占的处理器通常只服务一个目标。缓存首个状态对象而非已连接的插件，
        /// 让信息事件、断线和重连立即影响后续发送。公开接口仍可用其他标识访问独立的状态。
        /// </summary>
        private MqConnectionState? _primary;

        /// <summary>只读查询，不在热路径创建状态。首次发布和释放均在连接门内完成。</summary>
        /// <param name="guid">本条消息的目标，按字典相同的大小写规则精确匹配。</param>
        private MqConnectionState? FindState(string guid)
        {
            var primary = Volatile.Read(ref _primary);
            return primary is not null && primary.Guid == guid ? primary : _states.GetValueOrDefault(guid);
        }

        /// <summary>
        /// 正常发送复用已通过检查的连接。初次使用、插件异常和发送失败后才进入连接门，
        /// 门内二次检查使并发调用只发起一次探测。所有消息仍交给 IMq，按实际生产结果记账。
        /// </summary>
        /// <param name="guid">目标唯一标识。</param>
        /// <param name="token">设备停采令牌，可取消等待、状态检查与打开操作。</param>
        /// <returns>连接成功时返回插件及空失败值；未打开时仅使用失败结果。</returns>
        private ValueTask<(IMq operate, OperateResult? failure)> OpenAsync(string guid, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            token.ThrowIfCancellationRequested();
            return FindState(guid)?.Ready is { } ready ? new((ready, null)) : ProbeAsync(guid, token);
        }

        /// <summary>仅首次打开及失效恢复需要异步等待。进入连接门后必须重新取状态，不能沿用门外的检查结果。</summary>
        /// <param name="guid">需要探测的实际连接标识。</param>
        /// <param name="token">设备停采令牌，不取消同一处理器中其他目标的操作。</param>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<(IMq operate, OperateResult? failure)> ProbeAsync(string guid, CancellationToken token)
        {
            await _openGate.WaitAsync(token);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                token.ThrowIfCancellationRequested();
                var state = _states.GetOrAdd(guid, static id => new MqConnectionState(id));
                if (_primary is null) Volatile.Write(ref _primary, state);
                if (state.Ready is { } opened) return (opened, null);
                if (!state.CanProbe(out var generation))
                {
                    const string retry = "MQ 连接失败，等待重新连接，本条消息未发送";
                    return (default!, OperateResult.CreateFailureResult(retry.GetLanguageValue(Core.LanguageOperate) ?? retry));
                }

                try
                {
                    if (!icoMq.TryGetValue(guid, out var operate))
                    {
                        operate = await basics.CreateNewObjectAsync<IMq>();
                        if (operate is null)
                        {
                            state.ProbeFailed();
                            return (default!, OperateResult.CreateFailureResult("插件尚未加载".GetLanguageValue(Core.LanguageOperate) ?? "插件尚未加载"));
                        }
                        if (Volatile.Read(ref disposed) != 0)
                        {
                            await operate.DisposeAsync();
                            throw new ObjectDisposedException(GetType().Name);
                        }
                        icoMq[guid] = operate;
                    }

                    // 首次探测前注册事件，后续重连保持同一组委托。第三方插件可能在探测中同步报告断线。
                    RegisterEvents(guid, operate, state);
                    token.ThrowIfCancellationRequested();
                    var result = await operate.GetStatusAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!result.Status)
                    {
                        result = await operate.OnAsync(token);
                        token.ThrowIfCancellationRequested();
                    }
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                    if (result.Status)
                    {
                        state.Connected(operate, generation);
                        return (operate, null);
                    }
                    state.ProbeFailed();
                    return (default!, result);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    state.ProbeFailed();
                    throw;
                }
            }
            finally { _openGate.Release(); }
        }

        /// <summary>把捕获 Guid 的事件委托限制在首次绑定路径，避免每次状态查询都为捕获参数分配闭包。
        /// 仅在持有连接门时调用。若上次部分注册失败，补齐缺少的委托即可。</summary>
        /// <param name="guid">当前目标标识，用于向宿主报告真实来源。</param>
        /// <param name="operate">本目标正在复用的插件连接。</param>
        /// <param name="state">连接探测状态。仅更新本 GUID，通知在锁外原样送达宿主。</param>
        private void RegisterEvents(string guid, IMq operate, MqConnectionState state)
        {
            if (!_dataHandlers.ContainsKey(guid))
            {
                EventHandlerAsync<EventDataResult> data = (_, e) => OnDataEventHandlerAsync(guid, e);
                operate.OnDataEventAsync += data;
                _dataHandlers[guid] = data;
            }
            if (!_infoHandlers.ContainsKey(guid))
            {
                EventHandlerAsync<EventInfoResult> info = (_, e) =>
                {
                    if (e.Status) state.AllowProbe();
                    else state.Invalidate();
                    return OnInfoEventHandlerAsync(guid, e);
                };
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
            => ProduceCoreAsync(guid, default, address, value, deviceSnPrefix).AsTask();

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
        /// <returns>由设备消费者就地等待一次，异步插件挂起时由框架池化状态机；需重复等待时先调用一次 AsTask。</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public static async ValueTask ForwardAsync(ConcurrentDictionary<string, MqHandler> handlers,
            List<PluginConfigModel> plugins, IAddressModel address, AddressValue value, string deviceSnPrefix,
            Func<PluginConfigModel, string, OperateResult, CancellationToken, Task> report, CancellationToken token,
            string? unpackedAddress = null)
        {
            if (plugins.Count == 0 || token.IsCancellationRequested) return;
            var utf8 = plugins.Count == 1 && handlers.TryGetValue(plugins[0].Guid, out var only)
                && only.CanSendUtf8(plugins[0].Guid) && (unpackedAddress is null ? address.EncodingType : value.EncodingType) == EncodingType.UTF8;
            var payload = SerializePayload(address, value, deviceSnPrefix, utf8);
            var encoding = unpackedAddress is null ? address.EncodingType : value.EncodingType;
            var name = unpackedAddress ?? address.Address;
            foreach (var plugin in plugins)
            {
                if (token.IsCancellationRequested) return;
                if (!handlers.TryGetValue(plugin.Guid, out var handler))
                    handlers[plugin.Guid] = handler = CreateScoped(plugin);
                var result = await handler.ProducePayloadAsync(plugin.Guid, address.Topic, payload, encoding, token);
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

        /// <summary>发送设备批次内已生成的报文。调用方按目标顺序等待并报告每次结果，不缓存插件的返回对象。</summary>
        /// <param name="guid">本次消息绑定的目标。</param>
        /// <param name="topic">逻辑地址配置的主题。</param>
        /// <param name="payload">序列化快照，多个目标间只共享不可变字符串。</param>
        /// <param name="encoding">直采使用配置编码，解包使用子点编码。</param>
        /// <param name="token">当前订阅的停止令牌。</param>
        /// <returns>实际发送结果或未发送的失败原因。调用方必须就地等待一次。</returns>
        internal ValueTask<OperateResult> ProducePayloadAsync(string guid, string topic, MqPayload payload, EncodingType encoding,
            CancellationToken token) => ProduceCoreAsync(guid, token, topic: topic, payload: payload, encoding: encoding);

        /// <summary>单目标公开调用成功连接后再序列化；批次调用直接复用已经生成的报文。生产失败不自动重发，避免重复投递。</summary>
        /// <remarks>若消息生产失败，下一条先检查连接，避免将错误主题等业务失败直接视为断线并跳过其他消息。</remarks>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<OperateResult> ProduceCoreAsync(string guid, CancellationToken token, IAddressModel? address = null,
            AddressValue? value = null, string? deviceSnPrefix = null, string? topic = null, MqPayload? payload = null, EncodingType encoding = default)
        {
            var started = Stopwatch.GetTimestamp();
            var success = false;
            var sending = false;
            try
            {
                var open = await OpenAsync(guid, token);
                if (open.failure is not null) return open.failure;
                token.ThrowIfCancellationRequested();
                sending = true;
                OperateResult result;
                if (payload is not { } data)
                    result = await ProduceValueAsync(open.operate, address!, value!, deviceSnPrefix);
                else if (data.Utf8 is { } bytes && encoding == EncodingType.UTF8 && CanSendUtf8(guid, open.operate))
                    result = await open.operate.ProduceAsync(topic!, bytes, token);
                else
                    result = await open.operate.ProduceAsync(topic!, data.Text, ResolveEncoding(encoding), token);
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
                if (sending && !success && _states.TryGetValue(guid, out var state)) state.Invalidate();
                RecordSendResult(started, success);
            }
        }

        /// <summary>记录一次单条或批量发送的最终状态，部分失败也会中断连续在线计时。</summary>
        /// <param name="started">本次调用开始时的高精度计时器刻度。</param>
        /// <param name="success">是否已成功提交本次调用中的所有消息。</param>
        private void RecordSendResult(long started, bool success)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // 时间戳和耗时只有覆盖写入，没有读改写。保留原子发布，在最后发布本次结果。
            Volatile.Write(ref _lastAttempt, now);
            Volatile.Write(ref _lastDurationMs, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (success) Interlocked.CompareExchange(ref _onlineSince, now, 0);
            else Interlocked.Exchange(ref _onlineSince, 0);
            Volatile.Write(ref _lastSend, success ? 1 : -1);
        }

        /// <summary>
        /// 默认 UTF-8 在每个发送目标上重复查询代码页提供程序会产生临时分配。
        /// 仅复用 SDK 返回的框架只读单例，保持 BOM 和编码回退策略。其他代码页和自定义提供程序仍由 SDK 解析，
        /// 避免缓存插件提供的可变对象，或将特定插件的生命周期延长到进程退出。
        /// </summary>
        /// <param name="type">直采取配置编码，解包取子点采样编码。</param>
        /// <returns>当前消息向插件传递的字符编码。</returns>
        private static Encoding ResolveEncoding(EncodingType type)
            => type == EncodingType.UTF8 && UseDefaultUtf8 ? Encoding.UTF8 : type.GetEncoding();

        /// <summary>只保存对默认编码的核对结果，不持有自定义编码实例。</summary>
        private static readonly bool UseDefaultUtf8 = ReferenceEquals(EncodingType.UTF8.GetEncoding(), Encoding.UTF8);

        /// <summary>组装前核对已就绪目标，发送前再核对实际连接，排队期间断开或换用其他插件时按字符串发送。</summary>
        /// <param name="guid">当前目标的连接标识。</param>
        /// <param name="current">实际发送实例。组装时尚未打开连接，传空只查询当前已知能力。</param>
        internal bool CanSendUtf8(string guid, IMq? current = null)
            => UseDefaultUtf8 && FindState(guid) is { UsesSdkEncoding: true } state
                && (current is null || ReferenceEquals(current, state.Ready));

        /// <summary>测试与正式转发共用地址的主题、序列化规则和字符编码，避免测试结果与实际报文不一致。</summary>
        /// <param name="mq">已经打开的传输插件。</param>
        /// <param name="address">当前逻辑点位的发送配置。</param>
        /// <param name="value">驱动返回的原始采样。</param>
        /// <param name="deviceSnPrefix">可选的设备完整路径前缀。</param>
        /// <returns>传输插件的原始发送结果。</returns>
        internal static Task<OperateResult> ProduceValueAsync(IMq mq, IAddressModel address, AddressValue value,
            string? deviceSnPrefix = null)
            => mq.ProduceAsync(address.Topic, SerializeValue(address, value, deviceSnPrefix), ResolveEncoding(address.EncodingType));

        /// <summary>构造发送快照，只替换消息 SN。原采样对象可能同时被其他订阅者使用，不允许修改。</summary>
        /// <param name="address">消息对应的逻辑点位配置；解包后仍使用原配置的 SN。</param>
        /// <param name="value">待序列化的采样值。</param>
        /// <param name="deviceSnPrefix">设备路径前缀。</param>
        /// <returns>精简或完整格式的 JSON 消息。</returns>
        internal static string SerializeValue(IAddressModel address, AddressValue value, string? deviceSnPrefix)
            => SerializePayload(address, value, deviceSnPrefix, false).Text;

        /// <summary>构造实际发送快照，目标只影响输出表示，字段、枚举、SN 和动态值读取顺序完全共用。</summary>
        /// <param name="address">逻辑点位配置及其精简开关。</param>
        /// <param name="value">原始采样或解包子项。</param>
        /// <param name="deviceSnPrefix">设备路径前缀。为空时沿用采样 SN。</param>
        /// <param name="utf8">仅已就绪的单一目标可使用独占 UTF-8 数组。</param>
        internal static MqPayload SerializePayload(IAddressModel address, AddressValue value, string? deviceSnPrefix, bool utf8)
        {
            string sn = string.IsNullOrEmpty(deviceSnPrefix) ? value.SN :
                address is AddressModelCore point ? point.ForwardingSn(deviceSnPrefix) : deviceSnPrefix + address.Guid;
            if (address.SimplifyValue) return MqSimplifiedPayload.Serialize(sn, value, utf8);
            if (string.IsNullOrEmpty(deviceSnPrefix)) return MqPayload.Serialize(value, utf8);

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
                return MqPayload.Serialize(snapshot, utf8);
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
                if (open.failure is not null) return open.failure;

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
                if (!success && _states.TryGetValue(guid, out var state)) state.Invalidate();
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
            var open = await OpenAsync(guid);
            if (open.failure is not null) return open.failure;

            // 消费订阅同样可能暴露断线，下一次操作必须先复查。
            var success = false;
            try
            {
                var result = await open.operate.ConsumeAsync(topic);
                success = result.Status;
                return result;
            }
            finally
            {
                if (!success && _states.TryGetValue(guid, out var state)) state.Invalidate();
            }
        }
    }
}
