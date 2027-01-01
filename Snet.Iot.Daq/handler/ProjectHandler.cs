using Snet.Core.handler;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.view;
using Snet.Iot.Daq.viewModel;
using Snet.Log;
using Snet.Utility;
using System.Collections.ObjectModel;

namespace Snet.Iot.Daq.handler
{

    /// <summary>
    /// 项目树形结构处理器，提供树节点的选中、展开、查找、移除、配置保存与加载等操作。
    /// </summary>
    public static class ProjectHandler
    {
        private static readonly SemaphoreSlim SaveGate = new(1, 1);
        /// <summary>将已提交的配置同步到所有项目引用，保存项目副本并等待控制台完成配置切换。</summary>
        public static async Task RefreshBindingsAsync()
        {
            var projects = GlobalConfigModel.ProjectDict;
            ProjectHandlerCore.RefreshBindings(projects, GlobalConfigModel.AddressDict, GlobalConfigModel.PluginDict);
            bool saved = projects.Count == 0 || await SaveConfigAsync(projects, GlobalConfigModel.UI_ProjectConfigPath);
            await GlobalConfigModel.RefreshAsync();
            if (!saved) throw new System.IO.IOException(App.Translate("项目配置写入失败，请检查磁盘和文件占用情况"));
        }

        /// <summary>
        /// 回灌项目详情树节点的全局数据（地址、MQ插件等）
        /// </summary>
        /// <param name="nodes">详情树节点集合</param>
        public static void RebindGlobals(this IEnumerable<IProjectDetailsTreeViewModel> nodes)
        {
            foreach (var node in nodes)
            {
                RebindDetailNode(node);
            }
        }

        /// <summary>
        /// 回灌项目树节点的全局数据（采集设备、地址、MQ 等）
        /// </summary>
        /// <param name="trees">项目树根节点集合</param>
        public static void RebindGlobals(this ObservableCollection<IProjectTreeViewModel> trees)
        {
            foreach (var node in trees)
            {
                RebindProjectNode(node);
            }
        }

        /// <summary>
        /// 异步保存项目配置到 JSON 文件<br/>
        /// 包含重试机制（最多5次，间隔500ms），用于处理文件被占用的情况<br/>
        /// 注意：不再自动触发 RefreshAsync —— 调用方均已在保存后显式刷新，<br/>
        /// 原逻辑形成"保存→刷新→设备重启→再保存"的级联链，并发堆积导致内存暴涨
        /// </summary>
        /// <param name="data">待保存的项目树数据</param>
        /// <param name="path">配置文件保存路径</param>
        /// <returns>true 表示写入成功；false 表示达到最大重试次数或发生非 IO 异常</returns>
        public static Task<bool> SaveConfigAsync(ObservableCollection<IProjectTreeViewModel> data, string path) =>
            SaveConfigAsync(data, path, null);

        /// <summary>提交项目编辑。失败时先撤销本次修改，再提示用户，防止把未落盘的配置应用到运行设备。</summary>
        /// <param name="projects">当前项目或尚未替换全局状态的导入项目。</param>
        /// <param name="rollback">只撤销本次修改，不重建整个项目树，保留其他窗口已绑定的引用。</param>
        /// <returns>只有写盘成功才允许刷新运行设备或显示成功提示。</returns>
        internal static async Task<bool> SaveChangeAsync(ObservableCollection<IProjectTreeViewModel> projects, Action rollback)
        {
            if (await SaveConfigAsync(projects, GlobalConfigModel.UI_ProjectConfigPath, rollback)) return true;
            await Windows.Controls.message.MessageBox.Show(App.Translate("项目配置写入失败，请检查磁盘和文件占用情况"),
                App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            return false;
        }

        /// <summary>写入和失败补偿使用同一把锁，避免等待中的选中状态保存抢先写出未提交的数据。</summary>
        /// <param name="data">待持久化的项目集合。</param>
        /// <param name="path">项目文件路径。</param>
        /// <param name="rollback">写入失败后的补偿操作。单纯保存视图状态时为空。</param>
        /// <returns>项目文件是否持久化成功。</returns>
        internal static async Task<bool> SaveConfigAsync(ObservableCollection<IProjectTreeViewModel> data, string path, Action? rollback)
        {
            await SaveGate.WaitAsync();
            try
            {
                string content;
                try
                {
                    content = data.ToJson(true);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or Newtonsoft.Json.JsonException or NotSupportedException)
                {
                    rollback?.Invoke();
                    LogHelper.Error($"项目配置序列化失败: {ex.Message}");
                    return false;
                }

                bool saved = await ProjectHandlerCore.WriteToFileWithRetryAsync(
                    path,
                    content,
                    onRetry: (retries, msg) => LogHelper.Error($"文件被占用，重试 {retries}/5：{msg}"),
                    onError: msg => LogHelper.Error($"配置保存失败: {msg}"));
                if (!saved) rollback?.Invoke();
                return saved;
            }
            finally
            {
                SaveGate.Release();
            }
        }

        /// <summary>
        /// 创建项目详情界面实例及其 ViewModel<br/>
        /// 用于双击树节点时动态创建设备详情页
        /// </summary>
        /// <param name="bossProject">项目树根集合</param>
        /// <param name="project">当前选中的项目节点</param>
        /// <returns>界面实例和 ViewModel 的元组</returns>
        public static (ProjectDetails view, ProjectDetailsModel model) CreateDetails(this ObservableCollection<IProjectTreeViewModel> bossProject, IProjectTreeViewModel project)
        {
            ProjectDetails p = new ProjectDetails();
            var pModel = p.DataContext as ProjectDetailsModel
                ?? throw new InvalidOperationException("项目详情视图未绑定 ProjectDetailsModel");
            pModel.SetValue(project, bossProject);
            return (p, pModel);
        }

        /// <summary>
        /// 回灌单个项目节点的全局数据（采集设备、地址、MQ 等），并递归处理子节点。
        /// </summary>
        /// <param name="node">待回灌的项目树节点</param>
        public static void RebindProjectNode(this IProjectTreeViewModel node)
        {
            // 🔥 回灌采集设备 / 插件（PluginConfigModel）
            if (node.DaqDetails != null)
            {
                var guid = node.DaqDetails.Guid;

                if (GlobalConfigModel.PluginDict.TryGetValue(guid, out var global))
                {
                    node.DaqDetails = global;
                }
                else
                {
                    GlobalConfigModel.PluginDict[guid] = node.DaqDetails;
                }

                node.UpdateName();
            }

            // 🔥 回灌地址 / MQ 等详情
            if (node.Details != null)
            {
                node.Details.RebindGlobals();
            }

            // 递归子节点
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                {
                    RebindProjectNode(child);
                }
            }
        }
        /// <summary>
        /// 回灌单个详情树节点的全局数据（地址、MQ 插件等），并递归处理子节点。
        /// </summary>
        /// <param name="node">待回灌的详情树节点</param>
        public static void RebindDetailNode(this IProjectDetailsTreeViewModel node)
        {
            // 🔥 AddressModel 回灌
            if (node.AddressDetails != null)
            {
                var guid = node.AddressDetails.Guid;

                if (GlobalConfigModel.AddressDict.TryGetValue(guid, out var global))
                {
                    node.AddressDetails = global;
                }
                else
                {
                    GlobalConfigModel.AddressDict[guid] = node.AddressDetails;
                }

                node.UpdateAddressName();
            }

            // 🔥 PluginConfigModel（MQ / 设备）回灌
            if (node.MqDetails != null)
            {
                var guid = node.MqDetails.Guid;

                if (GlobalConfigModel.PluginDict.TryGetValue(guid, out var global))
                {
                    node.MqDetails = global;
                }
                else
                {
                    GlobalConfigModel.PluginDict[guid] = node.MqDetails;
                }

                node.UpdateMqName();
            }

            // 递归子节点
            if (node.Children != null && node.Children.Count > 0)
            {
                foreach (var child in node.Children)
                {
                    RebindDetailNode(child);
                }
            }
        }

        /// <summary>
        /// 获取所有已经存在的项目配置，从 JSON 文件加载并回灌全局字典
        /// </summary>
        public static ObservableCollection<IProjectTreeViewModel> GetAllProject()
        {
            GlobalConfigModel.ProjectDict = ProjectHandlerCore.GetConfig<ObservableCollection<IProjectTreeViewModel>>(GlobalConfigModel.UI_ProjectConfigPath)?.GetSource<ObservableCollection<IProjectTreeViewModel>>() ?? new();
            GlobalConfigModel.ProjectDict.InitChildrenParent();
            GlobalConfigModel.ProjectDict.RebindGlobals();
            return GlobalConfigModel.ProjectDict;
        }


    }
}
