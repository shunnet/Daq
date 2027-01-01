using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Web.Data;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 全局状态服务（对应 WPF 端 GlobalConfigModel 的三个全局字典 + RebindGlobals 回灌 + uaService/mqttService 服务端实例）。
/// 只做加载/缓存/通知，业务操作一律调 Core。
/// </summary>
public class AppStateService
{
    #region 全局字典与服务实例
    private readonly DbGate _dbGate;
    private readonly LoggerBuffer _logger;
    private readonly object _persistenceLock = new();
    /// <summary>跨电路保护共享项目树的结构修改与快照读取。</summary>
    internal object ProjectTreeLock { get; } = new();
    private Task _pendingPersistence = Task.CompletedTask;
    private long _projectRevision;

    /// <summary>当前已提交的项目版本。导入确认期间若有其他页面完成修改，必须重新选择文件。</summary>
    internal long ProjectRevision => Interlocked.Read(ref _projectRevision);

    /// <summary>配置写门：串行化 PluginConfig.json / ProjectConfig.json 的检查→写文件→改字典→落盘流程（Blazor 多电路并发保护）</summary>
    public readonly SemaphoreSlim ConfigSaveGate = new(1, 1);

    /// <summary>获取按插件唯一标识索引的全局插件配置。</summary>
    public ConcurrentDictionary<string, PluginConfigModel> PluginDict { get; } = new();
    /// <summary>获取按地址唯一标识索引的全局地址配置。</summary>
    public ConcurrentDictionary<string, IAddressModel> AddressDict { get; } = new();
    /// <summary>获取当前项目树根节点集合；遍历和结构修改须持有 <see cref="ProjectTreeLock"/>，持久化由配置写门串行。</summary>
    public ObservableCollection<IProjectTreeViewModel> ProjectDict { get; } = new();

    /// <summary>宿主在服务就绪后发布实例，采集线程和页面无需持有服务操作门即可读取。</summary>
    private volatile OpcUaServiceOperate? _uaService;
    private volatile MqttServiceOperate? _mqttService;

    /// <summary>已启动的 OPC UA 服务端。停止操作在释放实例前先撤销引用。</summary>
    public OpcUaServiceOperate? UaService { get => _uaService; set => _uaService = value; }

    /// <summary>已启动的 MQTT 服务端。编辑器保存的配置不会替换正在监听的实例。</summary>
    public MqttServiceOperate? MqttService { get => _mqttService; set => _mqttService = value; }

    /// <summary>内置服务的操作进度、配置或运行状态变化，供所有在线电路同步刷新。</summary>
    public event Action? ServerStateChanged;

    /// <summary>隔离正在释放的页面，单个回调失败不能影响服务启停及其他电路的状态更新。</summary>
    public void NotifyServerStateChanged() => ServerStateChanged.Publish();

    /// <summary>区分配置来源，使每个电路只重新查询受影响的列表。</summary>
    public enum ChangeKind
    {
        /// <summary>项目结构、名称或软启动标记已提交。</summary>
        Project,
        /// <summary>地址库记录已提交。</summary>
        Address,
        /// <summary>插件实例参数或状态已更新。</summary>
        Plugin,
        /// <summary>已安装插件包清单已改变。</summary>
        Catalog,
        /// <summary>仅插件验证结果变化，无需重写项目文件或重新计算采集配置。</summary>
        PluginStatus,
        /// <summary>整棵项目树或整个数据集被重新加载，所有引用需要复核。</summary>
        Reload
    }

    /// <summary>实体变更通知（地址/插件信息修改后触发，对齐原版 RefreshAsync 感知更新）</summary>
    public event Action<ChangeKind>? EntityChanged;

    /// <summary>创建全局状态服务。</summary>
    /// <param name="dbGate">共享 SQLite 连接及同步入口。</param>
    /// <param name="logger">应用内日志缓冲区。</param>
    public AppStateService(DbGate dbGate, LoggerBuffer logger)
    {
        _dbGate = dbGate;
        _logger = logger;
    }

    #endregion

    #region 加载
    /// <summary>从 JSON 配置 + SQLite 加载插件/地址/项目树并回灌全局引用（对齐 WPF App.xaml.cs Init）</summary>
    public async Task LoadAllAsync()
    {
        PluginDict.Clear();
        if (File.Exists(WebPaths.PluginConfigPath))
        {
            var plugins = PluginHandlerCore.GetPluginUIConfig<ObservableCollection<PluginConfigModel>>(WebPaths.PluginConfigPath);
            if (plugins is not null)
            {
                var pathRepaired = false;
                foreach (var item in plugins)
                {
                    // 自愈：迁移/换机后 PluginConfig.json 可能残留旧环境绝对 ConfigPath（如 C:\Users\...\config\daq），
                    // 后续 UpdateLocalConfig 会把 per-SN 文件写进旧目录（幽灵文件），当前环境的 per-SN 永远是陈旧副本。
                    // 对齐 WPF：ConfigPath 一律是 config/{daq|mq} 相对路径（运行时再绝对化）
                    if (!string.IsNullOrWhiteSpace(item.ConfigPath) && Path.IsPathRooted(item.ConfigPath)
                        && !IsPathUnder(item.ConfigPath, WebPaths.DataDir))
                    {
                        item.ConfigPath = item.Type == Snet.Model.@enum.PluginType.Daq ? "config/daq" : "config/mq";
                        pathRepaired = true;
                    }
                    NormalizeConfigPath(item);
                    PluginDict[item.Guid] = item;
                    // 修复过路径的配置：立即把 per-SN 参数文件重写到当前环境（刷新陈旧副本）
                    if (pathRepaired) item.UpdateLocalConfig();
                }
                // 文件层统一落相对路径（对齐 WPF：ConfigPath = config/{daq|mq}），内存保持绝对化结果；
                // 任何绝对路径（含当前环境绝对）都转相对，幂等，防再次迁移/换机残留
                if (pathRepaired || PluginDict.Values.Any(p => !string.IsNullOrWhiteSpace(p.ConfigPath) && Path.IsPathRooted(p.ConfigPath)))
                {
                    foreach (var item in PluginDict.Values)
                    {
                        if (!string.IsNullOrWhiteSpace(item.ConfigPath) && Path.IsPathRooted(item.ConfigPath))
                            item.ConfigPath = Path.GetRelativePath(WebPaths.DataDir, item.ConfigPath);
                    }
                    await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.PluginConfigPath,
                        new ObservableCollection<PluginConfigModel>(PluginDict.Values.OrderBy(p => p.Index)).ToJson(true));
                }
            }
        }

        AddressDict.Clear();
        lock (_dbGate.DbLock)
        {
            foreach (var row in _dbGate.Db.Table<AddressModel>().ToList())
                AddressDict[row.Guid] = row;
        }

        lock (ProjectTreeLock)
        {
            Interlocked.Increment(ref _projectRevision);
            ProjectDict.Clear();
            if (File.Exists(WebPaths.ProjectConfigPath))
            {
                var projects = ProjectHandlerCore.GetConfig<ObservableCollection<IProjectTreeViewModel>>(WebPaths.ProjectConfigPath)?
                    .GetSource<ObservableCollection<IProjectTreeViewModel>>() ?? new();
                ProjectHandlerCore.InitChildrenParent(projects);
                foreach (var node in projects)
                {
                    node.IsExpanded = true;
                    foreach (var child in node.Children)
                        ExpandAll(child);
                    RebindProjectNode(node, AddressDict, PluginDict);
                    ProjectDict.Add(node);
                }
            }
        }
    }

    #endregion

    #region 实体变更与持久化
    /// <summary>
    /// 实体变更：地址/插件信息修改后调用 → 刷新项目树全部引用与名称（感知更新）→ 持久化项目树。
    /// 对齐原版 GlobalConfigModel.RefreshAsync + 节点 OnInfoEvent 后的 SetAsync：一处改变，所有用到的地方跟着变，且名称变更落盘。
    /// 任务链拥有全部写入；取得配置写门后再读取最新树，避免排队的旧快照覆盖后来的直接项目编辑。
    /// </summary>
    public void NotifyEntityChanged(ChangeKind kind = ChangeKind.Plugin)
    {
        // 安装清单及验证状态只影响展示，不应重写整棵项目树。
        if (kind is ChangeKind.Catalog or ChangeKind.PluginStatus)
        {
            EntityChanged.Publish(kind);
            return;
        }
        lock (ProjectTreeLock)
            ProjectHandlerCore.RefreshBindings(ProjectDict, AddressDict, PluginDict);
        lock (_persistenceLock)
            _pendingPersistence = PersistProjectsAfterEntityChangeAsync(_pendingPersistence);
        EntityChanged.Publish(kind);
    }

    /// <summary>验证任务可能晚于配置保存或删除返回。只接受同一实例、同一参数对应的结果。</summary>
    /// <returns>过期结果返回空；否则返回状态是否变化，供调用者合并整批通知。</returns>
    internal async Task<bool?> SetPluginStatusAsync(PluginConfigModel item, string parameter, bool status)
    {
        await ConfigSaveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return PluginHandlerCore.ApplyVerification(PluginDict, item, parameter, status);
        }
        finally { ConfigSaveGate.Release(); }
    }

    /// <summary>提交已打开编辑器的插件选项。两个页面共用写门，避免并发保存或导入替换后误写旧实例。</summary>
    /// <param name="item">打开组包或 WebApi 编辑器时绑定的插件配置。</param>
    /// <param name="update">在写门内核对打开时的选项引用，匹配才替换该设置并返回真，不修改原选项对象。</param>
    /// <returns>成功返回空；配置过期或写入失败时返回资源键并恢复原选项。</returns>
    internal async Task<string?> SavePluginOptionsAsync(PluginConfigModel item, Func<PluginConfigModel, bool> update)
    {
        await ConfigSaveGate.WaitAsync();
        try
        {
            if (!PluginDict.TryGetValue(item.Guid, out var current) || !ReferenceEquals(current, item))
                return "配置已被修改，请重新打开编辑窗口";

            var oldPack = item.AutoPack;
            var oldApi = item.WebApi;
            var oldTime = item.Time;
            var saved = false;
            try
            {
                if (!update(item)) return "配置已被修改，请重新打开编辑窗口";
                item.Time = DateTime.Now;
                var snapshot = PluginDict.Values.OrderBy(p => p.Index).ToList().ToJson(true);
                saved = await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.PluginConfigPath, snapshot);
                if (!saved) return "插件配置写入失败";
            }
            finally
            {
                if (!saved)
                {
                    item.AutoPack = oldPack;
                    item.WebApi = oldApi;
                    item.Time = oldTime;
                }
            }
        }
        finally
        {
            ConfigSaveGate.Release();
        }
        NotifyEntityChanged();
        return null;
    }

    /// <summary>项目已经落盘或整体重新载入，直接通知其他页面和设备管理器读取当前状态。</summary>
    public void NotifyProjectsChanged(bool reloaded = false)
        => EntityChanged.Publish(reloaded ? ChangeKind.Reload : ChangeKind.Project);

    /// <summary>等待前次写入，按配置写门→项目结构锁的顺序生成最新快照，再异步落盘。</summary>
    /// <param name="previous">本服务拥有的上一次实体写入任务。</param>
    private async Task PersistProjectsAfterEntityChangeAsync(Task previous)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await ConfigSaveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                string snapshot;
                lock (ProjectTreeLock) snapshot = ProjectDict.ToJson(true);
                if (!await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.ProjectConfigPath, snapshot).ConfigureAwait(false))
                    _logger.Push("[Error] 项目配置感知更新落盘失败: ProjectConfig.json 可能被占用");
            }
            finally
            {
                ConfigSaveGate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.Push($"[Error] 项目配置感知更新落盘失败: {ex.Message}");
        }
    }

    /// <summary>等待已排队的实体配置写入完成，供应用停止流程防止丢失最后一次更新。</summary>
    public Task FlushPendingChangesAsync()
    {
        lock (_persistenceLock)
            return _pendingPersistence;
    }

    #endregion

    #region 项目树回灌
    /// <summary>Web 端树默认全展开（加载时 IsExpanded 可能丢失，统一展开提升可操作性）</summary>
    private static void ExpandAll(IProjectTreeViewModel node)
    {
        node.IsExpanded = true;
        foreach (var child in node.Children)
            ExpandAll(child);
    }

    /// <summary>将当前项目树序列化并持久化到项目配置文件。</summary>
    /// <returns>写入成功时为 <see langword="true"/>。</returns>
    public async Task<bool> SaveProjectsAsync()
        => await EditProjectsAsync(static () => static () => { }) is null;

    /// <summary>
    /// 串行化项目命令的校验、修改与持久化。旧电路排队期间目标可能已删除或替换，必须在取得写门后复核。
    /// 写盘失败只撤销本次内存修改，避免全量重载替换其他编辑器和运行中设备持有的对象。
    /// </summary>
    /// <param name="edit">在项目锁内提交修改并返回对应的撤销动作；目标过期时不修改并返回空。</param>
    /// <returns>成功返回空，失败返回可用于两种语言的错误资源键。</returns>
    internal async Task<string?> EditProjectsAsync(Func<Action?> edit)
    {
        await ConfigSaveGate.WaitAsync();
        Action? undo = null;
        bool saved = false;
        try
        {
            string snapshot;
            lock (ProjectTreeLock)
            {
                undo = edit();
                if (undo is null) return "配置已被修改，请重新打开编辑窗口";
                ProjectHandlerCore.RefreshBindings(ProjectDict, AddressDict, PluginDict);
                snapshot = ProjectDict.ToJson(true);
            }
            saved = await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.ProjectConfigPath, snapshot);
            if (!saved) return "项目配置写入失败，请检查磁盘和文件占用情况";
            Interlocked.Increment(ref _projectRevision);
        }
        finally
        {
            try
            {
                if (!saved && undo is not null)
                {
                    lock (ProjectTreeLock)
                    {
                        undo();
                        ProjectHandlerCore.RefreshBindings(ProjectDict, AddressDict, PluginDict);
                    }
                }
            }
            finally { ConfigSaveGate.Release(); }

            if (!saved && undo is not null)
            {
                _logger.PushLocalized("项目配置写入失败，请检查磁盘和文件占用情况", "[Error] ");
                // 其他电路可能在等待文件时已重绘，撤销后让它们重新读取当前树。
                NotifyProjectsChanged();
            }
        }
        NotifyProjectsChanged();
        return null;
    }

    /// <summary>沿父链确认节点仍挂在当前项目树中；只在项目锁内调用，不能仅凭原父节点非空判断。</summary>
    internal bool IsAttached(IProjectTreeViewModel node)
    {
        while (node.Parent is { } parent)
        {
            if (!parent.Children.Contains(node)) return false;
            node = parent;
        }
        return ProjectDict.Contains(node);
    }

    /// <summary>更新现存设备的软启标志。仅在持久化成功后记录结果，任何过期命令均不操作替换后的节点。</summary>
    /// <param name="device">发出命令时的设备节点。</param>
    /// <param name="enabled">下次宿主启动是否自动采集。</param>
    /// <returns>成功返回空，失败时返回原因的资源键。</returns>
    public async Task<string?> SetSoftStartAsync(IProjectTreeViewModel device, bool enabled)
    {
        var error = await EditProjectsAsync(() =>
        {
            if (device.DaqDetails is null || !IsAttached(device) || device.IsSoftStart == enabled) return null;
            bool previous = device.IsSoftStart;
            device.IsSoftStart = enabled;
            return () => device.IsSoftStart = previous;
        });
        if (error is null) _logger.PushLocalized(enabled ? "添加软启采集成功" : "取消软启采集成功", $"[Info] [{device.Name}] ");
        return error;
    }

    #endregion

    #region 路径工具
    /// <summary>
    /// 绝对化插件配置的 ConfigPath：WPF 存的是相对路径（config/daq），
    /// 统一解析到数据目录；空白、非法或越界路径回退到当前插件类型的默认目录。
    /// </summary>
    public static void NormalizeConfigPath(PluginConfigModel model)
    {
        var fallback = Path.GetFullPath(Path.Combine(WebPaths.ConfigPath, model.Type == Snet.Model.@enum.PluginType.Daq ? "daq" : "mq"));
        try
        {
            var path = string.IsNullOrWhiteSpace(model.ConfigPath) ? fallback
                : Path.GetFullPath(Path.Combine(WebPaths.DataDir, model.ConfigPath));
            // 导入的相对 ../ 路径与外部绝对路径同样需要约束，避免后续保存写出数据目录。
            model.ConfigPath = IsPathUnder(path, WebPaths.DataDir) ? path : fallback;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            model.ConfigPath = fallback;
        }
    }

    /// <summary>绝对路径是否位于某根目录之下（用于识别迁移残留的旧环境路径）</summary>
    private static bool IsPathUnder(string path, string root)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 串行导入项目。先用临时索引解析项目内嵌的地址和插件，项目文件落盘前不发布任何新节点或配置。
    /// SQLite 单独提交，文件写入失败或序列化异常时，仅撤销本次新增且版本未变化的地址。
    /// </summary>
    /// <param name="projects">已解析的候选项目树，不能传入正在显示的全局集合。</param>
    /// <returns>项目文件和全局索引均已更新时返回 true。</returns>
    public Task<bool> ImportProjectsAsync(ObservableCollection<IProjectTreeViewModel> projects)
        => TryImportProjectsAsync(projects, ProjectRevision);

    /// <summary>取得配置写锁后再校验选择文件时的版本，避免等待确认或排队期间覆盖其他会话的修改。</summary>
    /// <param name="projects">已解析的候选项目树。</param>
    /// <param name="expectedRevision">本次选择文件前记录的项目版本。</param>
    internal async Task<bool> TryImportProjectsAsync(ObservableCollection<IProjectTreeViewModel> projects, long expectedRevision)
    {
        if (projects.Count == 0 || ReferenceEquals(projects, ProjectDict)) return false;
        await ConfigSaveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (expectedRevision != ProjectRevision) return false;
            var imported = AddressStore.Import<AddressModel>(_dbGate.Db, _dbGate.DbLock,
                ProjectHandlerCore.GetReferencedAddresses(projects), out var inserted);
            bool saved = false;
            try
            {
                // 仅索引导入所涉及的地址。重复点表复用同一份对象，避免复制全部地址库。
                var addresses = new Dictionary<string, IAddressModel>(imported.Count);
                foreach (var address in imported)
                    addresses.Add(address.Guid, AddressDict.TryGetValue(address.Guid, out var current) ? current : address);
                var plugins = new Dictionary<string, PluginConfigModel>(PluginDict);
                ProjectHandlerCore.InitChildrenParent(projects);
                foreach (var node in projects)
                {
                    ExpandAll(node);
                    RebindProjectNode(node, addresses, plugins);
                }
                saved = await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.ProjectConfigPath, projects.ToJson(true))
                    .ConfigureAwait(false);
                if (!saved) return false;
                lock (ProjectTreeLock)
                {
                    foreach (var pair in addresses) AddressDict.TryAdd(pair.Key, pair.Value);
                    foreach (var pair in plugins) PluginDict.TryAdd(pair.Key, pair.Value);
                    ProjectDict.Clear();
                    foreach (var node in projects) ProjectDict.Add(node);
                    Interlocked.Increment(ref _projectRevision);
                }
            }
            finally
            {
                if (!saved && inserted.Count != 0)
                    AddressStore.RollbackImport(_dbGate.Db, _dbGate.DbLock, inserted);
            }
        }
        finally { ConfigSaveGate.Release(); }
        NotifyProjectsChanged(reloaded: true);
        return true;
    }

    /// <summary>回灌项目树节点的全局引用（DaqDetails/AddressDetails/MqDetails → 全局字典），防断链</summary>
    private static void RebindProjectNode(IProjectTreeViewModel node,
        IDictionary<string, IAddressModel> addresses, IDictionary<string, PluginConfigModel> plugins)
    {
        if (node.DaqDetails is not null)
        {
            var guid = node.DaqDetails.Guid;
            if (!plugins.TryGetValue(guid, out var global))
            {
                // 项目内嵌副本回灌字典：同样执行 ConfigPath 绝对化（与 LoadAllAsync 一致）
                NormalizeConfigPath(node.DaqDetails);
                plugins[guid] = node.DaqDetails;
            }
            else
            {
                node.DaqDetails = global;
            }
            node.UpdateName();
        }
        if (node.Details is not null)
        {
            node.Details.InitChildrenParent();
            foreach (var detail in node.Details)
                RebindDetailNode(detail, addresses, plugins);
        }
        foreach (var child in node.Children)
            RebindProjectNode(child, addresses, plugins);
    }

    /// <summary>逐层回灌地址和转发配置，导入时只改动临时索引，启动时直接使用全局索引。</summary>
    private static void RebindDetailNode(IProjectDetailsTreeViewModel node,
        IDictionary<string, IAddressModel> addresses, IDictionary<string, PluginConfigModel> plugins)
    {
        if (node.AddressDetails is not null)
        {
            var guid = node.AddressDetails.Guid;
            if (addresses.TryGetValue(guid, out var addr))
            {
                node.AddressDetails = addr;
            }
            else
            {
                IAddressModel target = node.AddressDetails;
                node.AddressDetails = target;
                addresses[guid] = target;
            }
            node.UpdateAddressName();
        }
        if (node.MqDetails is not null)
        {
            var guid = node.MqDetails.Guid;
            if (!plugins.TryGetValue(guid, out var mq))
            {
                NormalizeConfigPath(node.MqDetails);
                plugins[guid] = node.MqDetails;
            }
            else
            {
                node.MqDetails = mq;
            }
            node.UpdateMqName();
        }
        foreach (var child in node.Children)
            RebindDetailNode(child, addresses, plugins);
    }
    #endregion
}
