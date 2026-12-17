using Snet.Iot.Daq.viewModel;
using System.Windows;
using System.Windows.Controls;

namespace Snet.Iot.Daq.view
{
    /// <summary>
    /// ConsoleDevice.xaml 的交互逻辑，单个采集设备的可视化控件
    /// </summary>
    public partial class ConsoleDevice : UserControl
    {
        /// <summary>
        /// 构造函数，初始化设备控件组件
        /// </summary>
        public ConsoleDevice()
        {
            InitializeComponent();
        }

        /// <summary>从点击的卡片取得设备，模态窗口返回后将键盘焦点还给图谱按钮。</summary>
        private void OpenGraph(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ConsoleDeviceModel model } button) return;
            DeviceGraphWindow.Open(button, model);
        }
    }
}
