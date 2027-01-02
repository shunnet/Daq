using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// WPF 与 Web 每轮订阅共用的采集处理流程。按原始批次顺序校验质量、解包并确定路由，
/// 每个逻辑点仅序列化一次。只有不可变报文跨线程，设备连接仍由宿主管理。
/// </summary>
/// <param name="graph">当前采集会话的质量统计。</param>
/// <param name="handlers">设备独占的连接缓存，热更新时复用未变更的目标。</param>
/// <param name="deviceName">解包处理器使用的设备名。</param>
/// <param name="hierarchy">错误提示中的完整设备路径。</param>
/// <param name="prefix">转发 SN 的设备前缀。</param>
/// <param name="reverse">字符串按字交换字节的插件设置。</param>
/// <param name="blocked">设备路径冲突时继续统计质量，禁止对外发送。</param>
/// <param name="translate">从宿主当前语言获取提示。</param>
/// <param name="error">点位处理异常通知，附带节流键。</param>
/// <param name="report">逐条发送结果回调。</param>
/// <param name="token">本次订阅的停止令牌。</param>
public sealed class ForwardingPipeline(CommunicationGraph graph, ConcurrentDictionary<string, MqHandler> handlers,
    string deviceName, string hierarchy, string prefix, bool reverse, bool blocked, Func<string, string> translate,
    Func<string, string, Task> error, Func<PluginConfigModel, string, OperateResult, CancellationToken, Task> report,
    CancellationToken token) : IAsyncDisposable
{
    /// <summary>模型与失败提示只在本轮解包任务内访问，驱动重启自动失效。</summary>
    private readonly BytesModelCache _models = new();
    private readonly HashSet<string> _badModels = new(StringComparer.Ordinal);
    private BytesHandler? _decoder;

    /// <summary>每个目标一条通路。仅在配置版本切换且旧批次已完全退出时丢弃旧映射。</summary>
    private readonly Dictionary<string, ForwardingLane> _lanes = new(StringComparer.Ordinal);
    private ForwardingIndex? _index;

    /// <summary>处理一个完整事件。返回假代表插件返回了未知形态，宿主按原有方式更新状态和日志。</summary>
    public async ValueTask<bool> DispatchAsync(AcquisitionBatch batch, ForwardingIndex? index)
    {
        if (!ReferenceEquals(index, _index))
        {
            _lanes.Clear();
            _index = index;
        }
        if (index is null) return false;
        try
        {
            token.ThrowIfCancellationRequested();
            switch (batch.ResultData)
            {
                case ConcurrentDictionary<string, AddressValue> table:
                    await ProcessAsync(batch, index, table).ConfigureAwait(false);
                    break;
                case List<ConcurrentDictionary<string, AddressValue>> tables:
                    foreach (var group in tables)
                        await ProcessAsync(batch, index, group).ConfigureAwait(false);
                    break;
                default:
                    batch.Fail();
                    return false;
            }
            return true;
        }
        finally
        {
            // 即使尾部点位或宿主回调抛错，前面已组装的消息也必须交给对应通路收尾。
            foreach (var lane in _lanes.Values) lane.Flush(batch);
            // 目标只引用不可变报文，及时断开驱动原始点表，慢连接不会延长整张表的生命周期。
            batch.ResultData = null;
            batch.Dispatched = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>独立处理坏点与参数异常，避免一个点的错误阻断整批可用数据。</summary>
    private async ValueTask ProcessAsync(AcquisitionBatch batch, ForwardingIndex index,
        ConcurrentDictionary<string, AddressValue> table)
    {
        foreach (var (key, value) in table)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!index.RecordSample(key, value, out var address, out var targets))
                {
                    batch.Fail();
                    await error($"{hierarchy}, {value.AddressName} - {value.Message}", "q:" + key);
                    continue;
                }
                if (address is null || targets is null) continue;

                var models = _models.Resolve(value);
                if (models is not { Count: > 0 } && value.AddressExtendParam is not null)
                {
                    batch.Fail();
                    graph.RecordPoint(key, false);
                    if (_badModels.Add(value.AddressName))
                        await error($"{hierarchy}, {value.AddressName} - {translate("扩展参数不正确")}", "bm:" + value.AddressName);
                    continue;
                }
                if (models is null)
                    await RouteAsync(batch, address, value, targets).ConfigureAwait(false);
                else
                    await UnpackAsync(batch, index, address, value, models, targets).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                batch.Fail();
                await error(string.Format(translate("地址 {0} 处理异常: {1}"), key, ex.Message), key);
            }
        }
    }

    /// <summary>自动组包按子项回查来源。手工扩展即使与独立地址同名，也只能使用父点的主题、SN 和绑定。</summary>
    private async ValueTask UnpackAsync(AcquisitionBatch batch, ForwardingIndex index, IAddressModel address,
        AddressValue value, List<BytesModel> models, List<PluginConfigModel> targets)
    {
        OperateResult result;
        try
        {
            if (value.ResultValue?.GetSource<byte[]>() is not { } bytes)
            {
                batch.Fail();
                graph.RecordUnpacked(value, models, null);
                await error($"{hierarchy}, {value.AddressName} - {translate("扩展参数不正确")}", "t:" + value.AddressName);
                return;
            }
            _decoder ??= await BytesHandler.InstanceAsync(deviceName, token);
            token.ThrowIfCancellationRequested();
            result = await _decoder.TransformAsync(bytes, value.Time, models, isStringReverseByteWord: reverse, token: token);
        }
        catch
        {
            graph.RecordUnpacked(value, models, null);
            throw;
        }
        token.ThrowIfCancellationRequested();
        var unpacked = graph.RecordUnpacked(value, models, result);
        if (!result.Status || unpacked is null)
        {
            batch.Fail();
            await error($"{hierarchy}, {value.AddressName} - {string.Format(translate("解包失败：{0}"), result.Message)}",
                "t:" + value.AddressName);
            if (unpacked is null) return;
        }
        if (blocked) return;
        var packed = value.AddressExtendParam is List<BytesModel>;
        foreach (var item in unpacked)
        {
            token.ThrowIfCancellationRequested();
            if (item.Value?.Quality != QualityType.Normal) continue;
            var source = address;
            var plugins = targets;
            if (packed && !index.TryGetValue(item.Key, out source, out plugins)) continue;
            await RouteAsync(batch, source, item.Value, plugins, item.Key).ConfigureAwait(false);
        }
    }

    /// <summary>一次构建发送快照。多路投递只复制结构体与字符串引用，不为每个点创建任务或委托。</summary>
    private ValueTask RouteAsync(AcquisitionBatch batch, IAddressModel address, AddressValue value,
        List<PluginConfigModel> targets, string? child = null)
    {
        if (blocked || targets.Count == 0) return ValueTask.CompletedTask;
        // 单目标且已就绪时才可移交独占字节。多目标仍共享同一份不可变文本，插件之间不会互相修改报文。
        var single = targets.Count == 1 ? _lanes.GetValueOrDefault(targets[0].Guid) : null;
        var encoding = child is null ? address.EncodingType : value.EncodingType;
        var utf8 = encoding == EncodingType.UTF8 && single?.CanSendUtf8 == true;
        var message = new ForwardingMessage(child ?? address.Address, address.Topic,
            MqHandler.SerializePayload(address, value, prefix, utf8), encoding);

        // 一批中绝大多数点只写入已有数组，不为各点及各目标逐层进入异步状态机。
        for (int i = 0; i < targets.Count; i++)
        {
            var lane = single ?? GetLane(targets[i]);
            if (!lane.TryAppend(message, batch))
                return ContinueAfterBackpressureAsync(batch, message, targets, i, lane);
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>仅按实际命中的目标创建通路。配置切换清空映射后，从宿主重新取得本代连接。</summary>
    /// <param name="target">当前配置快照中的目标，保留同一标识第一次命中的配置及通知顺序。</param>
    private ForwardingLane GetLane(PluginConfigModel target)
    {
        if (_lanes.TryGetValue(target.Guid, out var lane)) return lane;
        if (!handlers.TryGetValue(target.Guid, out var handler))
            handlers[target.Guid] = handler = MqHandler.CreateScoped(target);
        lane = new ForwardingLane(target, handler, report, token);
        _lanes.Add(target.Guid, lane);
        return lane;
    }

    /// <summary>
    /// 仅在新块超过积压限制时异步等待。组装方是唯一写者，等待期间队尾不会被替换。
    /// 旧发送仍持有批次引用，须等插件真正退出后再由 TryAppend 检查取消并借新数组。
    /// </summary>
    /// <param name="batch">仍持有当前配置引用的原批次。</param>
    /// <param name="message">首次组装的快照，禁止重新序列化动态结果。</param>
    /// <param name="targets">按原顺序投递，包含显式重复绑定。</param>
    /// <param name="index">第一个尚未接纳的目标下标。</param>
    /// <param name="lane">刚刚触发背压的实际通路。</param>
    private async ValueTask ContinueAfterBackpressureAsync(AcquisitionBatch batch, ForwardingMessage message,
        List<PluginConfigModel> targets, int index, ForwardingLane lane)
    {
        await lane.Tail.ConfigureAwait(false);
        while (true)
        {
            while (!lane.TryAppend(message, batch)) await lane.Tail.ConfigureAwait(false);
            if (++index == targets.Count) return;
            lane = GetLane(targets[index]);
        }
    }

    /// <summary>先等所有正在执行的插件退出，再允许宿主销毁连接，避免对仍在使用的对象执行释放。</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_lanes.Count > 0)
                await Task.WhenAll(_lanes.Values.Select(static lane => lane.Tail)).ConfigureAwait(false);
        }
        finally
        {
            if (_decoder is not null) await _decoder.DisposeAsync();
        }
    }
}
