using Snet.Iot.Daq.viewModel;
using System.Windows.Controls;

namespace Snet.Iot.Daq.view
{
    /// <summary>
    /// AddressSettings.xaml 的交互逻辑
    /// </summary>
    public partial class AddressSettings : UserControl
    {
        public AddressSettings()
        {
            InitializeComponent();
            // 导航页会被缓存，重新显示时查询当前页以反映其他页面导入的地址。
            Loaded += (_, _) => ((AddressSettingsModel)DataContext).RefreshCurrentPage();
        }

    }
}
