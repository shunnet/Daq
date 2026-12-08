using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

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

        private IProjectTreeViewModel ProjectTree;

        /// <summary>
        /// 父类的集合对象
        /// </summary>
        private ObservableCollection<IProjectTreeViewModel> BossProjectTree;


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

        ///// <summary>
        ///// 总数量
        ///// </summary>
        //public int Total
        //{
        //    get => GetProperty(() => Total);
        //    set => SetProperty(() => Total, value);
        //}

        ///// <summary>
        ///// 每页的页数
        ///// </summary>
        //public int PageSize
        //{
        //    get => pageSize;
        //    set => SetProperty(ref pageSize, value);
        //}
        //private int pageSize = 200;

        ///// <summary>
        ///// 页索引
        ///// </summary>
        //public int PageIndex
        //{
        //    get => pageIndex;
        //    set => SetProperty(ref pageIndex, value);
        //}
        //private int pageIndex = 1;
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
            if ((await DialogHost.Show(GlobalConfigModel.address, GlobalConfigModel.DialogHostTag_ClickClose)).ToBool())
            {
                var existingAddresses = new HashSet<string>(DetailsNode.Select(c => c.AddressDetails.Address));
                var existingNames = new HashSet<string>(DetailsNode.Select(c => c.AddressDetails.AnotherName));
                foreach (var item in GlobalConfigModel.addressModel.GetSelectItem())
                {
                    if (!existingAddresses.Contains(item.Address) && !existingNames.Contains(item.AnotherName))
                    {
                        DetailsNode.Add(new ProjectDetailsTreeViewModel(item.Guid.GetAddress()));
                        existingAddresses.Add(item.Address);
                        existingNames.Add(item.AnotherName);
                    }
                }
                ProjectTree.Details = DetailsNode;  //给父级赋值
                await ProjectTree.SetAsync(BossProjectTree);  //父级保存（必须等待，避免与后续刷新并发叠加内存）
                await GlobalConfigModel.RefreshAsync();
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
            if ((await DialogHost.Show(GlobalConfigModel.device, GlobalConfigModel.DialogHostTag_ClickClose)).ToBool())
            {
                PluginConfigModel plugin = GlobalConfigModel.deviceModel.GetValue().Guid.GetPlugin();
                foreach (var items in DetailsNode)
                {
                    IProjectDetailsTreeViewModel item = new ProjectDetailsTreeViewModel(plugin);
                    if (!items?.Children.Any(c => c.MqDetails.SN == item.MqDetails.SN) ?? true)
                    {
                        items?.Children.Add(item);
                    }
                }
                if (DetailsNode.Count > 0)
                {
                    DetailsNode.EnsureSingleSelection();
                    await DetailsNode[DetailsNode.Count - 1].SetAsync(DetailsNode);
                }
                ProjectTree.Details = DetailsNode;  //给父级赋值
                await ProjectTree.SetAsync(BossProjectTree);  //父级保存（必须等待，避免与后续刷新并发叠加内存）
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
            GlobalConfigModel.deviceModel.SetValue(PluginType.Mq);
            if ((await DialogHost.Show(GlobalConfigModel.device, GlobalConfigModel.DialogHostTag_ClickClose)).ToBool())
            {

                PluginConfigModel plugin = GlobalConfigModel.deviceModel.GetValue().Guid.GetPlugin();
                IProjectDetailsTreeViewModel item = new ProjectDetailsTreeViewModel(plugin);

                if (DetailsNodeSelectedItem?.Children.Any(c => c.MqDetails.SN == item.MqDetails.SN) == false)
                {
                    DetailsNodeSelectedItem?.Children.Add(item);  //选中的节点添加子集
                    DetailsNodeSelectedItem = item; //在把子集设置为选中的节点
                    if (DetailsNodeSelectedItem is not null)
                        await DetailsNodeSelectedItem.SetAsync(DetailsNode);

                    ProjectTree.Details = DetailsNode;  //给父级赋值
                    await ProjectTree.SetAsync(BossProjectTree);  //父级保存
                    await GlobalConfigModel.RefreshAsync();
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show("此设备已添加！".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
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
            if (DetailsNodeSelectedItem != null)
            {
                if (await Windows.Controls.message.MessageBox.Show("确定移除选中的项吗？".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question))
                {
                    //拷贝
                    IProjectDetailsTreeViewModel? Parent = DetailsNodeSelectedItem?.Parent;
                    //移除
                    DetailsNode.RemoveNode(DetailsNodeSelectedItem);
                    //更新特殊数据
                    Parent?.UpdateSpecialData();
                    // 清空选中项，防止绑定未更新
                    DetailsNodeSelectedItem = null;
                    //保存配置
                    ProjectTree.Details = DetailsNode;  //给父级赋值
                    await ProjectTree.SetAsync(BossProjectTree);  //父级保存
                    await GlobalConfigModel.RefreshAsync();
                    await Windows.Controls.message.MessageBox.Show("移除成功".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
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
                if (await Windows.Controls.message.MessageBox.Show("确定移除所有项吗？".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question))
                {
                    DetailsNode.Clear();
                    // 清空选中项，防止绑定未更新
                    DetailsNodeSelectedItem = null;
                    //保存配置
                    ProjectTree.Details = DetailsNode;  //给父级赋值
                    await ProjectTree.SetAsync(BossProjectTree);  //父级保存
                    await GlobalConfigModel.RefreshAsync();
                    await Windows.Controls.message.MessageBox.Show("移除成功".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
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
            IAddressModel address = DetailsNodeSelectedItem.AddressDetails;
            PluginConfigModel daq = ProjectTree.DaqDetails;
            OperateResult result = await address.TestReadAddressAsync(daq);
            if (result.GetDetails(out string? msg, out ConcurrentDictionary<string, AddressValue>? data)
                && data is not null && data.TryGetValue(address.Address, out var value))
            {
                if (value.Quality == QualityType.Normal)
                {
                    if (DetailsNodeSelectedItem.Children.Count > 0)
                    {
                        StringBuilder error_strs = new StringBuilder();
                        string deviceSnPrefix = MqHandler.CreateDeviceSnPrefix(ProjectTree.GetHierarchyNames());
                        if (ProjectHandlerCore.GetDuplicateDevicePaths(BossProjectTree.GetAllDeviceNodes()).Contains(deviceSnPrefix))
                        {
                            await Windows.Controls.message.MessageBox.Show(string.Format(
                                "设备路径重复，已暂停此设备的 MQ 和 OPC UA 转发：{0}".GetLanguageValue(App.LanguageOperate),
                                ProjectTree.GetHierarchyPath()), "结果".GetLanguageValue(App.LanguageOperate));
                            return;
                        }
                        foreach (var item in DetailsNodeSelectedItem.Children)
                        {
                            string desName = $"{item.Name}{item.SpecialData}";  //详细名称
                            PluginConfigModel mq = item.MqDetails;
                            result = await address.TestTransmitDataAsync(mq, value, deviceSnPrefix);
                            if (!result.GetDetails(out msg))
                            {
                                // 后续成功不能清空此前失败；仅出现第一个失败时添加提示头。
                                if (error_strs.Length == 0) error_strs.AppendLine("存在传输失败数据如下".GetLanguageValue(App.LanguageOperate));
                                error_strs.AppendLine();
                                error_strs.AppendLine($"{desName} - {"传输失败".GetLanguageValue(App.LanguageOperate)}");
                                error_strs.AppendLine(msg);
                            }
                        }
                        if (error_strs.Length > 1)
                        {
                            await Windows.Controls.message.MessageBox.Show($"{"读取成功".GetLanguageValue(App.LanguageOperate)}\r\n{value.AddressName}\r\n{value.ResultValue}\r\n\r\n{error_strs}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }
                        else
                        {
                            await Windows.Controls.message.MessageBox.Show($"{"读取成功".GetLanguageValue(App.LanguageOperate)}\r\n{value.AddressName}\r\n{value.ResultValue}\r\n\r\n{"传输成功".GetLanguageValue(App.LanguageOperate)}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }
                    }
                    else
                    {
                        await Windows.Controls.message.MessageBox.Show($"{"读取成功".GetLanguageValue(App.LanguageOperate)}\r\n{value.AddressName}\r\n{value.ResultValue}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                    }
                }
                else
                {
                    msg = value.Message;
                    await Windows.Controls.message.MessageBox.Show($"{"读取失败".GetLanguageValue(App.LanguageOperate)}:{msg}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
            else
            {
                await Windows.Controls.message.MessageBox.Show($"{"读取失败".GetLanguageValue(App.LanguageOperate)}:{msg}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 写入
        /// </summary>
        public IAsyncRelayCommand Write => write ??= new AsyncRelayCommand(WriteAsync);
        private IAsyncRelayCommand? write;
        public async Task WriteAsync()
        {
            GlobalConfigModel.param.SetBasics(new WriteModel() { AddressDataType = DetailsNodeSelectedItem.AddressDetails.Type, EncodingType = DetailsNodeSelectedItem.AddressDetails.EncodingType });
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag)).ToBool())
            {
                WriteModel write = GlobalConfigModel.param.GetBasics().GetSource<WriteModel>();
                IAddressModel address = DetailsNodeSelectedItem.AddressDetails;
                PluginConfigModel daq = ProjectTree.DaqDetails;
                OperateResult result = await address.TestWriteAddressAsync(daq, write);
                await Windows.Controls.message.MessageBox.Show($"{"写入".GetLanguageValue(App.LanguageOperate)}{(result.Status ? "成功".GetLanguageValue(App.LanguageOperate) : "失败".GetLanguageValue(App.LanguageOperate) + $":{result.Message}")}", "结果".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, result.Status ? Windows.Controls.@enum.MessageBoxImage.Information : Windows.Controls.@enum.MessageBoxImage.Error);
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
            if (e?.Source is not TreeView treeView)
                return Task.CompletedTask;

            // 最终裁决：
            // 只要当前不是”行右键”，就禁止弹出
            if (treeView.SelectedItem == null)
            {
                e.Handled = true;
            }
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

            System.Windows.DependencyObject dep = (System.Windows.DependencyObject)e.OriginalSource;

            while (dep != null && dep is not TreeViewItem)
                dep = VisualTreeHelper.GetParent(dep);

            if (dep is TreeViewItem treeItem)
            {
                if (treeItem != null)
                {
                    IProjectDetailsTreeViewModel? model = treeItem?.DataContext.GetSource<IProjectDetailsTreeViewModel>();
                    DetailsNodeSelectedItem = model;
                    if (DetailsNodeSelectedItem != null)
                    {
                        DetailsNode.EnsureSingleSelection(DetailsNodeSelectedItem);
                        DetailsNodeSelectedItem.ExpandParents();
                    }
                }
                treeItem?.Focus();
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
            if (e?.NewValue is not IProjectDetailsTreeViewModel model)
                return Task.CompletedTask;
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
            QueryContent = sender.GetSource<Wpf.Ui.Controls.AutoSuggestBoxSuggestionChosenEventArgs>().SelectedItem.ToString();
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
                ProjectDetailsTreeViewModel? project = DetailsNode.FindByName(QueryContent) as ProjectDetailsTreeViewModel;
                if (project is not null)
                {
                    await project.SetAsync(DetailsNode);
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show("未检索到对应项".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// 设置参数
        /// </summary>
        /// <param name="details">设备详情</param>
        /// <param name="bossProject">父类的设备集合</param>
        /// <param name="project">项目</param>
        public void SetValue(IProjectTreeViewModel project, ObservableCollection<IProjectTreeViewModel> bossProject)
        {
            this.BossProjectTree = bossProject;
            this.ProjectTree = project;
            if (project != null)
            {
                if (project.Details != null && project.Details.Count > 0)
                {
                    DetailsNode = new ObservableCollection<IProjectDetailsTreeViewModel>(project.Details);
                    DetailsNode.RebindGlobals();
                    DetailsNode.InitChildrenParent();
                }
            }
        }
        #endregion

    }
}
