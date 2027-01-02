using Snet.Core.@abstract;
using Snet.Model.@interface;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 单个目标的连接探测状态。仅持有已经通过插件状态检查或打开操作的实例引用，
/// 实例及事件生命周期仍由 MqHandler 管理。后台通知只改变状态，不在回调里重连。
/// </summary>
/// <param name="guid">所属连接的不可变标识，与处理器的状态字典键一致。</param>
internal sealed class MqConnectionState(string guid)
{
    /// <summary>多个目标共用处理器时，防止查询到其他目标的就绪状态。</summary>
    internal string Guid { get; } = guid;

    /// <summary>探测失败后的首个重试间隔。后续连续失败翻倍，避免设备高频采样形成重连风暴。</summary>
    private const int InitialDelayMs = 250;

    /// <summary>退避上限；到期后的首次消息触发复查，不使用定时器或额外的后台工作线程。</summary>
    private const int MaximumDelayMs = 8000;

    /// <summary>仅用于协调低频探测结果与插件回调，不持锁调用插件、不跨异步等待。</summary>
    private readonly Lock _sync = new();

    /// <summary>状态检查或打开成功后才发布。正常发送只读取一次引用，无须等待连接门。</summary>
    private IMq? _ready;

    /// <summary>探测期间可能收到离线事件。旧状态检查不能覆盖更新的断线通知。</summary>
    private int _generation;

    /// <summary>上次连续失败采用的间隔，成功建立连接后恢复初值。</summary>
    private int _delayMs;

    /// <summary>使用系统单调计时器记录下次可探测时刻，不受手动校时影响。</summary>
    private long _retryAt;

    /// <summary>已通过探测且未收到失效通知的插件。实际投递结果仍以本条 ProduceAsync 为准。</summary>
    internal IMq? Ready => Volatile.Read(ref _ready);

    /// <summary>仅由持有连接门的调用方进入，记录检查开始时的事件版本，并判断是否仍需退避。</summary>
    /// <param name="generation">本次探测的版本，成功时用于排除较晚到达的故障通知。</param>
    /// <returns>允许尝试连接时为 true。退避中由调用方逐条报告失败。</returns>
    internal bool CanProbe(out int generation)
    {
        lock (_sync)
        {
            generation = _generation;
            return Environment.TickCount64 >= _retryAt;
        }
    }

    /// <summary>插件就绪后才允许直出。断线期间继续组装普通字符串，避免猜测待连接的实例类型。</summary>
    internal bool UsesSdkEncoding => Ready is not null && _usesSdkEncoding;

    /// <summary>仅随连接探测更新，不在逐条发送时反射，不以插件类型为全局缓存键。</summary>
    private bool _usesSdkEncoding;
    private IMq? _inspected;

    /// <summary>
    /// Snet.Core 的 MqAbstract 字符串重载只用指定编码创建独占数组，再调用同一基类的虚拟字节重载。
    /// 必须同时核对这两个接口槽。字符串重写、字节接口另行实现和独立 SDK 均沿用原字符串入口。
    /// </summary>
    /// <param name="connection">宿主实际加载的实例。名称相同的插件可能位于不同加载上下文。</param>
    private static bool UsesSdkProducer(IMq connection)
    {
        try
        {
            var map = connection.GetType().GetInterfaceMap(typeof(IProducer));
            Type? text = null, bytes = null;
            for (int i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var method = map.InterfaceMethods[i];
                if (method.Name != nameof(IProducer.ProduceAsync)) continue;
                var target = map.TargetMethods[i];
                if (method.GetParameters()[1].ParameterType == typeof(string)) text = target.DeclaringType;
                else if (method.GetParameters()[1].ParameterType == typeof(byte[])) bytes = target.GetBaseDefinition().DeclaringType;
            }
            return text is { IsGenericType: true } && text.GetGenericTypeDefinition() == typeof(MqAbstract<,>) && text == bytes;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or TypeLoadException)
        {
            // 可选优化无法识别代理或受限的反射环境时不得导致连接失败。
            return false;
        }
    }

    /// <summary>探测成功。若期间已有故障回调，则本次按插件回执继续，下一条消息重新探测。</summary>
    /// <param name="connection">当前 GUID 对应的原始插件实例。</param>
    /// <param name="generation">探测开始时的版本。</param>
    internal void Connected(IMq connection, int generation)
    {
        // 连接门保证同一目标只有一次探测。可回收的插件类型只在实例变化时核对，断线重试不重复反射。
        if (!ReferenceEquals(_inspected, connection))
        {
            _usesSdkEncoding = UsesSdkProducer(connection);
            _inspected = connection;
        }
        lock (_sync)
        {
            _delayMs = 0;
            _retryAt = 0;
            if (_generation == generation) Volatile.Write(ref _ready, connection);
        }
    }

    /// <summary>创建、状态检查或打开失败才进入退避。主题错误和单条生产失败只要求重新检查。</summary>
    internal void ProbeFailed()
    {
        lock (_sync)
        {
            _delayMs = _delayMs == 0 ? InitialDelayMs : Math.Min(_delayMs * 2, MaximumDelayMs);
            _retryAt = Environment.TickCount64 + _delayMs;
        }
    }

    /// <summary>生产失败或插件报告异常时撤销快路径；连续失败事件不能绕过已经生效的重连间隔。</summary>
    internal void Invalidate()
    {
        lock (_sync)
        {
            _generation++;
            Volatile.Write(ref _ready, null);
        }
    }

    /// <summary>插件可能自行恢复。正向通知只解除等待，不直接将插件视为已连接，也不重置失败次数。</summary>
    internal void AllowProbe()
    {
        lock (_sync) _retryAt = 0;
    }
}
