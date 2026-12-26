using CommunityToolkit.Mvvm.Input;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Model.@enum;
using System.Collections.ObjectModel;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 选择设备视图模型，提供配置文件列表展示、状态验证、DataGrid 右键菜单交互等功能。
    /// </summary>
    public class SelectDeviceModel : GridViewModel
    {
        #region 属性
        /// <summary>
        /// 插件配置集合
        /// </summary>
        public ObservableCollection<PluginConfigModel> PluginConfig
        {
            get => _PluginConfig;
            set => SetProperty(ref _PluginConfig, value);
        }
        private ObservableCollection<PluginConfigModel> _PluginConfig = new ObservableCollection<PluginConfigModel>();

        /// <summary>
        /// 选中的插件配置
        /// </summary>
        public PluginConfigModel? PluginConfigSelectedItem
        {
            get => GetProperty(() => PluginConfigSelectedItem);
            set => SetProperty(() => PluginConfigSelectedItem, value);
        }
        #endregion

        #region 命令
        /// <summary>
        /// 状态验证
        /// </summary>
        public IAsyncRelayCommand StatusVerification => statusVerification ??= new AsyncRelayCommand(StatusVerificationAsync);
        private IAsyncRelayCommand? statusVerification;
        /// <summary>逐项等待插件的异步状态验证；在 UI 线程取得集合快照，异步返回后更新绑定属性。</summary>
        public async Task StatusVerificationAsync()
        {
            foreach (var item in PluginConfig.ToArray())
            {
                string interfaceName = string.Format(GlobalConfigModel.InterfaceFullName, item.Type);
                item.Status = (await PluginHandlerCore.PluginOperate.StatusVerifyAsync(interfaceName, item.Name, item.Param)).Status;
            }
        }
        #endregion

        #region 方法
        /// <summary>获取仍在插件清单中的选中项；空选择和已移除的配置不能用于创建项目节点。</summary>
        public PluginConfigModel? GetValue() => PluginConfigSelectedItem?.Guid.GetPlugin();

        /// <summary>
        /// 设置
        /// </summary>
        /// <param name="type">指定类型</param>
        public void SetValue(PluginType type)
        {
            PluginConfigSelectedItem = null;
            PluginConfig.Clear();
            foreach (var item in GlobalConfigModel.PluginDict.Values.OrderBy(config => config.Index))
            {
                if (item.Type == type)
                    PluginConfig.Add(item);
            }
        }
        #endregion
    }
}
