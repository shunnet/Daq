using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.monitoring;
using Snet.Model.data;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Snet.Iot.Daq.Core.graph;

/// <summary>
/// 单台设备的通信图谱。采集配置变更时整体替换，纯转发调整只更换目标，采集线程只记录计数，打开图谱时才生成展示数据。
/// 仅读取现有订阅和转发结果，不额外连接设备或查询 Broker。
/// </summary>
public sealed class CommunicationGraph
{
    /// <summary>打开两端共用的离线图谱模块。调用者负责释放独立的资源流。</summary>
    public static Stream OpenScript() => typeof(CommunicationGraph).Assembly
        .GetManifestResourceStream("Snet.Iot.Daq.Core.graph.communication.js")
        ?? throw new InvalidOperationException("Missing communication.js");

    /// <summary>运行时用于识别采集设备的配置标识；同名设备不按显示名合并。</summary>
    public string Id { get; }

    /// <summary>进程内为新建图谱和每次转发调整分配唯一版本，设备同名或复用配置时也能识别结构变化。</summary>
    private static long _nextStructure;

    /// <summary>图谱版本和目标数组在同一个临界区内发布，启停与计数变化不影响结构版本。</summary>
    private long _structure = Interlocked.Increment(ref _nextStructure);

    /// <summary>捕获一帧共享的拓扑，旧目标数组始终只读，不随后续配置变更而改变。</summary>
    /// <returns>当前版本和该版本有序的转发分支。</returns>
    internal (long Version, (string Guid, string Name, string Plugin)[] Targets) CaptureStructure()
    {
        lock (_infoLock) return (_structure, _targets);
    }

    private readonly string _name;
    private readonly string _plugin;
    private readonly bool _blocked;
    private readonly double _configuredHz;
    /// <summary>按显示顺序去重的转发分支，配置变更时整体替换，不保存插件参数。</summary>
    private (string Guid, string Name, string Plugin)[] _targets;

    // 地址表仅由本设备的单个消费循环更新。界面只读取计数，不与采集线程争用集合锁。
    /// <summary>采集会话内只读的逻辑点位下标。转发路由沿用同一份映射，纯转发重配时不得重新编号。</summary>
    internal FrozenDictionary<string, int> PointIndexes { get; }
    /// <summary>按固定索引存放采样质量，重启时只清空数据，避免重新构建点位索引。</summary>
    private readonly (long Samples, long Good, bool Valid, int Band)[] _quality;
    // 本次运行每个点的累计成功率分档，未采集的点不计入任何档位。
    private readonly int[] _bands = new int[4];
    // 采集回调时间以 Unix 毫秒传输，宿主不预先格式化本地时区。
    private long _updated;
    private int _valid;
    private int _sampled;
    private long _previousBatch;
    private double _observedHz;

    /// <summary>根据运行时已解析的绑定建立拓扑。一个 MQ 配置绑定多个点位时只生成一条分支。</summary>
    /// <param name="name">控制台卡片上的项目设备名称。同一采集配置允许在不同项目设备上复用。</param>
    /// <param name="device">采集插件实例，参数只用于提取采集周期。</param>
    /// <param name="addresses">该设备全部采集地址以及每个地址实际绑定的转发配置。</param>
    /// <param name="blocked">设备路径冲突时，显示暂停转发的分支。</param>
    public CommunicationGraph(string name, PluginConfigModel device, ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses, bool blocked)
    {
        Id = device.Guid;
        _name = name;
        _plugin = device.Name;
        _blocked = blocked;
        _configuredHz = ReadFrequency(device.Param);
        // 首次装载时一次扫描完成地址索引和目标去重，避免复制 Keys、Values 和重复读取地址属性。
        var indexes = new Dictionary<string, int>(addresses.Count, StringComparer.Ordinal);
        _targets = BuildTargets(addresses, indexes);
        PointIndexes = indexes.ToFrozenDictionary(StringComparer.Ordinal);
        _quality = new (long, long, bool, int)[PointIndexes.Count];
    }

    /// <summary>只调整转发绑定时保留采集质量和计数。发送基线仍按处理器实例识别，同标识的新连接独立计数。</summary>
    /// <param name="addresses">宿主在采集批次之间切换的绑定。采集地址发生变化时须重新创建图谱。</param>
    public void UpdateTargets(ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses)
    {
        // 扫描绑定和生成显示名均在锁外进行，避免大设备阻塞状态通知和两个宿主的采样。
        var targets = BuildTargets(addresses);
        lock (_infoLock)
        {
            _targets = targets;
            _structure = Interlocked.Increment(ref _nextStructure);
        }
    }

    /// <summary>按配置标识去重，显示序号相同时按标识排序，两个宿主共享同一分支顺序。</summary>
    /// <param name="addresses">运行时已冻结的地址与转发配置。</param>
    /// <param name="indexes">仅首次构建时传入空字典，忽略空白和重复地址，保证质量数组下标连续。</param>
    /// <returns>图谱和托盘共用的静态分支，省去每帧解析插件标识的开销。</returns>
    private static (string Guid, string Name, string Plugin)[] BuildTargets(
        ConcurrentDictionary<IAddressModel, List<PluginConfigModel>> addresses, Dictionary<string, int>? indexes = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<PluginConfigModel>();
        List<PluginConfigModel>? previous = null;
        foreach (var entry in addresses)
        {
            if (indexes is not null)
            {
                var address = entry.Key.Address;
                if (!string.IsNullOrWhiteSpace(address)) indexes.TryAdd(address, indexes.Count);
            }

            // 连续点位可能共用同一份绑定列表，只需检查一次。不同实例仍按标识去重，避免为每个点复制列表。
            if (ReferenceEquals(previous, entry.Value)) continue;
            previous = entry.Value;
            foreach (var target in entry.Value)
                if (seen.Add(target.Guid)) unique.Add(target);
        }
        return unique.OrderBy(target => target.Index).ThenBy(target => target.Guid, StringComparer.Ordinal)
            .Select(target => (target.Guid, string.IsNullOrWhiteSpace(target.SN) ? target.Name : target.GetObjSn(), target.Name)).ToArray();
    }

    // 信息事件可与采样并发。插件状态独立于点位质量，不在回调线程遍历或改写点位。
    private readonly Lock _infoLock = new();
    private volatile string? _pluginError;

    /// <summary>重启、进入或离开故障时使跨窗口的短时采样失效。与拓扑版本分开，不触发所有窗口重发设备表。</summary>
    private long _statusRevision;

    /// <summary>仅共享采样时比较的运行状态版本。点位计数不写这个字段，避免在采集热路径增加同步。</summary>
    internal long StatusRevision => Volatile.Read(ref _statusRevision);

    private int _incidents;
    private long _lastIncident;
    /// <summary>最近一次异常分类及发生时间，不保存插件原始消息，也不改变图谱的连续故障计数。</summary>
    private (string? Category, long Time) _lastError;
    /// <summary>运行标记跨设备重建保持唯一。按实例分配一次，避免使用含有业务标识的原始连接对象。</summary>
    private static long _nextSession;

    /// <summary>托盘按引用比较标记，图谱读取相同标记的序号。弱键避免快照延长转发处理器生命周期。</summary>
    private ConditionalWeakTable<MqHandler, object>? _sendSessions;

    /// <summary>在单次快照的会话表中取得处理器对应的装箱序号，首次观察才分配。</summary>
    /// <param name="sessions">重置时整体替换的当前运行标记表。</param>
    /// <param name="handler">此设备独占的转发处理器。</param>
    private static object SessionOf(ConditionalWeakTable<MqHandler, object> sessions, MqHandler handler)
        => sessions.GetValue(handler, static _ => Interlocked.Increment(ref _nextSession));

    /// <summary>控制台显示当前最需要处理的状态，插件恢复后仍须检查已上报的逻辑点。</summary>
    public string CollectionStatus
    {
        get
        {
            return CollectionState(Volatile.Read(ref _sampled), Volatile.Read(ref _valid), _pluginError) switch
            {
                TrayDeviceState.Reconnecting => "重连中",
                TrayDeviceState.Fault => "异常",
                TrayDeviceState.Warning => "告警",
                TrayDeviceState.NoData => "未采集",
                _ => "正常"
            };
        }
    }

    /// <summary>按与控制台一致的优先级判定状态，尚未上报的点位不视为失败。</summary>
    /// <param name="sampled">已采样逻辑点数。</param>
    /// <param name="valid">最新质量正常的点数。</param>
    /// <param name="error">插件当前的重连或异常分类。</param>
    /// <returns>本轮采集状态。</returns>
    private TrayDeviceState CollectionState(int sampled, int valid, string? error)
    {
        if (error is not null) return error == "重连中" ? TrayDeviceState.Reconnecting : TrayDeviceState.Fault;
        if (sampled == 0) return _quality.Length == 0 ? TrayDeviceState.Running : TrayDeviceState.NoData;
        if (valid == 0) return TrayDeviceState.Fault;
        return valid < sampled ? TrayDeviceState.Warning : TrayDeviceState.Running;
    }

    // 使用单调时钟计算异常持续时间，避免系统校时影响控制台恢复日志。
    private long? _abnormalSince;

    /// <summary>一次读取采集状态并结算恢复耗时。信息与数据回调并发时，仅首次恢复返回时长。</summary>
    /// <param name="recovery">从首次异常到全部恢复的时间。初次启动、持续异常及重复通知返回空。</param>
    public string ObserveStatus(out TimeSpan? recovery)
    {
        lock (_infoLock)
        {
            var status = CollectionStatus;
            recovery = null;
            if (status is "异常" or "告警" or "重连中")
                _abnormalSince ??= Stopwatch.GetTimestamp();
            else if (status == "正常" && _abnormalSince is long start)
            {
                recovery = Stopwatch.GetElapsedTime(start);
                _abnormalSince = null;
            }
            return status;
        }
    }

    /// <summary>控制台日志统一使用累计小时，跨天后仍能直接读出完整耗时。</summary>
    public static string RecoveryMessage(string device, string label, TimeSpan elapsed)
        => $"{device} · {label} {(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds:000}";

    /// <summary>按设备记录驱动信息。一次持续故障只计一次，普通成功通知不能提前结束重连。</summary>
    /// <param name="info">采集插件的信息事件。只识别驱动的重连阶段，原始错误详情留在宿主日志。</param>
    public void RecordInfo(EventInfoResult info)
    {
        lock (_infoLock)
        {
            if (info.Status)
            {
                if (_pluginError is not null && (_pluginError != "重连中" || info.Message?.Contains("重连成功", StringComparison.Ordinal) == true ||
                    info.Message?.Contains("reconnected successfully", StringComparison.OrdinalIgnoreCase) == true))
                {
                    _pluginError = null;
                    Interlocked.Increment(ref _statusRevision);
                }
                return;
            }
            if (_pluginError is null)
            {
                _incidents++;
                _lastIncident = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            // 重连期间还可能收到读写异常。保持重连状态，直到驱动明确报告重连成功。
            var previous = _pluginError;
            if (_pluginError != "重连中")
                _pluginError = IsReconnecting(info.Message) ? "重连中" : "异常";
            if (previous != _pluginError) Interlocked.Increment(ref _statusRevision);
            _lastError = (_pluginError == "重连中" ? "重连中" : "采集异常", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
    }

    /// <summary>识别 OPC UA 的重连阶段和 Snet.Core 通信驱动的连续重试事件，独立于界面当前语言。</summary>
    /// <param name="message">驱动发出的事件内容，只读取分类，不保存原文。</param>
    private static bool IsReconnecting(string? message) => message is not null &&
        (message.Contains("重连中", StringComparison.Ordinal) ||
         message.Contains("重连失败", StringComparison.Ordinal) ||
         message.Contains("断线重连异常", StringComparison.Ordinal) ||
         message.Contains("Failed to reconnect after disconnection", StringComparison.OrdinalIgnoreCase) ||
         message.Contains("reconnected abnormally", StringComparison.OrdinalIgnoreCase));

    /// <summary>记录原始点位的质量并返回是否可继续处理。组包成功的点位在解包后单独记账。</summary>
    /// <param name="address">订阅结果中的逻辑地址。</param>
    /// <param name="value">批次成功后返回的点位，仅 Normal 质量允许继续转发。</param>
    public bool RecordSample(string address, AddressValue value)
    {
        var good = value.Quality == Snet.Model.@enum.QualityType.Normal;
        RecordSample(address, value.AddressExtendParam, good);
        return good;
    }

    /// <summary>每次订阅回调只计一次，避免把同一批中的多个点位误算成多次采集。</summary>
    public void RecordBatch()
    {
        Interlocked.Exchange(ref _updated, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (_configuredHz > 0) return;
        var now = Stopwatch.GetTimestamp();
        var previous = Interlocked.Exchange(ref _previousBatch, now);
        if (previous != 0 && now > previous)
            Volatile.Write(ref _observedHz, (double)Stopwatch.Frequency / (now - previous));
    }

    /// <summary>普通地址直接记录，自动组包只在解包后计数。整包采集失败时使其中所有逻辑点位失效。</summary>
    /// <param name="address">本次采集回调的地址。</param>
    /// <param name="parameters">驱动携带的组包映射或自定义扩展参数。</param>
    /// <param name="good">本次采集质量是否正常。</param>
    public void RecordSample(string address, object? parameters, bool good)
    {
        // 扩展参数既可以是组包列表，也可以是待解析的 JSON 或文件路径。
        // 成功回调等解包完成再统计，解析失败由宿主对逻辑地址单独记一次坏值。
        if (good && parameters is not null) return;
        if (parameters is List<BytesModel> batch)
        {
            foreach (var point in batch)
                if (point?.Address is string name) RecordPoint(name, false);
            return;
        }
        RecordPoint(address, good);
    }

    /// <summary>
    /// 按项目点表的归属记录一次解包结果。自动组包逐个核对逻辑点，手动解包只更新原地址，
    /// 防止子项名称与项目中另一个地址相同时串写质量。解包器允许部分失败，正常子项仍可转发。
    /// </summary>
    /// <param name="source">原始订阅值。驱动组包携带模型列表，手动扩展参数使用 JSON 文本或路径。</param>
    /// <param name="models">本次交给解包器的全部映射，缺少预期结果的点位计为失败。</param>
    /// <param name="result">解包调用结果。原始值无法转换为字节时传空。</param>
    /// <returns>解包器已有的结果字典，无结果时为空。调用方仅转发质量正常的条目。</returns>
    public ConcurrentDictionary<string, AddressValue>? RecordUnpacked(AddressValue source,
        List<BytesModel> models, OperateResult? result)
    {
        var values = result?.ResultData as ConcurrentDictionary<string, AddressValue>;
        if (values?.IsEmpty == true) values = null;
        if (source.AddressExtendParam is List<BytesModel> && models.Count != 0)
        {
            // 以预期映射为准，子点遗漏后不能继续沿用上一轮的正常质量。
            foreach (var model in models)
                if (model?.Address is string address)
                    RecordPoint(address, values is not null && values.TryGetValue(address, out var value) &&
                        value?.Quality == Snet.Model.@enum.QualityType.Normal);
        }
        else
        {
            // 手动解包模型允许同名子项，解包器会为重复键补后缀，须核对全部结果。
            var healthy = result?.Status == true && values is not null && values.Count == models.Count &&
                values.All(static item => item.Value?.Quality == Snet.Model.@enum.QualityType.Normal);
            RecordPoint(source.AddressName, healthy);
        }
        return values;
    }

    /// <summary>按逻辑地址记录最近一次质量。变化上报时保留其他点位的上次结果，忽略组包临时地址。</summary>
    /// <param name="address">项目地址名称。</param>
    /// <param name="good">本次采样或解包是否成功。</param>
    public void RecordPoint(string address, bool good)
        => RecordPoint(address, good, false);

    /// <summary>仅在点位首次失效时记录告警，整批失败由调用方统一记录一次。</summary>
    /// <param name="address">逻辑地址。</param>
    /// <param name="good">当前点位质量是否正常。</param>
    /// <param name="batchFailed">当前点位是否来自整批失败。</param>
    private void RecordPoint(string address, bool good, bool batchFailed)
    {
        if (address is null || !PointIndexes.TryGetValue(address, out var index)) return;
        RecordPoint(index, good, batchFailed);
    }

    /// <summary>单消费者按下标原位更新统计；整批失败时直接遍历数组，避免逐点重复查表。</summary>
    /// <param name="index">初始化阶段分配的逻辑点位索引。</param>
    /// <param name="good">当前样本是否有效。</param>
    /// <param name="batchFailed">整批异常由上层统一记录，仅更新各点的有效数和质量分档。</param>
    internal void RecordPoint(int index, bool good, bool batchFailed)
    {
        ref var point = ref _quality[index];
        if (!batchFailed && !good && (point.Valid || point.Samples == 0))
        {
            lock (_infoLock) _lastError = ("点位质量异常", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        if (point.Valid != good) Interlocked.Add(ref _valid, good ? 1 : -1);
        point.Valid = good;
        point.Samples++;
        if (good) point.Good++;

        // 使用千分比整数比较，恰好处于 99.9%、99% 和 95% 时归入较高档。
        var scaled = point.Good * 1000;
        var band = scaled >= point.Samples * 999 ? 0 : scaled >= point.Samples * 990 ? 1
            : scaled >= point.Samples * 950 ? 2 : 3;
        if (point.Samples == 1 || point.Band != band)
        {
            if (point.Samples == 1) Interlocked.Increment(ref _sampled);
            else Interlocked.Decrement(ref _bands[point.Band]);
            Interlocked.Increment(ref _bands[band]);
            point.Band = band;
        }
    }

    /// <summary>驱动报告整批采集失败时，不再展示失败前的有效点位或转发流光。按逻辑点计入本次失败。</summary>
    public void RecordFailure()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Interlocked.Exchange(ref _updated, now);
        lock (_infoLock) _lastError = ("整批采集失败", now);
        for (int i = 0; i < _quality.Length; i++) RecordPoint(i, false, true);
    }

    /// <summary>重置所有点位，确保重启后首个坏值也能从“未采集”切换到零有效点。</summary>
    private void ResetQuality()
    {
        Array.Clear(_quality);
        Array.Clear(_bands);
        Volatile.Write(ref _sampled, 0);
        Interlocked.Exchange(ref _updated, 0);
        Volatile.Write(ref _valid, 0);
    }

    /// <summary>旧消费循环退出后清空上次运行的观测值，保留设备及分支布局。</summary>
    public void Reset()
    {
        lock (_infoLock)
        {
            _pluginError = null;
            _abnormalSince = null;
            _incidents = 0;
            _lastIncident = 0;
            _lastError = default;
            _sendSessions = null;
        }
        ResetQuality();
        Interlocked.Exchange(ref _previousBatch, 0);
        Volatile.Write(ref _observedHz, 0);
        Interlocked.Increment(ref _statusRevision);
    }

    /// <summary>按当前设备的拓扑和计数生成托盘快照，仅读取已存在的连接，不遍历点表或序列化图谱。</summary>
    /// <param name="running">宿主当前是否已成功启动采集。</param>
    /// <param name="connections">设备独占的转发处理器，以消息配置标识索引。</param>
    /// <param name="uptime">宿主已统计的运行秒数。</param>
    /// <param name="hierarchy">配置同步时缓存的完整项目名称序列，包含设备名称。</param>
    /// <returns>不包含地址值、连接参数及原始插件异常的只读统计。</returns>
    public TrayDevice TraySnapshot(bool running, ConcurrentDictionary<string, MqHandler> connections,
        int uptime, IReadOnlyList<string> hierarchy)
    {
        var sampled = running ? Volatile.Read(ref _sampled) : 0;
        var valid = Math.Min(sampled, Volatile.Read(ref _valid));
        string? error;
        (string? Category, long Time) incident;
        (string Guid, string Name, string Plugin)[] targets;
        ConditionalWeakTable<MqHandler, object>? sessions;
        lock (_infoLock)
        {
            error = running ? _pluginError : null;
            incident = running ? _lastError : default;
            targets = _targets;
            sessions = running && !_blocked && targets.Length != 0 ? _sendSessions ??= new() : null;
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sources = new TraySource[targets.Length];
        for (var i = 0; i < sources.Length; i++)
        {
            var target = targets[i];
            MqHandler? handler = null;
            if (sessions is not null) connections.TryGetValue(target.Guid, out handler);
            // 上游异常期间保留累计量，但不沿用故障前的转发成功状态和在线时长。
            var state = !running ? TrayLinkState.Stopped : _blocked ? TrayLinkState.Blocked :
                error is not null ? TrayLinkState.Pending : handler?.LastSendSucceeded switch
            {
                true => TrayLinkState.Online,
                false => TrayLinkState.Failed,
                null => TrayLinkState.Pending
            };
            var since = handler?.OnlineSince ?? 0;
            sources[i] = new TraySource
            {
                DeviceId = Id, DeviceName = _name, TargetId = target.Guid, TargetName = target.Name,
                Plugin = target.Plugin, State = state, Updated = handler?.LastAttempt ?? 0, Sent = handler?.SentCount ?? 0,
                Session = handler is null ? null : SessionOf(sessions!, handler),
                OnlineSeconds = state == TrayLinkState.Online && since > 0 ? Math.Max(0, now - since) / 1000 : 0
            };
        }
        var hz = _configuredHz > 0 ? _configuredHz : Volatile.Read(ref _observedHz);
        return new TrayDevice
        {
            Id = Id, Name = _name, Plugin = _plugin, Hierarchy = hierarchy, Blocked = _blocked,
            State = running ? CollectionState(sampled, valid, error) : TrayDeviceState.Stopped,
            PluginFailed = error is not null, Points = _quality.Length, Sampled = sampled, Valid = sampled == 0 ? null : valid,
            UptimeSeconds = running ? uptime : 0, Frequency = running ? Math.Round(hz, 3) : 0,
            Updated = running ? Interlocked.Read(ref _updated) : 0,
            LastError = incident.Category, LastIncident = incident.Time, Sources = sources
        };
    }

    /// <summary>只输出图谱需要的名称与指标，插件参数、凭据和采集值都留在宿主内。</summary>
    /// <param name="running">设备当前是否在采集。</param>
    /// <param name="connections">该设备独占的转发处理器，以配置 GUID 精确关联发送结果。</param>
    /// <param name="uptime">宿主已统计的采集时长，单位为秒。</param>
    /// <returns>供 Web 与 WebView2 共用的只读显示快照。首次采样前有效数为空。</returns>
    public object Snapshot(bool running, ConcurrentDictionary<string, MqHandler> connections, int uptime = 0)
        => ReadFrame(running, connections, uptime, true, CaptureStructure().Targets, null, 0)!;

    /// <summary>静态字段仅完整帧读取，动态帧与全量接口共用同一次计数采样，顺序与配置快照一致。</summary>
    /// <param name="running">帧建立时的运行状态。</param>
    /// <param name="connections">只读取已有连接，未尝试转发的目标保持等待状态。</param>
    /// <param name="uptime">本次运行秒数。</param>
    /// <param name="full">设备、顺序或目标改变时附带全部静态字段。</param>
    /// <param name="topology">随结构版本一并捕获的目标，禁止在生成帧期间重新读取可变字段。</param>
    /// <param name="baseline">当前窗口的数值基线，旧版协议或独立快照不传入。</param>
    /// <param name="index">设备在有序拓扑中的位置。</param>
    /// <returns>仅包含展示信息的完整设备或增量指标。差量模式无变化时返回空。</returns>
    internal object? ReadFrame(bool running, ConcurrentDictionary<string, MqHandler> connections, int uptime, bool full,
        (string Guid, string Name, string Plugin)[] topology, GraphBaseline? baseline, int index)
    {
        // 先读已采集数量，避免首批采集过程中把未上报的地址判作坏点。
        var sampled = running ? Volatile.Read(ref _sampled) : 0;
        // 快照仅传递分类、次数和发生时间，避免向浏览器泄露异常中的连接参数。
        string? error;
        int incidents;
        long lastIncident;
        ConditionalWeakTable<MqHandler, object>? sessions;
        lock (_infoLock)
        {
            error = running ? _pluginError : null;
            incidents = running ? _incidents : 0;
            lastIncident = running ? _lastIncident : 0;
            sessions = running && !_blocked && topology.Length != 0 ? _sendSessions ??= new() : null;
        }
        var hz = _configuredHz > 0 ? _configuredHz : Volatile.Read(ref _observedHz);
        uptime = running ? uptime : 0;
        var updated = running ? Interlocked.Read(ref _updated) : 0;
        var best = running ? Volatile.Read(ref _bands[0]) : 0;
        var good = running ? Volatile.Read(ref _bands[1]) : 0;
        var fair = running ? Volatile.Read(ref _bands[2]) : 0;
        var poor = running ? Volatile.Read(ref _bands[3]) : 0;
        int? valid = sampled == 0 ? null : Math.Min(sampled, Volatile.Read(ref _valid));
        var frequency = running ? Math.Round(hz, 3) : 0;
        var pluginFailed = error is not null;
        var reconnecting = error == "重连中";
        // 全量和差量共用一次指标读取。首帧发出的数值必须和下一次比较时的基线完全一致。
        List<long?>? changes = null;
        baseline?.Capture(index, -1, [uptime, updated, sampled, valid, (long)Math.Round(frequency * 1000),
            running ? 1 : 0, pluginFailed ? 1 : 0, reconnecting ? 1 : 0, incidents, lastIncident,
            best, good, fair, poor], full, ref changes);
        var targets = full || baseline is null ? new object[topology.Length] : null;
        for (int i = 0; i < topology.Length; i++)
        {
            var target = topology[i];
            MqHandler? handler = null;
            if (sessions is not null) connections.TryGetValue(target.Guid, out handler);
            var session = handler is null ? 0 : (long)SessionOf(sessions!, handler);
            var lastSend = handler?.LastAttempt ?? 0;
            var since = error is null ? handler?.OnlineSince ?? 0 : 0;
            var delay = error is null ? handler?.LastDurationMs ?? 0 : 0;
            var success = error is null ? handler?.LastSendSucceeded : null;
            var sent = handler?.SentCount ?? 0;
            baseline?.Capture(index, i, [session, lastSend, since, delay, success is null ? null : success.Value ? 1 : 0, sent],
                full, ref changes);
            if (targets is null) continue;
            targets[i] = full
                ? new { id = target.Guid, name = target.Name, plugin = target.Plugin, session, updated = lastSend, since, delay, success, sent }
                : new { session, updated = lastSend, since, delay, success, sent };
        }
        if (targets is null) return changes;
        var bands = new[] { best, good, fair, poor };
        if (!full) return new
        {
            uptime, updated, bands, sampled, valid, frequency, running, pluginFailed, reconnecting, incidents, lastIncident, targets
        };
        return new
        {
            id = Id, name = _name, plugin = _plugin, points = _quality.Length, blocked = _blocked,
            uptime, updated, bands, sampled, valid, frequency, running, pluginFailed, reconnecting, incidents, lastIncident, targets
        };
    }

    /// <summary>组合两端共用的监控大屏数据。只在打开时使用初始标识，后续选择由各窗口独立维护。</summary>
    /// <param name="initialId">从设备卡片进入时的采集标识，从控制台工具栏进入时为空。</param>
    /// <param name="devices">当前控制台内每台采集设备的只读图谱快照。</param>
    public static object Dashboard(string? initialId, IEnumerable<object> devices)
        => new { initialId, devices = devices.ToArray() };

    /// <summary>OPC UA 使用采样间隔，轮询驱动使用处理间隔，均以毫秒计。事件驱动和旧配置回退到实测频率。</summary>
    private static double ReadFrequency(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters)) return 0;
        try
        {
            using var document = JsonDocument.Parse(parameters);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return 0;
            foreach (var key in new[] { "SamplingInterval", "HandleInterval" })
            {
                if (document.RootElement.TryGetProperty(key, out var interval)
                    && int.TryParse(interval.ToString(), out var milliseconds) && milliseconds > 0)
                    return 1000d / milliseconds;
            }
        }
        catch (JsonException) { /* 插件允许自定义参数格式，图谱仍可按回调估算。 */ }
        return 0;
    }

    /// <summary>按宿主当前语言解析图谱词条，英文与中文统一来自 Core 资源文件。</summary>
    public static object Labels(Func<string, string> translate) => new
    {
        title = translate("设备通信图谱"),
        topology = translate("设备拓扑"),
        forwarding = translate("数据转发"),
        maximize = translate("最大化"),
        restore = translate("还原"),
        close = translate("关闭"),
        health = translate("运行健康度"),
        excellent = translate("优质点位"),
        onlineDevices = translate("在线设备"),
        channels = translate("转发通道"),
        share = translate("占比"),
        events = translate("告警与恢复"),
        issues = translate("异常设备"),
        locate = translate("点击记录定位"),
        sourceTimeline = translate("采集时间线"),
        returnSummary = translate("返回概览"),
        all = translate("全部"),
        abnormal = translate("异常"),
        expand = translate("展开"),
        searchName = translate("搜索设备名称"),
        recent = translate("最近"),
        perCell = translate("每格"),
        sec = translate("秒"),
        shown = translate("显示"),
        unobserved = translate("缺测"),
        normalSource = translate("采集正常"),
        normalTarget = translate("转发正常"),
        noMatch = translate("无匹配设备"),
        targetTimeline = translate("转发时间线"),
        noLonger = translate("设备已移除"),
        healthy = translate("运行正常"),
        overview = translate("运行概览"),
        collector = translate("采集设备"),
        target = translate("转发设备"),
        total = translate("点位总数"),
        average = translate("平均采集质量"),
        quality = translate("采集质量"),
        frequency = translate("采集频率"),
        rateTrend = translate("转发速率趋势"),
        minutes = translate("分钟"),
        period = translate("时间范围"),
        mean = translate("平均"),
        high = translate("最高"),
        low = translate("最低"),
        peak = translate("峰值"),
        cursorHint = translate("点击锁定时间，方向键切换采样点，Esc 解除锁定"),
        distribution = translate("采集质量分布"),
        points = translate("点位数量"),
        pointUnit = translate("点位"),
        valid = translate("有效点位"),
        online = translate("在线设备比例"),
        onlineRate = translate("在线率"),
        running = translate("运行中"),
        offline = translate("离线"),
        warning = translate("告警"),
        fault = translate("故障"),
        rank = translate("转发吞吐量排行"),
        realtime = translate("实时"),
        alerts = translate("实时告警"),
        history = translate("告警记录"),
        ok = translate("暂无告警"),
        table = translate("设备状态表"),
        number = translate("序号"),
        name = translate("设备名称"),
        type = translate("设备类型"),
        status = translate("运行状态"),
        rate = translate("转发速率"),
        uptime = translate("在线时长"),
        updated = translate("最近更新时间"),
        detail = translate("设备详情"),
        back = translate("返回全部设备"),
        stopped = translate("已停止"),
        waiting = translate("等待转发"),
        connected = translate("已连接"),
        failed = translate("转发失败"),
        paused = translate("已暂停"),
        empty = translate("未配置转发设备"),
        noDevices = translate("暂无采集设备"),
        noData = translate("暂无数据"),
        unknown = translate("未采集"),
        slow = translate("转发延迟升高"),
        swing = translate("吞吐波动"),
        plugin = translate("插件"),
        recovered = translate("已恢复，耗时"),
        reconnecting = translate("重连中"),
        pluginError = translate("插件异常"),
        incidents = translate("插件异常次数"),
        bad = translate("采集质量异常"),
        days = translate("天"),
        bandHint = translate("本次运行各点位的累计采集成功率"),
        rateHint = translate("按成功发送数统计，连接状态取自最近一次发送结果"),
        count = translate("台")
    };
}
