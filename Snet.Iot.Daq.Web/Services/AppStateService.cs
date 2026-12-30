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
    public void NotifyServerStateChanged()
    {
        foreach (var callback in Delegate.EnumerateInvocationList(ServerStateChanged))
        {
            try { callback(); }
            catch (Exception ex) { Console.Error.WriteLine($"[AppStateService] 服务状态通知失败 ({ex.GetType().Name})"); }
        }
    }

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
                    RebindProjectNode(node);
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
        // 安装清单变化只影响插件列表和版本显示，无须重写整棵项目树。
        if (kind == ChangeKind.Catalog)
        {
            EntityChanged?.Invoke(kind);
            return;
        }
        lock (ProjectTreeLock)
            ProjectHandlerCore.RefreshBindings(ProjectDict, AddressDict, PluginDict);
        lock (_persistenceLock)
            _pendingPersistence = PersistProjectsAfterEntityChangeAsync(_pendingPersistence);
        EntityChanged?.Invoke(kind);
    }

    /// <summary>提交已打开编辑器的插件选项。两个页面共用写门，避免并发保存或导入替换后误写旧实例。</summary>
    /// <param name="item">打开组包或 WebApi 编辑器时绑定的插件配置。</param>
    /// <param name="update">一次性替换组包或 WebApi 设置，不修改原选项对象。</param>
    /// <returns>配置仍有效且已写入时返回 true，失败时恢复原选项。</returns>
    internal async Task<bool> SavePluginOptionsAsync(PluginConfigModel item, Action<PluginConfigModel> update)
    {
        await ConfigSaveGate.WaitAsync();
        try
        {
            if (!PluginDict.TryGetValue(item.Guid, out var current) || !ReferenceEquals(current, item))
                return false;

            var oldPack = item.AutoPack;
            var oldApi = item.WebApi;
            var oldTime = item.Time;
            var saved = false;
            try
            {
                update(item);
                item.Time = DateTime.Now;
                var snapshot = PluginDict.Values.OrderBy(p => p.Index).ToList().ToJson(true);
                saved = await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.PluginConfigPath, snapshot);
                if (!saved) return false;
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
        return true;
    }

    /// <summary>项目已经落盘或整体重新载入，直接通知其他页面和设备管理器读取当前状态。</summary>
    public void NotifyProjectsChanged(bool reloaded = false)
        => EntityChanged?.Invoke(reloaded ? ChangeKind.Reload : ChangeKind.Project);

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
    {
        await ConfigSaveGate.WaitAsync();
        try
        {
            // 注意：Core 该方法失败返回 false 而不抛异常，必须检查返回值
            string snapshot;
            lock (ProjectTreeLock)
            {
                ProjectHandlerCore.RefreshBindings(ProjectDict, AddressDict, PluginDict);
                snapshot = ProjectDict.ToJson(true);
            }
            if (!await ProjectHandlerCore.WriteToFileWithRetryAsync(WebPaths.ProjectConfigPath, snapshot))
            {
                // 重试已耗尽：写入失败不中断电路，但必须让用户可见（控制台信息区），否则静默丢更新
                _logger.Push("[Error] 项目配置写入失败（已重试 5 次）：ProjectConfig.json 可能被占用");
                return false;
            }
        }
        finally
        {
            ConfigSaveGate.Release();
        }
        NotifyProjectsChanged();
        return true;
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

    /// <summary>导入项目树准备：初始化父子关系 + 全展开 + 回灌全局引用（对齐 LoadAllAsync 处理流程，供导入功能复用）。缺失地址同步落库</summary>
    public void PrepareImportedProjects(ObservableCollection<IProjectTreeViewModel> projects)
    {
        // 事务成功后才回灌字典；冲突不能留下仅存在于内存中的地址副本。
        var imported = AddressStore.Import<AddressModel>(_dbGate.Db, _dbGate.DbLock,
            ProjectHandlerCore.GetReferencedAddresses(projects));
        foreach (var address in imported)
            AddressDict.TryAdd(address.Guid, address);
        ProjectHandlerCore.InitChildrenParent(projects);
        foreach (var node in projects)
        {
            node.IsExpanded = true;
            foreach (var child in node.Children)
                ExpandAll(child);
            RebindProjectNode(node);
        }
    }

    /// <summary>回灌项目树节点的全局引用（DaqDetails/AddressDetails/MqDetails → 全局字典），防断链</summary>
    private void RebindProjectNode(IProjectTreeViewModel node)
    {
        if (node.DaqDetails is not null)
        {
            var guid = node.DaqDetails.Guid;
            if (!PluginDict.TryGetValue(guid, out var global))
            {
                // 项目内嵌副本回灌字典：同样执行 ConfigPath 绝对化（与 LoadAllAsync 一致）
                NormalizeConfigPath(node.DaqDetails);
                PluginDict[guid] = node.DaqDetails;
            }
            else
            {
                node.DaqDetails = global;
            }
            node.UpdateName();
        }
        if (node.Details is not null)
        {
            foreach (var detail in node.Details)
                RebindDetailNode(detail);
        }
        foreach (var child in node.Children)
            RebindProjectNode(child);
    }

    private void RebindDetailNode(IProjectDetailsTreeViewModel node)
    {
        if (node.AddressDetails is not null)
        {
            var guid = node.AddressDetails.Guid;
            if (AddressDict.TryGetValue(guid, out var addr))
            {
                node.AddressDetails = addr;
            }
            else
            {
                IAddressModel target = node.AddressDetails;
                node.AddressDetails = target;
                AddressDict[guid] = target;
            }
            node.UpdateAddressName();
        }
        if (node.MqDetails is not null)
        {
            var guid = node.MqDetails.Guid;
            if (!PluginDict.TryGetValue(guid, out var mq))
            {
                NormalizeConfigPath(node.MqDetails);
                PluginDict[guid] = node.MqDetails;
            }
            else
            {
                node.MqDetails = mq;
            }
            node.UpdateMqName();
        }
        foreach (var child in node.Children)
            RebindDetailNode(child);
    }
    #endregion
}
