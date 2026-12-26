using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@enum;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Iot.Daq.view;
using Snet.Model.@enum;
using Snet.Utility;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 项目设置视图模型，提供项目树形节点的增删改、展开/折叠、启停标记以及配置保存等功能。
    /// </summary>
    public class ProjectSettingsModel : BindNotify
    {
        #region 构造函数
        /// <summary>
        /// 构造函数，初始化项目树节点配置数据
        /// </summary>
        public ProjectSettingsModel()
        {
            _ = InitAsync();
        }
        #endregion

        #region 属性
        /// <summary>
        /// 节点集合
        /// </summary>
        public ObservableCollection<IProjectTreeViewModel> ProjectNode
        {
            get => projectNode;
            set => SetProperty(ref projectNode, value);
        }
        private ObservableCollection<IProjectTreeViewModel> projectNode = new ObservableCollection<IProjectTreeViewModel>();

        /// <summary>
        /// 选中的节点
        /// </summary>
        public IProjectTreeViewModel? ProjectNodeSelectedItem
        {
            get => GetProperty(() => ProjectNodeSelectedItem);
            set => SetProperty(() => ProjectNodeSelectedItem, value);
        }

        /// <summary>
        /// 显示隐藏
        /// </summary>
        public Visibility TabControlVisibility
        {
            get => tabControlVisibility;
            set => SetProperty(ref tabControlVisibility, value);
        }
        private Visibility tabControlVisibility = Visibility.Collapsed;

        /// <summary>
        /// 详情节点
        /// </summary>
        public ObservableCollection<ProjectDetailsTabControlModel> DetailsNode
        {
            get => detailsNode;
            set => SetProperty(ref detailsNode, value);
        }
        private ObservableCollection<ProjectDetailsTabControlModel> detailsNode = new ObservableCollection<ProjectDetailsTabControlModel>();

        /// <summary>
        /// 设备选中的节点
        /// </summary>
        public ProjectDetailsTabControlModel DetailsNodeSelectedItem
        {
            get => GetProperty(() => DetailsNodeSelectedItem);
            set => SetProperty(() => DetailsNodeSelectedItem, value);
        }

        /// <summary>
        /// 查询的内容
        /// </summary>
        /// <returns></returns>
        public string QueryContent
        {
            get => GetProperty(() => QueryContent);
            set => SetProperty(() => QueryContent, value);
        }

        /// <summary>
        /// 查询的项
        /// </summary>
        public List<string> SelectItems
        {
            get => _selectItems;
            set => SetProperty(ref _selectItems, value);
        }
        private List<string> _selectItems = new List<string>();
        #endregion

        #region 命令
        /// <summary>
        /// 展开所有项目
        /// </summary>
        public IAsyncRelayCommand ExpandAllProject => expandAllProject ??= new AsyncRelayCommand(ExpandAllProjectAsync);
        private IAsyncRelayCommand? expandAllProject;
        private Task ExpandAllProjectAsync()
        {
            ProjectNode.IsExpandedAll(true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 折叠所有项目
        /// </summary>
        public IAsyncRelayCommand CollapseAllProject => collapseAllProject ??= new AsyncRelayCommand(CollapseAllProjectAsync);
        private IAsyncRelayCommand? collapseAllProject;
        private Task CollapseAllProjectAsync()
        {
            ProjectNode.IsExpandedAll(false);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 展开选中项目的所有子项目
        /// </summary>
        public IAsyncRelayCommand ExpandProject => expandProject ??= new AsyncRelayCommand(ExpandProjectAsync);
        private IAsyncRelayCommand? expandProject;
        private Task ExpandProjectAsync()
        {
            ProjectNodeSelectedItem?.SetExpandedRecursive(true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 折叠选中项目的所有子项目
        /// </summary>
        public IAsyncRelayCommand CollapseProject => collapseProject ??= new AsyncRelayCommand(CollapseProjectAsync);
        private IAsyncRelayCommand? collapseProject;
        private Task CollapseProjectAsync()
        {
            ProjectNodeSelectedItem?.SetExpandedRecursive(false);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 添加顶级项
        /// </summary>
        public IAsyncRelayCommand AddTopProject => addTopProject ??= new AsyncRelayCommand(AddTopProjectAsync);
        private IAsyncRelayCommand? addTopProject;
        private async Task AddTopProjectAsync()
        {
            IProjectTreeViewModel project = new ProjectTreeViewModel(string.Empty);
            GlobalConfigModel.param.SetBasics(project);
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not IProjectTreeViewModel item || item.Name.IsNullOrWhiteSpace())
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("存在空数据！"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    return;
                }
                ProjectNode.Add(item);
                ProjectNodeSelectedItem = item;
                await item.SetAsync(ProjectNode);
                await GlobalConfigModel.RefreshAsync();
            }
        }

        /// <summary>
        /// 导出项目
        /// </summary>
        public IAsyncRelayCommand ExportProject => exportProject ??= new AsyncRelayCommand(ExportProjectAsync);
        private IAsyncRelayCommand? exportProject;
        private async Task ExportProjectAsync()
        {
            if (ProjectNode.Count > 0)
            {
                string path = GlobalConfigModel.SelectFolder();
                if (!string.IsNullOrEmpty(path))
                {
                    FileHandler.StringToFile(Path.Combine(path, $"Project[{DateTime.Now.ToString("yyyyMMddHHmmss")}].json"), ProjectNode.ToJson());
                    await Windows.Controls.message.MessageBox.Show(App.Translate("导出成功"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }

        /// <summary>
        /// 导入项目
        /// </summary>
        public IAsyncRelayCommand ImportProject => importProject ??= new AsyncRelayCommand(ImportProjectAsync);
        private IAsyncRelayCommand? importProject;
        private async Task ImportProjectAsync()
        {
            string file = GlobalConfigModel.SelectFiles("json");
            if (!string.IsNullOrEmpty(file))
            {
                ObservableCollection<IProjectTreeViewModel>? models;
                try
                {
                    const long maxProjectFileSize = 10 * 1024 * 1024;
                    if (new FileInfo(file).Length > maxProjectFileSize)
                        throw new InvalidDataException("项目文件超过大小限制");
                    models = (await File.ReadAllTextAsync(file)).ToJsonEntity<ObservableCollection<IProjectTreeViewModel>>();
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or SQLite.SQLiteException or ArgumentException)
                {
                    Snet.Log.LogHelper.Error($"项目导入失败: {ex.Message}");
                    await Windows.Controls.message.MessageBox.Show(App.Translate("导入失败"),
                        App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    return;
                }
                if (models == null)
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("导入失败"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
                else
                {
                    if (ProjectNode.Count > 0)
                    {
                        if (!await Windows.Controls.message.MessageBox.Show(App.Translate("确定覆盖当前项目列表吗？"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Information))
                        {
                            return;
                        }
                    }

                    try
                    {
                        var addresses = AddressStore.Import<AddressModel>(GlobalConfigModel.sqliteOperate, GlobalConfigModel.DbLock,
                            ProjectHandlerCore.GetReferencedAddresses(models));
                        foreach (var address in addresses) GlobalConfigModel.AddressDict.TryAdd(address.Guid, address);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or SQLite.SQLiteException)
                    {
                        Snet.Log.LogHelper.Error($"项目地址导入失败: {ex.Message}");
                        await Windows.Controls.message.MessageBox.Show(App.Translate("导入失败"),
                            App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        return;
                    }
                    //设置父级关系
                    models.InitChildrenParent();
                    // 已存在的点位与插件以当前配置为准，导出的项目副本也必须与运行时一致。
                    ProjectHandlerCore.RefreshBindings(models, GlobalConfigModel.AddressDict, GlobalConfigModel.PluginDict);
                    // 先验证持久化成功，再替换现有树；失败时原项目保持不变。
                    if (!await ProjectHandler.SaveConfigAsync(models, GlobalConfigModel.UI_ProjectConfigPath))
                    {
                        await Windows.Controls.message.MessageBox.Show(App.Translate("项目配置写入失败，请检查磁盘和文件占用情况"),
                            App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        return;
                    }
                    models.RebindGlobals();
                    GlobalConfigModel.pluginSettings.RefreshImportedConfigs();
                    // 保持全局集合实例稳定，控制台与项目界面继续使用同一集合。
                    GlobalConfigModel.ProjectDict.Clear();
                    foreach (var node in models) GlobalConfigModel.ProjectDict.Add(node);
                    ProjectNode = GlobalConfigModel.ProjectDict;
                    ProjectNodeSelectedItem = ProjectHandlerCore.GetFirstSelectItem(ProjectNode);
                    DetailsNode.Clear();
                    if (ProjectNodeSelectedItem?.NodeType == ProjectNodeType.Device)
                    {
                        await AddSelectDeviceNodeAsync(ProjectNodeSelectedItem);
                    }
                    await GlobalConfigModel.RefreshAsync();
                    await Windows.Controls.message.MessageBox.Show(App.Translate("导入成功"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }

        /// <summary>
        /// 添加项目
        /// </summary>
        public IAsyncRelayCommand AddProject => addProject ??= new AsyncRelayCommand(AddProjectAsync);
        private IAsyncRelayCommand? addProject;
        private async Task AddProjectAsync()
        {
            if (ProjectNodeSelectedItem is not { NodeType: ProjectNodeType.Describe } target)
                return;

            IProjectTreeViewModel project = new ProjectTreeViewModel(string.Empty);
            GlobalConfigModel.param.SetBasics(project);
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not IProjectTreeViewModel item || item.Name.IsNullOrWhiteSpace())
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("存在空数据！"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    return;
                }
                target.Children.Add(item);
                ProjectNodeSelectedItem = item; //在把子集设置为选中的节点
                await item.SetAsync(ProjectNode);
                await GlobalConfigModel.RefreshAsync();
            }
        }

        /// <summary>
        /// 修改项目
        /// </summary>
        public IAsyncRelayCommand UpdateProject => updateProject ??= new AsyncRelayCommand(UpdateProjectAsync);
        private IAsyncRelayCommand? updateProject;
        private async Task UpdateProjectAsync()
        {
            if (ProjectNodeSelectedItem is not { NodeType: ProjectNodeType.Describe } target)
                return;

            string name = target.Name;
            GlobalConfigModel.param.SetBasics(new ProjectTreeViewModel(name));
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not IProjectTreeViewModel item || item.Name.IsNullOrWhiteSpace())
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("存在空数据！"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    return;
                }
                target.Name = item.Name;
                await target.SetAsync(ProjectNode);
                await GlobalConfigModel.RefreshAsync();
            }
        }

        /// <summary>
        /// 添加设备
        /// </summary>
        public IAsyncRelayCommand AddDevice => addDevice ??= new AsyncRelayCommand(AddDeviceAsync);
        private IAsyncRelayCommand? addDevice;
        private async Task AddDeviceAsync()
        {
            if (ProjectNodeSelectedItem is not { NodeType: ProjectNodeType.Describe } target)
                return;

            GlobalConfigModel.deviceModel.SetValue(PluginType.Daq);
            if ((await DialogHost.Show(GlobalConfigModel.device, GlobalConfigModel.DialogHostTag_ClickClose))?.ToBool() == true)
            {
                if (GlobalConfigModel.deviceModel.GetValue() is not { } plugin)
                    return;

                IProjectTreeViewModel item = new ProjectTreeViewModel(plugin);

                if (ProjectNode.QueryDeviceUnique(item))
                {
                    target.Children.Add(item);
                    ProjectNodeSelectedItem = item; //在把子集设置为选中的节点
                    await item.SetAsync(ProjectNode);
                    await AddSelectDeviceNodeAsync(item);
                    await GlobalConfigModel.RefreshAsync();
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("此设备已添加！"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// 移除
        /// </summary>
        public IAsyncRelayCommand Remove => remove ??= new AsyncRelayCommand(RemoveAsync);
        private IAsyncRelayCommand? remove;
        private async Task RemoveAsync()
        {
            if (ProjectNodeSelectedItem is { } target)
            {
                if (await Windows.Controls.message.MessageBox.Show(App.Translate("确定移除选中的项吗？"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question))
                {
                    //拷贝
                    var parent = target.Parent;
                    //移除
                    ProjectNode.RemoveNode(target);
                    //更新特殊数据
                    parent?.UpdateSpecialData();
                    //清理tab
                    RemoveSelectDeviceNode(target);
                    // 清空选中项，防止绑定未更新
                    ProjectNodeSelectedItem = null;
                    //保存配置
                    await ProjectHandler.SaveConfigAsync(ProjectNode, GlobalConfigModel.UI_ProjectConfigPath);
                    await GlobalConfigModel.RefreshAsync();
                    await Windows.Controls.message.MessageBox.Show(App.Translate("移除成功"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }



        /// <summary>
        /// 复制唯一标识符
        /// </summary>
        public IAsyncRelayCommand CopySN => copySN ??= new AsyncRelayCommand(CopySNAsync);
        private IAsyncRelayCommand? copySN;
        private Task CopySNAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails?.SN is { Length: > 0 } sn)
                System.Windows.Clipboard.SetDataObject(sn);
            return Task.CompletedTask;
        }


        /// <summary>
        /// 设置自动组包
        /// </summary>
        public IAsyncRelayCommand SettingsAutoPack => p_SettingsAutoPack ??= new AsyncRelayCommand(SettingsAutoPackAsync);
        private IAsyncRelayCommand? p_SettingsAutoPack;
        private async Task SettingsAutoPackAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.SettingsAutoPack.ExecuteAsync(null);
        }

        /// <summary>
        /// 修改自动组包
        /// </summary>
        public IAsyncRelayCommand UpdateAutoPack => p_UpdateAutoPack ??= new AsyncRelayCommand(UpdateAutoPackAsync);
        private IAsyncRelayCommand? p_UpdateAutoPack;
        private async Task UpdateAutoPackAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.UpdateAutoPack.ExecuteAsync(null);
        }

        /// <summary>
        /// 移除自动组包
        /// </summary>
        public IAsyncRelayCommand RemoveAutoPack => p_RemoveAutoPack ??= new AsyncRelayCommand(RemoveAutoPackAsync);
        private IAsyncRelayCommand? p_RemoveAutoPack;
        private async Task RemoveAutoPackAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.RemoveAutoPack.ExecuteAsync(null);
        }


        /// <summary>
        /// 设置 WEBapi
        /// </summary>
        public IAsyncRelayCommand SettingsWebApi => p_SettingsWebApi ??= new AsyncRelayCommand(SettingsWebApiAsync);
        private IAsyncRelayCommand? p_SettingsWebApi;
        private async Task SettingsWebApiAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.SettingsWebApi.ExecuteAsync(null);
        }

        /// <summary>
        /// 修改 WEBapi
        /// </summary>
        public IAsyncRelayCommand UpdateWebApi => p_UpdateWebApi ??= new AsyncRelayCommand(UpdateWebApiAsync);
        private IAsyncRelayCommand? p_UpdateWebApi;
        private async Task UpdateWebApiAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.UpdateWebApi.ExecuteAsync(null);
        }

        /// <summary>
        /// 删除 WEBapi
        /// </summary>
        public IAsyncRelayCommand RemoveWebApi => p_RemoveWebApi ??= new AsyncRelayCommand(RemoveWebApiAsync);
        private IAsyncRelayCommand? p_RemoveWebApi;
        private async Task RemoveWebApiAsync()
        {
            if (ProjectNodeSelectedItem?.DaqDetails is not { } config)
                return;

            PluginSettingsModel pluginSettings = GlobalConfigModel.pluginSettings;
            pluginSettings.PluginConfigSelectedItem = config;
            await pluginSettings.RemoveWebApi.ExecuteAsync(null);
        }


        #endregion

        #region 界面事件
        /// <summary>
        /// 内容菜单打开触发
        /// </summary>
        public IAsyncRelayCommand TreeView_ContextMenuOpening => treeView_ContextMenuOpening ??= new AsyncRelayCommand<ContextMenuEventArgs>(TreeView_ContextMenuOpeningAsync);
        private IAsyncRelayCommand? treeView_ContextMenuOpening;
        private Task TreeView_ContextMenuOpeningAsync(ContextMenuEventArgs? e)
        {
            // 右键可能命中文本或图标，菜单必须以所属树的选中项为准。
            if (e?.OriginalSource is DependencyObject source &&
                ContextMenuHandler.FindAncestor<TreeView>(source) is { SelectedItem: null })
                e.Handled = true;
            return Task.CompletedTask;
        }

        /// <summary>
        /// 鼠标右键点击触发
        /// </summary>
        public IAsyncRelayCommand TreeView_PreviewMouseRightButtonDown => treeView_PreviewMouseRightButtonDown ??= new AsyncRelayCommand<MouseButtonEventArgs>(TreeView_PreviewMouseRightButtonDownAsync);
        private IAsyncRelayCommand? treeView_PreviewMouseRightButtonDown;
        private async Task TreeView_PreviewMouseRightButtonDownAsync(MouseButtonEventArgs? e)
        {
            if (e?.OriginalSource is not DependencyObject source)
                return;

            if (ContextMenuHandler.FindAncestor<TreeViewItem>(source) is { } treeItem)
            {
                IProjectTreeViewModel? model = treeItem.DataContext.GetSource<IProjectTreeViewModel>();
                ProjectNodeSelectedItem = model;
                if (ProjectNodeSelectedItem is not null)
                    await ProjectNodeSelectedItem.SetAsync(ProjectNode);
                treeItem.Focus();
                e.Handled = true;
            }
            else
            {
                ProjectNode.EnsureSingleSelection();
                ProjectNodeSelectedItem = null;
                e.Handled = true; // 阻止默认右键
            }
        }

        /// <summary>
        /// 选中触发
        /// </summary>
        public IAsyncRelayCommand TreeView_SelectedItemChanged => treeView_SelectedItemChanged ??= new AsyncRelayCommand<RoutedPropertyChangedEventArgs<object>>(TreeView_SelectedItemChangedAsync);
        private IAsyncRelayCommand? treeView_SelectedItemChanged;
        private async Task TreeView_SelectedItemChangedAsync(RoutedPropertyChangedEventArgs<object>? e)
        {
            if (e?.NewValue is not IProjectTreeViewModel model)
                return;
            await model.SetAsync(ProjectNode);
            if (model?.NodeType == ProjectNodeType.Device)
            {
                await AddSelectDeviceNodeAsync(model);
            }
        }



        /// <summary>
        /// 文本触发
        /// </summary>
        public IAsyncRelayCommand AutoSuggestBox_TextChanged => autoSuggestBox_TextChanged ??= new AsyncRelayCommand<object>(AutoSuggestBox_TextChangedAsync);
        private IAsyncRelayCommand? autoSuggestBox_TextChanged;
        private Task AutoSuggestBox_TextChangedAsync(object? sender)
        {
            SelectItems = ProjectNode.GetAllNames();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 查询内容触发
        /// </summary>
        public IAsyncRelayCommand AutoSuggestBox_QuerySubmitted => autoSuggestBox_QuerySubmitted ??= new AsyncRelayCommand<object>(AutoSuggestBox_QuerySubmittedAsync);
        private IAsyncRelayCommand? autoSuggestBox_QuerySubmitted;
        private async Task AutoSuggestBox_QuerySubmittedAsync(object? sender)
        {
            await QueryProjectAsync();
        }

        /// <summary>
        /// 查询触发
        /// </summary>
        public IAsyncRelayCommand AutoSuggestBox_SuggestionChosen => autoSuggestBox_SuggestionChosen ??= new AsyncRelayCommand<object>(AutoSuggestBox_SuggestionChosenAsync);
        private IAsyncRelayCommand? autoSuggestBox_SuggestionChosen;
        private async Task AutoSuggestBox_SuggestionChosenAsync(object? sender)
        {
            if (sender is not Wpf.Ui.Controls.AutoSuggestBoxSuggestionChosenEventArgs { SelectedItem: string text })
                return;

            QueryContent = text;
            await QueryProjectAsync();
        }

        /// <summary>
        /// 关闭 tab 项
        /// </summary>
        public IAsyncRelayCommand CloseTabCommand => closeTabCommand ??= new AsyncRelayCommand<ProjectDetailsTabControlModel>(CloseTabCommandAsync);
        private IAsyncRelayCommand? closeTabCommand;
        private Task CloseTabCommandAsync(ProjectDetailsTabControlModel? tab)
        {
            if (tab != null)
            {
                DetailsNode.Remove(tab);
                if (DetailsNode.Count == 0)
                {
                    TabControlVisibility = Visibility.Collapsed;
                }
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// tab 项被选中触发
        /// </summary>
        public IAsyncRelayCommand TabControl_SelectionChanged => tabControl_SelectionChanged ??= new AsyncRelayCommand<SelectionChangedEventArgs>(TabControl_SelectionChangedAsync);
        private IAsyncRelayCommand? tabControl_SelectionChanged;
        private Task TabControl_SelectionChangedAsync(SelectionChangedEventArgs? e)
        {
            if (e?.OriginalSource is not TabControl tabControl)
                return Task.CompletedTask;
            if (tabControl.SelectedItem is not ProjectDetailsTabControlModel selectedItem)
                return Task.CompletedTask;
            var select = ProjectNode.FindByDaqGuid(selectedItem.Project.DaqDetails);
            if (select is null)
                return Task.CompletedTask;
            ProjectNode.EnsureSingleSelection(select);
            return Task.CompletedTask;
        }


        #endregion

        #region 方法
        /// <summary>
        /// 初始化
        /// </summary>
        /// <returns></returns>
        private async Task InitAsync()
        {
            ProjectNode = GlobalConfigModel.ProjectDict;

            ProjectNodeSelectedItem = ProjectHandlerCore.GetFirstSelectItem(ProjectNode);
            if (ProjectNodeSelectedItem?.NodeType == ProjectNodeType.Device)
                await AddSelectDeviceNodeAsync(ProjectNodeSelectedItem).ConfigureAwait(false);
        }
        /// <summary>
        /// 移除设备节点
        /// </summary>
        /// <param name="model">模型</param>
        private void RemoveSelectDeviceNode(IProjectTreeViewModel model)
        {
            var tab = DetailsNode.FirstOrDefault(item => ReferenceEquals(item.Project, model));
            if (tab is not null) DetailsNode.Remove(tab);
            if (model.Children.Count > 0)
            {
                foreach (var item in model.Children)
                {
                    RemoveSelectDeviceNode(item);
                }
            }
            if (DetailsNode.Count == 0)
            {
                TabControlVisibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 添加并选中设备节点
        /// </summary>
        /// <param name="project">需要打开的设备节点。</param>
        public Task AddSelectDeviceNodeAsync(IProjectTreeViewModel project)
        {
            var tab = DetailsNode.FirstOrDefault(item => ReferenceEquals(item.Project, project));
            if (tab is null)
            {
                tab = new ProjectDetailsTabControlModel(project, ProjectNode.CreateDetails(project).view);
                DetailsNode.Add(tab);
            }
            DetailsNodeSelectedItem = tab;
            TabControlVisibility = Visibility.Visible;
            return Task.CompletedTask;
        }

        /// <summary>
        /// 查询内容
        /// </summary>
        /// <returns></returns>
        private async Task QueryProjectAsync()
        {
            if (!QueryContent.IsNullOrWhiteSpace())
            {
                IProjectTreeViewModel? project = ProjectNode.FindByName(QueryContent);
                if (project is not null)
                {
                    await project.SetAsync(ProjectNode);
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("未检索到对应项"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }
        #endregion
    }
}
