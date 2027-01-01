using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Iot.Daq.tray;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 项目详情视图模型，管理单个项目节点的地址和传输设备树形结构，支持添加/删除地址、添加/移除 MQ 设备等操作。
    /// </summary>
    public partial class ProjectDetailsModel : BindNotify
    {
        #region 属性
        /// <summary>
        /// 父节点的对象<br/>
        /// 用于操作完成赋值
        /// </summary>

        private IProjectTreeViewModel? ProjectTree;

        /// <summary>
        /// 父类的集合对象
        /// </summary>
        private ObservableCollection<IProjectTreeViewModel> BossProjectTree = [];


        /// <summary>
        /// 节点集合
        /// </summary>
        public ObservableCollection<IProjectDetailsTreeViewModel> DetailsNode
        {
            get => detailsNode;
            set => SetProperty(ref detailsNode, value);
        }
        private ObservableCollection<IProjectDetailsTreeViewModel> detailsNode = new ObservableCollection<IProjectDetailsTreeViewModel>();

        /// <summary>
        /// 选中的节点<br/>
        /// 注意：选中变化只更新选中状态，不触发全树保存——<br/>
        /// 601 节点树在滚动/切换选中时频繁触发 SetAsync（全树序列化+遍历）会严重卡顿，<br/>
        /// 配置保存在增删节点操作里统一执行。
        /// </summary>
        public IProjectDetailsTreeViewModel? DetailsNodeSelectedItem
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
        /// 添加地址
        /// </summary>
        public IAsyncRelayCommand AddAddress => addAddress ??= new AsyncRelayCommand(AddAddressAsync);
        private IAsyncRelayCommand? addAddress;
        private async Task AddAddressAsync()
        {
            await GlobalConfigModel.addressModel.QueryAddressAsync();
            GlobalConfigModel.addressModel.SetSelectItem();
            if ((await DialogHost.Show(GlobalConfigModel.address, GlobalConfigModel.DialogHostTag_ClickClose))?.ToBool() == true)
            {
                var added = new List<IProjectDetailsTreeViewModel>();
                var existingAddresses = new HashSet<string>(DetailsNode.Select(c => c.AddressDetails.Address));
                var existingNames = new HashSet<string>(DetailsNode.Select(c => c.AddressDetails.AnotherName));
                foreach (var item in GlobalConfigModel.addressModel.GetSelectItem())
                {
                    // 对话框打开后配置可能更新，统一使用地址库中的最新对象校验并建立绑定。
                    if (item.Guid.GetAddress() is { } address && !existingAddresses.Contains(address.Address) && !existingNames.Contains(address.AnotherName))
                    {
                        var node = new ProjectDetailsTreeViewModel(address);
                        added.Add(node);
                        DetailsNode.Add(node);
                        existingAddresses.Add(address.Address);
                        existingNames.Add(address.AnotherName);
                    }
                }
                if (added.Count > 0)
                    await SaveDetailsAsync(() =>
                    {
                        // 保存等待期间集合顺序可能改变，仅按对象身份撤销本批新增的点位。
                        var removed = added.ToHashSet(ReferenceEqualityComparer.Instance);
                        for (int i = DetailsNode.Count - 1; i >= 0; i--)
                            if (removed.Contains(DetailsNode[i])) DetailsNode.RemoveAt(i);
                    });
            }
        }

        /// <summary>
        /// 为所有地址添加设备
        /// </summary>
        public IAsyncRelayCommand AllAddressAddDevice => allAddressAddDevice ??= new AsyncRelayCommand(AllAddressAddDeviceAsync);
        private IAsyncRelayCommand? allAddressAddDevice;
        private async Task AllAddressAddDeviceAsync()
        {
            GlobalConfigModel.deviceModel.SetValue(PluginType.Mq);
            if ((await DialogHost.Show(GlobalConfigModel.device, GlobalConfigModel.DialogHostTag_ClickClose))?.ToBool() == true)
            {
                if (GlobalConfigModel.deviceModel.GetValue() is not { } plugin)
                    return;

                var added = new List<(IProjectDetailsTreeViewModel Parent, IProjectDetailsTreeViewModel Child)>();
                foreach (var node in DetailsNode)
                {
                    // 先查重再创建节点，批量添加时避免为已有绑定重复分配对象。
                    if (node.Children.Any(child => child.MqDetails.SN == plugin.SN))
                        continue;
                    var child = new ProjectDetailsTreeViewModel(plugin);
                    node.Children.Add(child);
                    added.Add((node, child));
                    node.UpdateSpecialData();
                }
                if (added.Count == 0) return;
                DetailsNodeSelectedItem = added[^1].Parent;
                await DetailsNodeSelectedItem.SetAsync(DetailsNode);
                await SaveDetailsAsync(() =>
                {
                    foreach (var (parent, child) in added)
                    {
                        parent.Children.Remove(child);
                        parent.UpdateSpecialData();
                    }
                });
            }
        }

        /// <summary>
        /// 添加设备
        /// </summary>
        public IAsyncRelayCommand AddDevice => addDevice ??= new AsyncRelayCommand(AddDeviceAsync);
        private IAsyncRelayCommand? addDevice;
        private async Task AddDeviceAsync()
        {
            if (DetailsNodeSelectedItem is not { AddressDetails: not null } node)
                return;

            GlobalConfigModel.deviceModel.SetValue(PluginType.Mq);
            if ((await DialogHost.Show(GlobalConfigModel.device, GlobalConfigModel.DialogHostTag_ClickClose))?.ToBool() == true)
            {

                if (GlobalConfigModel.deviceModel.GetValue() is not { } plugin)
                    return;

                if (!DetailsNode.Contains(node))
                    return;

                if (!node.Children.Any(child => child.MqDetails.SN == plugin.SN))
                {
                    var item = new ProjectDetailsTreeViewModel(plugin);
                    node.Children.Add(item);
                    node.UpdateSpecialData();
                    DetailsNodeSelectedItem = item;
                    await item.SetAsync(DetailsNode);
                    await SaveDetailsAsync(() =>
                    {
                        node.Children.Remove(item);
                        node.UpdateSpecialData();
                    });
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("此设备已添加！"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// 展开所有项目
        /// </summary>
        public IAsyncRelayCommand ExpandAllProject => expandAllProject ??= new AsyncRelayCommand(ExpandAllProjectAsync);
        private IAsyncRelayCommand? expandAllProject;
        private Task ExpandAllProjectAsync()
        {
            DetailsNode.IsExpandedAll(true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 折叠所有项目
        /// </summary>
        public IAsyncRelayCommand CollapseAllProject => collapseAllProject ??= new AsyncRelayCommand(CollapseAllProjectAsync);
        private IAsyncRelayCommand? collapseAllProject;
        private Task CollapseAllProjectAsync()
        {
            DetailsNode.IsExpandedAll(false);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 展开选中项目的所有子项目
        /// </summary>
        public IAsyncRelayCommand ExpandProject => expandProject ??= new AsyncRelayCommand(ExpandProjectAsync);
        private IAsyncRelayCommand? expandProject;
        private Task ExpandProjectAsync()
        {
            DetailsNodeSelectedItem?.SetExpandedRecursive(true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 折叠选中项目的所有子项目
        /// </summary>
        public IAsyncRelayCommand CollapseProject => collapseProject ??= new AsyncRelayCommand(CollapseProjectAsync);
        private IAsyncRelayCommand? collapseProject;
        private Task CollapseProjectAsync()
        {
            DetailsNodeSelectedItem?.SetExpandedRecursive(false);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 移除
        /// </summary>
        public IAsyncRelayCommand Remove => remove ??= new AsyncRelayCommand(RemoveAsync);
        private IAsyncRelayCommand? remove;
        private async Task RemoveAsync()
        {
            if (DetailsNodeSelectedItem is { } target)
            {
                if (await Windows.Controls.message.MessageBox.Show(App.Translate("确定移除选中的项吗？"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question))
                {
                    var parent = target.Parent;
                    var siblings = parent?.Children ?? DetailsNode;
                    int index = siblings.IndexOf(target);
                    if (index < 0 || !DetailsNode.RemoveNode(target)) return;
                    if (ReferenceEquals(DetailsNodeSelectedItem, target)) DetailsNodeSelectedItem = null;
                    if (!await SaveDetailsAsync(() =>
                    {
                        siblings.Insert(Math.Min(index, siblings.Count), target);
                        parent?.UpdateSpecialData();
                    })) return;
                    await Windows.Controls.message.MessageBox.Show(App.Translate("移除成功"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }


        /// <summary>
        /// 移除所有
        /// </summary>
        public IAsyncRelayCommand RemoveAll => removeAll ??= new AsyncRelayCommand(RemoveAllAsync);
        private IAsyncRelayCommand? removeAll;
        private async Task RemoveAllAsync()
        {
            if (DetailsNodeSelectedItem != null)
            {
                if (await Windows.Controls.message.MessageBox.Show(App.Translate("确定移除所有项吗？"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question))
                {
                    var removed = DetailsNode.ToArray();
                    DetailsNode.Clear();
                    DetailsNodeSelectedItem = null;
                    if (!await SaveDetailsAsync(() =>
                    {
                        for (int i = 0; i < removed.Length; i++) DetailsNode.Insert(i, removed[i]);
                    })) return;
                    await Windows.Controls.message.MessageBox.Show(App.Translate("移除成功"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }

        /// <summary>
        /// 读取
        /// </summary>
        public IAsyncRelayCommand Read => read ??= new AsyncRelayCommand(ReadAsync);
        private IAsyncRelayCommand? read;
        public async Task ReadAsync()
        {
            // 读取期间用户仍可切换行。转发必须沿用发起读取的地址及其绑定的设备。
            if (DetailsNodeSelectedItem is not { AddressDetails: { } address } node || ProjectTree?.DaqDetails is not { } daq)
                return;

            var targets = node.Children.ToArray();
            OperateResult result = await address.TestReadAddressAsync(daq);
            if (!ReferenceEquals(node.AddressDetails, address) || !ReferenceEquals(ProjectTree.DaqDetails, daq) || !DetailsNode.Contains(node))
                return;

            if (result.GetDetails(out string? msg, out ConcurrentDictionary<string, AddressValue>? data)
                && data is not null && data.TryGetValue(address.Address, out var value))
            {
                if (value.Quality == QualityType.Normal)
                {
                    if (targets.Length > 0)
                    {
                        StringBuilder error_strs = new StringBuilder();
                        string deviceSnPrefix = MqHandler.CreateDeviceSnPrefix(ProjectTree.GetHierarchyNames());
                        if (ProjectHandlerCore.GetDuplicateDevicePaths(BossProjectTree.GetAllDeviceNodes()).Contains(deviceSnPrefix))
                        {
                            await Windows.Controls.message.MessageBox.Show(string.Format(
                                App.Translate("设备路径重复，已暂停此设备的 MQ 和 OPC UA 转发：{0}"),
                                ProjectTree.GetHierarchyPath()), App.Translate("结果"));
                            return;
                        }
                        foreach (var item in targets)
                        {
                            // 等待上一台设备发送期间绑定可能被移除，停止已失效的转发。
                            if (!node.Children.Contains(item) || !ReferenceEquals(node.AddressDetails, address) || !ReferenceEquals(ProjectTree.DaqDetails, daq))
                                return;

                            string desName = $"{item.Name}{item.SpecialData}";  //详细名称
                            PluginConfigModel mq = item.MqDetails;
                            result = await address.TestTransmitDataAsync(mq, value, deviceSnPrefix);
                            if (!result.GetDetails(out msg))
                            {
                                // 后续成功不能清空此前失败；仅出现第一个失败时添加提示头。
                                if (error_strs.Length == 0) error_strs.AppendLine(App.Translate("存在传输失败数据如下"));
                                error_strs.AppendLine();
                                error_strs.AppendLine($"{desName} - {App.Translate("传输失败")}");
                                error_strs.AppendLine(msg);
                            }
                        }
                        if (error_strs.Length > 1)
                        {
                            await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取成功")}\r\n{value.AddressName}\r\n{value.ResultValue}\r\n\r\n{error_strs}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }
                        else
                        {
                            await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取成功")}\r\n{value.AddressName}\r\n{value.ResultValue}\r\n\r\n{App.Translate("传输成功")}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }
                    }
                    else
                    {
                        await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取成功")}\r\n{value.AddressName}\r\n{value.ResultValue}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                    }
                }
                else
                {
                    msg = value.Message;
                    await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取失败")}:{msg}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
            else
            {
                await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取失败")}:{msg}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 写入
        /// </summary>
        public IAsyncRelayCommand Write => write ??= new AsyncRelayCommand(WriteAsync);
        private IAsyncRelayCommand? write;
        public async Task WriteAsync()
        {
            // 写入目标与打开参数窗口时的地址保持一致。
            if (DetailsNodeSelectedItem is not { AddressDetails: { } address } node || ProjectTree?.DaqDetails is not { } daq)
                return;

            GlobalConfigModel.param.SetBasics(new WriteModel { AddressDataType = address.Type, EncodingType = address.EncodingType });
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not WriteModel write)
                    return;

                if (!ReferenceEquals(node.AddressDetails, address) || !ReferenceEquals(ProjectTree.DaqDetails, daq) || !DetailsNode.Contains(node))
                    return;

                OperateResult result = await address.TestWriteAddressAsync(daq, write);
                await Windows.Controls.message.MessageBox.Show($"{App.Translate("写入")}{(result.Status ? App.Translate("成功") : App.Translate("失败") + $":{result.Message}")}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, result.Status ? Windows.Controls.@enum.MessageBoxImage.Information : Windows.Controls.@enum.MessageBoxImage.Error);
            }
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
        private Task TreeView_PreviewMouseRightButtonDownAsync(MouseButtonEventArgs? e)
        {
            if (e?.OriginalSource is not DependencyObject source)
                return Task.CompletedTask;

            if (ContextMenuHandler.FindAncestor<TreeViewItem>(source) is { } treeItem)
            {
                IProjectDetailsTreeViewModel? model = treeItem.DataContext.GetSource<IProjectDetailsTreeViewModel>();
                DetailsNodeSelectedItem = model;
                if (DetailsNodeSelectedItem != null)
                {
                    DetailsNode.EnsureSingleSelection(DetailsNodeSelectedItem);
                    DetailsNodeSelectedItem.ExpandParents();
                }
                if (MenuFocus.CanRestore(treeItem)) treeItem.Focus();
                e.Handled = true;
            }
            else
            {
                DetailsNode.EnsureSingleSelection();
                DetailsNodeSelectedItem = null;
                e.Handled = true; // 阻止默认右键
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 选中触发
        /// </summary>
        public IAsyncRelayCommand TreeView_SelectedItemChanged => treeView_SelectedItemChanged ??= new AsyncRelayCommand<RoutedPropertyChangedEventArgs<object>>(TreeView_SelectedItemChangedAsync);
        private IAsyncRelayCommand? treeView_SelectedItemChanged;
        private Task TreeView_SelectedItemChangedAsync(RoutedPropertyChangedEventArgs<object>? e)
        {
            // 命令目标必须跟随键盘、鼠标与程序定位；回收容器时旧节点不一定能收到取消选中通知。
            var previous = DetailsNodeSelectedItem;
            DetailsNodeSelectedItem = e?.NewValue as IProjectDetailsTreeViewModel;
            if (previous is not null && !ReferenceEquals(previous, DetailsNodeSelectedItem)) previous.IsSelected = false;
            if (DetailsNodeSelectedItem is not { } model) return Task.CompletedTask;
            // 只更新当前选中节点，避免对 601 节点整棵树递归遍历（滚动/切换选中时严重卡顿）
            model.IsSelected = true;
            model.UpdateSpecialData();
            model.ExpandParents();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 文本触发
        /// </summary>
        public IAsyncRelayCommand AutoSuggestBox_TextChanged => autoSuggestBox_TextChanged ??= new AsyncRelayCommand<object>(AutoSuggestBox_TextChangedAsync);
        private IAsyncRelayCommand? autoSuggestBox_TextChanged;
        private Task AutoSuggestBox_TextChangedAsync(object? sender)
        {
            SelectItems = DetailsNode.GetAllNames(false);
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
        #endregion

        #region 方法
        /// <summary>
        /// 查询内容
        /// </summary>
        /// <returns></returns>
        private async Task QueryProjectAsync()
        {
            if (!QueryContent.IsNullOrWhiteSpace())
            {
                if (DetailsNode.FindByName(QueryContent) is { } project)
                {
                    DetailsNodeSelectedItem = project;
                    await project.SetAsync(DetailsNode);
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("未检索到对应项"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>更新设备点位数，保存当前详情树，并等待控制台应用新的采集与转发关系。</summary>
        /// <param name="rollback">仅撤销本次增删，避免重建已绑定的项目、点位和转发设备。</param>
        /// <returns>保存成功并刷新运行设备时返回 true。</returns>
        private async Task<bool> SaveDetailsAsync(Action rollback)
        {
            if (ProjectTree?.DaqDetails == null || !ReferenceEquals(BossProjectTree.FindByDaqGuid(ProjectTree.DaqDetails), ProjectTree))
            {
                rollback();
                return false;
            }

            // 直接保存所属项目，不能借用选中命令，否则会把其他标签上正在操作的设备切回本页。
            ProjectTree.UpdateSpecialData();
            if (!await ProjectHandler.SaveChangeAsync(BossProjectTree, () =>
            {
                rollback();
                DetailsNode.InitChildrenParent();
                DetailsNodeSelectedItem = ProjectHandlerCore.GetFirstSelectItem(DetailsNode);
                ProjectTree.UpdateSpecialData();
            })) return false;
            await GlobalConfigModel.RefreshAsync();
            return true;
        }

        /// <summary>
        /// 设置参数
        /// </summary>
        /// <param name="bossProject">父类的设备集合</param>
        /// <param name="project">项目</param>
        public void SetValue(IProjectTreeViewModel project, ObservableCollection<IProjectTreeViewModel> bossProject)
        {
            this.BossProjectTree = bossProject;
            this.ProjectTree = project;
            // 项目树和已打开的详情页共用同一个集合，添加、移除和导入均可立即反映到页面。
            DetailsNode = project.Details;
            DetailsNode.InitChildrenParent();
            DetailsNodeSelectedItem = ProjectHandlerCore.GetFirstSelectItem(DetailsNode);
        }
        #endregion

    }
}
