using CommunityToolkit.Mvvm.Input;
using Snet.Core.handler;
using Snet.Iot.Daq.data;
using Snet.Windows.Controls.message;
using System.Collections.ObjectModel;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 选择地址视图模型，提供地址列表的查询、全选/取消、单项选中等交互功能。
    /// </summary>
    public class SelectAddressModel : GridViewModel
    {
        #region 属性
        /// <summary>
        /// 地址配置集合
        /// </summary>
        public ObservableCollection<Snet.Iot.Daq.data.AddressModel> AddressConfig
        {
            get => addressConfig;
            set => SetProperty(ref addressConfig, value);
        }
        private ObservableCollection<Snet.Iot.Daq.data.AddressModel> addressConfig = new ObservableCollection<Snet.Iot.Daq.data.AddressModel>();


        /// <summary>
        /// 地址配置被选中的项
        /// </summary>
        public Snet.Iot.Daq.data.AddressModel AddressConfigSelectedItem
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
        private int pageSize = 1000;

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
        /// 查询地址
        /// </summary>
        public IAsyncRelayCommand QueryAddress => queryAddress ??= new AsyncRelayCommand(QueryAddressAsync);
        private IAsyncRelayCommand? queryAddress;
        /// <summary>重置到筛选结果第一页；没有匹配项时清空旧列表，避免继续显示上一次查询的数据。</summary>
        public async Task QueryAddressAsync()
        {
            await PageIndexChangedExecuteAsync(1);
            if (Total == 0 && !string.IsNullOrWhiteSpace(QueryContent))
                await MessageBox.Show(App.Translate("未查询到对应内容"), App.Translate("温馨提示"),
                    Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Asterisk);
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
        #endregion

        #region 界面事件
        /// <summary>
        /// 当前页
        /// </summary>
        public IAsyncRelayCommand PageIndexChanged => pageIndexChanged ??= new AsyncRelayCommand<int>(PageIndexChangedExecuteAsync);
        private IAsyncRelayCommand? pageIndexChanged;
        /// <summary>在共享连接锁内按当前关键词分页，只读取当前页，翻页后保持查询条件。</summary>
        private Task PageIndexChangedExecuteAsync(int index)
        {
            var page = Snet.Iot.Daq.Core.handler.AddressStore.Query<AddressModel>(GlobalConfigModel.sqliteOperate,
                GlobalConfigModel.DbLock, QueryContent, index, PageSize, out var total, out var actualPage);
            PageIndex = actualPage;
            Total = total;
            AddressConfig = new ObservableCollection<Snet.Iot.Daq.data.AddressModel>(page);
            return Task.CompletedTask;
        }
        #endregion

        #region 方法
        /// <summary>
        /// 获取选中的项
        /// </summary>
        /// <returns>返回选中的 AddressModel 列表</returns>
        public List<AddressModel> GetSelectItem()
        {
            // 获取所有选中状态为 true 的 AddressModel 项
            return AddressConfig.Where(x => x.IsSelected).ToList();
        }

        /// <summary>
        /// 设置选中的项
        /// </summary>
        /// <param name="models">项集合</param>
        public void SetSelectItem(List<AddressModel>? models = null)
        {
            if (models == null)
            {
                foreach (var item in AddressConfig.Where(x => x.IsSelected))
                {
                    item.IsSelected = false;
                }
            }
            else
            {
                // 遍历传入的模型集合，设置其选中状态
                foreach (var model in models)
                {
                    // 更新 AddressModel 对象中的 IsSelected 状态
                    var addressModel = AddressConfig.FirstOrDefault(x => x.Index == model.Index);
                    if (addressModel != null)
                    {
                        addressModel.IsSelected = model.IsSelected;
                    }
                }
            }
        }

        #endregion

    }
}
