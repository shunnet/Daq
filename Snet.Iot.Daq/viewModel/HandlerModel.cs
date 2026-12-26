using CommunityToolkit.Mvvm.Input;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.data;
using Snet.Utility;
using System.Collections.ObjectModel;
using System.IO;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 处理器视图模型，提供字节数据处理配置的导入/导出、DataGrid 右键菜单交互等功能。
    /// </summary>
    public class HandlerModel : GridViewModel
    {
        #region 属性
        /// <summary>
        /// 数据表格源
        /// </summary>
        public ObservableCollection<BytesBindNotifyModel> HandlerItemsSource
        {
            get => _HandlerItemsSource;
            set => SetProperty(ref _HandlerItemsSource, value);
        }
        private ObservableCollection<BytesBindNotifyModel> _HandlerItemsSource = new ObservableCollection<BytesBindNotifyModel>();

        /// <summary>
        /// 选中的项
        /// </summary>
        public BytesBindNotifyModel? HandlerConfigSelectedItem
        {
            get => GetProperty(() => HandlerConfigSelectedItem);
            set => SetProperty(() => HandlerConfigSelectedItem, value);
        }
        #endregion

        #region 命令
        /// <summary>
        /// 复制JSON
        /// </summary>
        public IAsyncRelayCommand CopyJson => copyJson ??= new AsyncRelayCommand(CopyJsonAsync);
        private IAsyncRelayCommand? copyJson;
        private Task CopyJsonAsync()
        {
            string json = HandlerItemsSource.ToJson(true);
            System.Windows.Clipboard.SetDataObject(json);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 导入
        /// </summary>
        public IAsyncRelayCommand Import => import ??= new AsyncRelayCommand(ImportAsync);
        private IAsyncRelayCommand? import;
        /// <summary>限制文件体积后异步读取字节处理配置，解析成功才替换界面集合；错误保留现有配置。</summary>
        private async Task ImportAsync()
        {
            string file = GlobalConfigModel.SelectFiles("json");
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                if (new FileInfo(file).Length > 10 * 1024 * 1024) throw new InvalidDataException("配置文件不能超过 10 MiB");
                var content = await File.ReadAllTextAsync(file);
                var imported = content.ToJsonEntity<ObservableCollection<BytesBindNotifyModel>>()
                    ?? throw new InvalidDataException("配置内容为空或格式无效");
                HandlerItemsSource = imported;
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or Newtonsoft.Json.JsonException or ArgumentException)
            {
                await Snet.Windows.Controls.message.MessageBox.Show(ex.Message, App.Translate("导入失败"));
            }
        }

        /// <summary>
        /// 导出
        /// </summary>
        public IAsyncRelayCommand Export => export ??= new AsyncRelayCommand(ExportAsync);
        private IAsyncRelayCommand? export;
        private async Task ExportAsync()
        {
            if (HandlerItemsSource.Count > 0)
            {
                string path = GlobalConfigModel.SelectFolder();
                if (!string.IsNullOrEmpty(path))
                {
                    await File.WriteAllTextAsync(Path.Combine(path, $"BytesHandler[{DateTime.Now:yyyyMMddHHmmss}].json"), HandlerItemsSource.ToJson(true));
                }
            }
        }

        /// <summary>
        /// 添加
        /// </summary>
        public IAsyncRelayCommand Add => add ??= new AsyncRelayCommand(AddAsync);
        private IAsyncRelayCommand? add;
        private Task AddAsync()
        {
            HandlerItemsSource.Add(new());
            return Task.CompletedTask;
        }

        /// <summary>
        /// 删除
        /// </summary>
        public IAsyncRelayCommand Delete => delete ??= new AsyncRelayCommand(DeleteAsync);
        private IAsyncRelayCommand? delete;
        private Task DeleteAsync()
        {
            if (HandlerConfigSelectedItem != null)
            {
                HandlerItemsSource.Remove(HandlerConfigSelectedItem);
            }
            return Task.CompletedTask;
        }
        #endregion
    }
}
