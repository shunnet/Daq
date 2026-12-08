using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.@interface;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Iot.Daq.data;
using Snet.Model.data;
using Snet.Utility;
using Snet.Windows.Controls.message;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 地址设置视图模型，提供地址的增删改查、导入导出、分页浏览、全选反选等功能。
    /// </summary>
    public class AddressSettingsModel : BindNotify
    {
        /// <summary>重新进入缓存页面时按当前筛选刷新，并按 GUID 恢复仍在本页的选中行。</summary>
        internal void RefreshCurrentPage()
        {
            var selected = AddressConfig.Where(item => item.IsSelected).Select(item => item.Guid).ToHashSet();
            var current = AddressConfigSelectedItem?.Guid;
            LoadPage(PageIndex);
            foreach (var item in AddressConfig) item.IsSelected = selected.Contains(item.Guid);
            AddressConfigSelectedItem = AddressConfig.FirstOrDefault(item => item.Guid == current);
        }

        #region 属性
        /// <summary>
        /// 地址配置集合
        /// </summary>
        public ObservableCollection<IAddressModel> AddressConfig
        {
            get => addressConfig;
            set => SetProperty(ref addressConfig, value);
        }
        private ObservableCollection<IAddressModel> addressConfig = new ObservableCollection<IAddressModel>();

        /// <summary>
        /// 地址配置被选中的项
        /// </summary>
        public IAddressModel AddressConfigSelectedItem
        {
            get => GetProperty(() => AddressConfigSelectedItem);
            set => SetProperty(() => AddressConfigSelectedItem, value);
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
        /// 是否表格中显示的全部项选中
        /// </summary>
        public bool IsAllItems1Selected
        {
            get => GetProperty(() => IsAllItems1Selected);
            set => SetProperty(() => IsAllItems1Selected, value);
        }

        /// <summary>
        /// 总数量
        /// </summary>
        public int Total
        {
            get => GetProperty(() => Total);
            set => SetProperty(() => Total, value);
        }

        /// <summary>
        /// 每页的页数
        /// </summary>
        public int PageSize
        {
            get => pageSize;
            set => SetProperty(ref pageSize, value);
        }
        private int pageSize = 200;

        /// <summary>
        /// 页索引
        /// </summary>
        public int PageIndex
        {
            get => pageIndex;
            set => SetProperty(ref pageIndex, value);
        }
        private int pageIndex = 1;

        #endregion

        #region 命令
        /// <summary>
        /// 处理
        /// </summary>
        public IAsyncRelayCommand Handler => p_handler ??= new AsyncRelayCommand(HandlerAsync);
        private IAsyncRelayCommand? p_handler;
        private async Task HandlerAsync()
        {
            GlobalConfigModel.handlerModel.HandlerItemsSource?.Clear();
            GlobalConfigModel.handlerModel.HandlerConfigSelectedItem = null;
            GlobalConfigModel.handlerModel.HandlerItemsSource?.Add(new());
            await DialogHost.Show(GlobalConfigModel.handler, GlobalConfigModel.DialogHostTag);
        }

        /// <summary>
        /// 查询地址
        /// </summary>
        public IAsyncRelayCommand QueryAddress => queryAddress ??= new AsyncRelayCommand(QueryAddressAsync);
        private IAsyncRelayCommand? queryAddress;
        /// <summary>重置到筛选结果第一页；没有匹配项时清空旧列表，避免继续显示上一次查询的数据。</summary>
        private async Task QueryAddressAsync()
        {
            await PageIndexChangedExecuteAsync(1);
            if (Total == 0 && !string.IsNullOrWhiteSpace(QueryContent))
                await MessageBox.Show("未查询到对应内容".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate),
                    Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Asterisk);
        }

        /// <summary>
        /// 添加地址
        /// </summary>
        public IAsyncRelayCommand AddAddress => addAddress ??= new AsyncRelayCommand(AddAddressAsync);
        private IAsyncRelayCommand? addAddress;
        private async Task AddAddressAsync()
        {
            GlobalConfigModel.param.SetBasics(new Snet.Iot.Daq.data.AddressModel());
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag)).ToBool())
            {
                Snet.Iot.Daq.data.AddressModel param = GlobalConfigModel.param.GetBasics().GetSource<Snet.Iot.Daq.data.AddressModel>();
                try
                {
                    if (param.Address.IsNullOrWhiteSpace())
                    {
                        await MessageBox.Show("地址不能为空".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        return;
                    }

                    if (param.AnotherName.IsNullOrWhiteSpace())
                    {
                        await MessageBox.Show("地址别名不能为空".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        return;
                    }

                    if (param.Length == 0)
                    {
                        await MessageBox.Show("地址长度必须大于零".GetLanguageValue(App.LanguageOperate) ?? "地址长度必须大于零",
                            "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        return;
                    }

                    BatchInsertResult result = handler.AddressHandler.InsertUnique(GlobalConfigModel.sqliteOperate, [param], x => x.AnotherName, x => x.Address, x => x.Guid);
                    if (result.Success == 1)
                    {
                        await PageIndexChangedExecuteAsync(PageIndex);
                        // 批量插入门面已同步全局集合，不重复广播配置刷新。
                    }
                    else
                    {
                        await MessageBox.Show("添加失败，地址或别名重复！".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    }
                }
                catch (Exception ex)
                {
                    await MessageBox.Show(ex.Message, "异常".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// 导入地址
        /// </summary>
        public IAsyncRelayCommand ImportAddress => importAddress ??= new AsyncRelayCommand(ImportAddressAsync);
        private IAsyncRelayCommand? importAddress;
        private async Task ImportAddressAsync()
        {
            try
            {
                string file = GlobalConfigModel.SelectFiles("json");
                if (!string.IsNullOrEmpty(file))
                {
                    //添加兼容流程，兼容源地址模型
                    // 与 Web 上传一致，先限制文件体积再读取，避免大文件阻塞或耗尽内存。
                    if (new FileInfo(file).Length > 10 * 1024 * 1024) throw new InvalidDataException("地址文件不能超过 10 MiB");
                    string addressInfoStr = await File.ReadAllTextAsync(file);
                    List<Snet.Iot.Daq.data.AddressModel>? models = null;
                    if (addressInfoStr.Contains("SN") && addressInfoStr.Contains("AddressName") && addressInfoStr.Contains("AddressDataType") && addressInfoStr.Contains("AddressType"))
                    {
                        bool status = await MessageBox.Show("你导入的是底层源数据格式，需要设置插件必要参数，确认后开始设置".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        if (status)
                        {
                            AddressSourceModel sourceModel = new AddressSourceModel();
                            GlobalConfigModel.param.SetBasics(sourceModel);
                            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag)).ToBool())
                            {
                                sourceModel = GlobalConfigModel.param.GetBasics().GetSource<AddressSourceModel>();
                            }
                            else
                            {
                                await MessageBox.Show("导入取消".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                                return;
                            }
                            //这是源数据
                            List<AddressDetails>? addresses = null;
                            if (addressInfoStr.Contains("AddressArray"))
                            {
                                Address? address = addressInfoStr.ToJsonEntity<Address>();
                                addresses = address?.AddressArray;
                            }
                            else
                            {
                                addresses = addressInfoStr.ToJsonEntity<List<AddressDetails>>();
                            }

                            models = addresses?.Select(a => new AddressModel
                            {
                                Guid = a.SN,
                                Address = a.AddressName,
                                Type = a.AddressDataType,
                                Length = a.Length,
                                EncodingType = a.EncodingType,
                                Describe = a.AddressDescribe,
                                AnotherName = a.AddressAnotherName ?? a.AddressName,
                                ExpandParam = a.AddressExtendParam?.ToString(),
                                Topic = sourceModel.Topic,
                                SimplifyValue = sourceModel.SimplifyValue,
                            }).ToList();
                        }
                    }
                    else
                    {
                        models = addressInfoStr.ToJsonEntity<List<Snet.Iot.Daq.data.AddressModel>>();
                    }
                    if (models == null)
                    {
                        await MessageBox.Show("导入失败".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                    }
                    else
                    {
                        BatchInsertResult result = handler.AddressHandler.InsertUnique(GlobalConfigModel.sqliteOperate, models, x => x.AnotherName, x => x.Address, x => x.Guid);
                        await PageIndexChangedExecuteAsync(1);
                        if (result.Failed > 0)
                        {
                            await MessageBox.Show($"{"存在".GetLanguageValue(App.LanguageOperate)}“{result.Failed}”{"个点位导入失败".GetLanguageValue(App.LanguageOperate)}", "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        }
                        else
                        {
                            await MessageBox.Show($"导入成功".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or Newtonsoft.Json.JsonException or SQLite.SQLiteException or ArgumentException)
            {
                await MessageBox.Show(ex.Message, "导入失败".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }


        /// <summary>
        /// 导出地址
        /// </summary>
        public IAsyncRelayCommand ExportAddress => exportAddress ??= new AsyncRelayCommand(ExportAddressAsync);
        private IAsyncRelayCommand? exportAddress;
        private async Task ExportAddressAsync()
        {
            if (AddressConfig.Count > 0)
            {
                string path = GlobalConfigModel.SelectFolder();
                if (!string.IsNullOrEmpty(path))
                {
                    //查询所有点位
                    List<AddressModel> models;
                    lock (GlobalConfigModel.DbLock) models = GlobalConfigModel.sqliteOperate.Table<AddressModel>().ToList();
                    FileHandler.StringToFile(Path.Combine(path, $"Address[{DateTime.Now.ToString("yyyyMMddHHmmss")}].json"), models.ToJson());
                    await MessageBox.Show(App.LanguageOperate.GetLanguageValue("导出成功"), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                }
            }
        }


        /// <summary>
        /// 全选地址
        /// </summary>
        public IAsyncRelayCommand AllSelectAddress => allSelectAddress ??= new AsyncRelayCommand(AllSelectAddressAsync);
        private IAsyncRelayCommand? allSelectAddress;
        private Task AllSelectAddressAsync()
        {
            foreach (var item in AddressConfig)
            {
                item.IsSelected = true;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 反选地址
        /// </summary>
        public IAsyncRelayCommand InverseAddress => inverseAddress ??= new AsyncRelayCommand(InverseAddressAsync);
        private IAsyncRelayCommand? inverseAddress;
        private Task InverseAddressAsync()
        {
            foreach (var item in AddressConfig)
            {
                item.IsSelected = !item.IsSelected;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 删除地址
        /// </summary>
        public IAsyncRelayCommand DeleteAddress => deleteAddress ??= new AsyncRelayCommand(DeleteAddressAsync);
        private IAsyncRelayCommand? deleteAddress;
        private async Task DeleteAddressAsync()
        {
            try
            {
                List<IAddressModel> models = AddressConfig.Where(x => x.IsSelected).ToList();
                if (models.Count > 0)
                {
                    StringBuilder builder = new StringBuilder();
                    foreach (var model in models)
                    {
                        if (UseCheck(model))
                        {
                            builder.AppendLine($"{model.Address} - {"地址配置在项目设置中有使用".GetLanguageValue(App.LanguageOperate)}");
                        }
                    }
                    if (builder.Length > 0)
                    {
                        await MessageBox.Show(builder.ToString(), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Warning);
                        return;
                    }


                    if ((await MessageBox.Show("确认删除选中的地址项吗？".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OKCancel, Windows.Controls.@enum.MessageBoxImage.Question)).ToBool())
                    {
                        // 对话框等待期间项目配置可能改变，确认后再次按当前结构检查。
                        if (models.Any(UseCheck))
                        {
                            await MessageBox.Show("地址配置在项目设置中有使用".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Warning);
                            return;
                        }
                        var deleted = AddressStore.Delete(GlobalConfigModel.sqliteOperate, GlobalConfigModel.DbLock,
                            models.Cast<AddressModel>());
                        foreach (var item in deleted) GlobalConfigModel.AddressDict.TryRemove(item.Guid, out _);
                        int failCount = models.Count - deleted.Count;
                        await GlobalConfigModel.RefreshAsync();
                        await PageIndexChangedExecuteAsync(1);
                        if (failCount > 0)
                        {
                            await MessageBox.Show($"{"存在".GetLanguageValue(App.LanguageOperate)}“{failCount}”{"个点位删除失败".GetLanguageValue(App.LanguageOperate)}", "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                        }
                        else
                        {
                            await MessageBox.Show($"删除成功".GetLanguageValue(App.LanguageOperate), "温馨提示".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);
                        }

                    }
                }

            }
            catch (SQLite.SQLiteException ex)
            {
                await MessageBox.Show(ex.Message, "异常".GetLanguageValue(App.LanguageOperate), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }
        #endregion

        #region 界面事件
        /// <summary>
        /// 内容菜单打开触发
        /// </summary>
        public IAsyncRelayCommand DataGrid_ContextMenuOpening => dataGrid_ContextMenuOpening ??= new AsyncRelayCommand<ContextMenuEventArgs>(DataGrid_ContextMenuOpeningAsync);
        private IAsyncRelayCommand? dataGrid_ContextMenuOpening;
        private Task DataGrid_ContextMenuOpeningAsync(ContextMenuEventArgs? e)
        {
            if (e?.Source is not DataGrid dataGrid)
                return Task.CompletedTask;

            // 最终裁决：
            // 只要当前不是“行右键”，就禁止弹出
            if (dataGrid.SelectedItem == null)
            {
                e.Handled = true;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 鼠标右键点击触发
        /// </summary>
        public IAsyncRelayCommand DataGrid_PreviewMouseRightButtonDown => dataGrid_PreviewMouseRightButtonDown ??= new AsyncRelayCommand<MouseButtonEventArgs>(DataGrid_PreviewMouseRightButtonDownAsync);
        private IAsyncRelayCommand? dataGrid_PreviewMouseRightButtonDown;
        private Task DataGrid_PreviewMouseRightButtonDownAsync(MouseButtonEventArgs? e)
        {
            if (e?.Source is not DataGrid dataGrid)
                return Task.CompletedTask;

            System.Windows.DependencyObject dep = (System.Windows.DependencyObject)e.OriginalSource;

            while (dep != null && dep is not DataGridRow)
                dep = VisualTreeHelper.GetParent(dep);

            if (dep is DataGridRow row)
            {
                // 右键在行上
                dataGrid.SelectedItem = row.Item;
                row.IsSelected = true;
                row.Focus();
            }
            else
            {
                // 右键空白：清空选择
                dataGrid.SelectedItem = null;
                e.Handled = true; // 阻止默认右键
            }
            return Task.CompletedTask;
        }



        /// <summary>
        /// 当前页
        /// </summary>
        public IAsyncRelayCommand PageIndexChanged => pageIndexChanged ??= new AsyncRelayCommand<int>(PageIndexChangedExecuteAsync);
        private IAsyncRelayCommand? pageIndexChanged;
        /// <summary>在共享连接锁内按当前关键词分页，只读取当前页，翻页后保持查询条件。</summary>
        private Task PageIndexChangedExecuteAsync(int index)
        {
            LoadPage(index);
            return Task.CompletedTask;
        }

        /// <summary>读取地址分页并同步行集合、总数和经边界校正后的页码。</summary>
        private void LoadPage(int index)
        {
            var page = Snet.Iot.Daq.Core.handler.AddressStore.Query<AddressModel>(GlobalConfigModel.sqliteOperate,
                GlobalConfigModel.DbLock, QueryContent, index, PageSize, out var total, out var actualPage);
            PageIndex = actualPage;
            Total = total;
            AddressConfig = new ObservableCollection<IAddressModel>(page);
        }
        #endregion

        #region 方法
        /// <summary>
        /// 使用检查
        /// </summary>
        /// <returns>false:没有被使用  true:被使用了</returns>
        private bool UseCheck(IAddressModel model)
        {
            return ProjectHandlerCore.IsAddressReferenced(GlobalConfigModel.ProjectDict, model.Guid);
        }

        #endregion
    }
}
