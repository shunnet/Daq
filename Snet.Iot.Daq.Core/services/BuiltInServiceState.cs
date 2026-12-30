using Snet.Iot.Daq.Core.mvvm;

namespace Snet.Iot.Daq.Core.services;

/// <summary>
/// 单个内置服务的运行状态。控制台、托盘与 Web 会话按需读取，不保留驱动实例、未提交的配置或用户语言。
/// 只在读写状态时持有短锁，翻译、通知及异步服务操作均在锁外执行。
/// </summary>
/// <param name="mqtt">为真表示 MQTT，否则表示 OPC UA。</param>
public class BuiltInServiceState(bool mqtt) : BindNotify
{
    /// <summary>同一服务的更新成组发布，避免并发读取时出现半更新的可空值。</summary>
    private readonly Lock _gate = new();

    /// <summary>最后一次成功读取或保存的端口，运行期间可能与实际监听端口不同。</summary>
    private int? _configuredPort;

    /// <summary>仅在启动报告端口冲突时保留实际失败端口，编辑下一次配置不会改写历史原因。</summary>
    private int? _failedPort;

    /// <summary>协议名称，与界面语言无关。</summary>
    public string Name { get; } = mqtt ? "MQTT" : "OPC UA";

    /// <summary>日志来源标识，区分两个端口相同或同时发生错误的服务。</summary>
    public string Id { get; } = mqtt ? "service:mqtt" : "service:ua";

    /// <summary>启动成功为 true，生命周期操作失败为 false，未启动或主动停止为 null。</summary>
    public bool? Running { get { lock (_gate) return field; } private set; }

    /// <summary>正在加载、编辑、启动或停止。忙碌期间拒绝再次操作同一个服务。</summary>
    public bool IsBusy { get { lock (_gate) return field; } private set; }

    /// <summary>是否已有配置文件。文件损坏时仍为真，避免误以为可以直接覆盖原件。</summary>
    public bool HasConfiguration { get { lock (_gate) return field; } private set; }

    /// <summary>运行时显示本次启动使用的端口，其他状态显示已保存端口，配置不可读时为空。</summary>
    public int? Port { get { lock (_gate) return field; } private set; }

    /// <summary>运行中保存不同端口后提示下次启动生效，改回当前端口或停止后自动清除。</summary>
    public int? PendingPort
    {
        get { lock (_gate) return Running == true && _configuredPort != Port ? _configuredPort : null; }
    }

    /// <summary>运行状态发生变化的本地时间。编辑、取消和重复失败均不重置该时间。</summary>
    public DateTime? ChangedAt { get { lock (_gate) return field; } private set; }

    /// <summary>上次生命周期操作失败的资源键。客户端认证和设备转发异常只进入日志。</summary>
    public string? ErrorKey { get { lock (_gate) return field; } private set; }

    /// <summary>紧凑按钮和托盘菜单使用的短操作文案资源键。</summary>
    public string ActionKey
    {
        get
        {
            lock (_gate) return IsBusy ? "正在处理" : Running switch
            {
                true => "停止", false => "重试", null => "启动"
            };
        }
    }

    /// <summary>详情页完整操作文案的资源键。</summary>
    public string DetailActionKey
    {
        get
        {
            lock (_gate) return IsBusy ? "正在处理" : Running switch
            {
                true => "停止服务", false => "重试启动", null => "启动服务"
            };
        }
    }

    /// <summary>当前状态的资源键，区分主动停止、停止失败和启动失败。</summary>
    public string StatusKey
    {
        get
        {
            lock (_gate) return Running switch
            {
                true => "已启动",
                false => ErrorKey == "服务端停止失败" ? "停止失败" : "启动失败",
                null => "已停止"
            };
        }
    }

    /// <summary>按当前会话语言格式化故障描述。仅在驱动明确返回端口冲突时展示对应端口。</summary>
    /// <param name="t">调用方当前会话的翻译函数。</param>
    public string? FailureText(Func<string, string> t)
    {
        (string? error, int? failed) snapshot;
        lock (_gate) snapshot = (ErrorKey, _failedPort);
        return snapshot.failed is int port ? string.Format(t("端口 {0} 已被占用"), port)
            : snapshot.error == null ? null : t(snapshot.error);
    }

    /// <summary>根据最近一次失败和已保存端口，提示更换端口或重试。</summary>
    /// <param name="t">调用方当前会话的翻译函数。</param>
    public string FailureHint(Func<string, string> t)
    {
        (string? error, int? failed, int? port) snapshot;
        lock (_gate) snapshot = (ErrorKey, _failedPort, Port);
        if (snapshot.error != "监听端口已被占用") return t("请检查服务配置和运行日志后重试。");
        return snapshot.port is int port && port != snapshot.failed
            ? string.Format(t("端口 {0} 将在下次启动时生效。"), port)
            : t("请更换端口，或释放该端口后重试。");
    }

    /// <summary>已启动时展示真实监听端口，未配置时不虚构默认值。</summary>
    /// <param name="t">调用方当前会话的翻译函数。</param>
    public string PortText(Func<string, string> t)
    {
        (int? port, bool exists) snapshot;
        lock (_gate) snapshot = (Port, HasConfiguration);
        return snapshot.port?.ToString() ?? (snapshot.exists ? "—" : t("未配置"));
    }

    /// <summary>显示已保存但尚未用于运行实例的端口。</summary>
    /// <param name="t">调用方当前会话的翻译函数。</param>
    public string? PendingHint(Func<string, string> t) => PendingPort is int port
        ? string.Format(t("端口 {0} 将在下次启动时生效。"), port) : null;

    /// <summary>
    /// 将驱动返回的明确故障映射为可展示的资源键。未知错误使用对应协议的通用提示，
    /// 不回显可能包含路径、证书、连接串或用户凭据的异常消息。
    /// </summary>
    /// <param name="message">内部驱动返回的启动错误，仅用于识别已知原因。</param>
    public string StartError(string? message)
    {
        bool Contains(string text) => message?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        if (Contains("AddressAlreadyInUse") || Contains("address already in use") ||
            Contains("only one usage of each socket address") || Contains("通常每个套接字地址") || Contains("端口已被占用"))
            return "监听端口已被占用";
        if (Contains("AddressNotAvailable") || Contains("cannot assign requested address") ||
            Contains("在其上下文中，该请求的地址无效") || Contains("以一种访问权限不允许的方式访问套接字"))
            return "无法绑定监听地址或端口";
        if (Contains("服务端应用证书") || Contains("BadCertificate") || Contains("certificate is invalid"))
            return "服务证书异常";
        if (Contains("端口必须在") || Contains("用户名认证模式必须显式配置"))
            return Name == "MQTT" ? "MQTT 配置无效" : "OPC UA 配置无效";
        return Name == "MQTT" ? "MQTT 服务启动失败" : "OPC UA 服务启动失败";
    }

    /// <summary>原子占用当前服务。多个页面或托盘同时发起操作时只有首次请求进入执行。</summary>
    public bool TryBegin()
    {
        lock (_gate)
        {
            if (IsBusy) return false;
            IsBusy = true;
        }
        NotifyBusy();
        return true;
    }

    /// <summary>占用成功的操作结束时在 finally 中释放，取消和异常也需恢复交互。</summary>
    public void End()
    {
        lock (_gate)
        {
            if (!IsBusy) return;
            IsBusy = false;
        }
        NotifyBusy();
    }

    /// <summary>忙碌标记和相关操作文案一次更新，不通知无关的服务状态。</summary>
    private void NotifyBusy()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ActionKey));
        OnPropertyChanged(nameof(DetailActionKey));
    }

    /// <summary>先同步配置和端口，再通知绑定方，保证首次回调即可读取一致的端口信息。</summary>
    /// <param name="exists">配置文件是否存在。</param>
    /// <param name="port">已解析的服务端口，配置不存在或解析失败时为空。</param>
    public void SetConfiguration(bool exists, int? port)
    {
        bool existsChanged, portChanged, pendingChanged;
        lock (_gate)
        {
            var previous = (HasConfiguration, Port, PendingPort);
            HasConfiguration = exists;
            _configuredPort = exists ? port : null;
            if (Running != true) Port = _configuredPort;
            existsChanged = previous.HasConfiguration != HasConfiguration;
            portChanged = previous.Port != Port;
            pendingChanged = previous.PendingPort != PendingPort;
        }
        if (existsChanged) OnPropertyChanged(nameof(HasConfiguration));
        if (portChanged) OnPropertyChanged(nameof(Port));
        if (pendingChanged) OnPropertyChanged(nameof(PendingPort));
    }

    /// <summary>发布启停结果。只在状态变化时记录时间，失败重试可单独更新原因和实际失败端口。</summary>
    /// <param name="running">启动成功、失败或已停止。</param>
    /// <param name="errorKey">失败时使用的安全资源键，不传入原始驱动消息或配置文本。</param>
    public void SetRunning(bool? running, string? errorKey = null)
    {
        bool runningChanged, portChanged, pendingChanged, errorChanged;
        lock (_gate)
        {
            var previous = (Running, Port, PendingPort, ErrorKey, _failedPort);
            Running = running;
            ErrorKey = running == false ? errorKey : null;
            _failedPort = ErrorKey == "监听端口已被占用" ? _configuredPort : null;
            runningChanged = previous.Running != Running;
            if (runningChanged)
            {
                ChangedAt = DateTime.Now;
                Port = _configuredPort;
            }
            portChanged = previous.Port != Port;
            pendingChanged = previous.PendingPort != PendingPort;
            errorChanged = previous.ErrorKey != ErrorKey || previous._failedPort != _failedPort;
        }
        if (runningChanged)
        {
            OnPropertyChanged(nameof(Running));
            OnPropertyChanged(nameof(ChangedAt));
            OnPropertyChanged(nameof(ActionKey));
            OnPropertyChanged(nameof(DetailActionKey));
        }
        if (portChanged) OnPropertyChanged(nameof(Port));
        if (pendingChanged) OnPropertyChanged(nameof(PendingPort));
        if (errorChanged) OnPropertyChanged(nameof(ErrorKey));
        if (runningChanged || errorChanged) OnPropertyChanged(nameof(StatusKey));
    }
}
