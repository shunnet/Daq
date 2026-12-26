using CommunityToolkit.Mvvm.Input;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.data;
using Snet.Model.data;
using Snet.Windows.Controls.@enum;
using Snet.Windows.Controls.handler;
using Snet.Windows.Controls.message;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>管理插件元数据缓存、分页及下载；拥有初始化任务和取消源，在应用退出时等待 I/O 清理。</summary>
    public class PluginBrowseModel : GridViewModel, IAsyncDisposable
    {
        public PluginBrowseModel()
        {
            initializationTask = InitializeObservedAsync();
        }
        /// <summary>
        /// 初始化
        /// </summary>
        /// <returns></returns>
        public Task InitAsync() => initializationTask;

        /// <summary>在初始化失败或退出取消时观察任务结果，不让构造函数启动的任务成为未观察异常。</summary>
        private async Task InitializeObservedAsync()
        {
            try { await InitializeCoreAsync(); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex) { Snet.Log.LogHelper.Error($"插件浏览初始化失败: {ex.Message}"); }
        }

        /// <summary>启动消息处理器并读取缓存或仓库，整个过程由初始化任务拥有。</summary>
        private async Task InitializeCoreAsync()
        {
            uiMessage.OnInfoEventAsync += UiMessage_OnInfoEventAsync;
            await uiMessage.StartAsync();
            Directory.CreateDirectory(PluginPath);
            await uiMessage.ShowAsync(App.Translate("插件默认路径：") + PluginPath);
            // 首次读取只由初始化任务负责。等待期间发生的输入会在首次分页时读取最新关键词。
            allPlugin = await GetNugetPluginAsync();
            ShowPage(1);
        }

        /// <summary>页面终止时取消初始化、元数据读取和下载；每个资源由本模型拥有。</summary>
        private readonly CancellationTokenSource lifetime = new();
        private readonly Task initializationTask;
        private readonly object disposalGate = new();
        private Task? disposalTask;
        private int stopping;

        /// <summary>把消息处理器事件转换为界面文本；使用可准确退订的命名委托。</summary>
        private Task UiMessage_OnInfoEventAsync(object? sender, EventInfoResult e)
        {
            if (Volatile.Read(ref stopping) == 0) Info = e.Message ?? string.Empty;
            return Task.CompletedTask;
        }

        /// <summary>
        /// ui 消息
        /// </summary>
        private readonly UiMessageHandler uiMessage = UiMessageHandler.Instance("Snet");

        /// <summary>
        /// 插件下载
        /// </summary>
        private PluginDownloadHandler? download;

        /// <summary>
        /// 插件存储路径
        /// </summary>
        private string PluginPath = Path.Combine(AppContext.BaseDirectory, "nuget");

        /// <summary>目录选择、下载及清理使用同一个互斥入口；停止下载必须保持可用。</summary>
        private readonly SemaphoreSlim storageGate = new(1, 1);

        /// <summary>目录忙碌时不排队执行旧点击，避免用户确认后实际操作的路径发生变化。</summary>
        private async Task RunStorageActionAsync(Func<Task> action)
        {
            if (!CanChangeStorage() || !await storageGate.WaitAsync(0)) return;
            try
            {
                NotifyStorageCommands();
                await action();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex) { await uiMessage.ShowAsync(ex.Message); }
            finally
            {
                storageGate.Release();
                NotifyStorageCommands();
            }
        }

        /// <summary>退出阶段和目录操作期间禁止启动新的目录作业。</summary>
        private bool CanChangeStorage() => Volatile.Read(ref stopping) == 0 && storageGate.CurrentCount != 0;

        /// <summary>刷新同一目录的三个关联命令，不影响查询或停止操作。</summary>
        private void NotifyStorageCommands()
        {
            p_SelectPluginPath?.NotifyCanExecuteChanged();
            p_DownloadPlugin?.NotifyCanExecuteChanged();
            p_ClearPluginPath?.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// 更新插件
        /// </summary>
        public IAsyncRelayCommand Update => p_Update ??= new AsyncRelayCommand(UpdateAsync);
        private IAsyncRelayCommand? p_Update;
        /// <summary>取消可传播的元数据刷新；成功前保持原缓存，退出取消不报告为操作失败。</summary>
        public async Task UpdateAsync()
        {
            if (Volatile.Read(ref stopping) != 0) return;
            // 初始化可能仍在从仓库拉取数据，避免旧请求在手动更新之后回写缓存。
            await initializationTask;
            if (Volatile.Read(ref stopping) != 0) return;
            try
            {
                await uiMessage.ShowAsync(App.Translate("正在更新插件，请耐心等待"));
                var data = await pluginBrowseHandler.GetPluginBrowseDataGridModelsAsync(cancellationToken: lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                if (!await PluginBrowseHandler.SaveCacheAsync(GlobalConfigModel.UI_PluginBrowseCachePath, data, lifetime.Token))
                {
                    await uiMessage.ShowAsync(App.Translate("刷新失败"));
                    return;
                }
                allPlugin = data;
                ShowPage(1);
                await uiMessage.ShowAsync(App.Translate("插件更新完成"));
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex) { await uiMessage.ShowAsync(ex.Message); }
        }

        /// <summary>
        /// 停止下载插件
        /// </summary>
        public IAsyncRelayCommand StopDownloadPlugin => p_StopDownloadPlugin ??= new AsyncRelayCommand(StopDownloadPluginAsync);
        private IAsyncRelayCommand? p_StopDownloadPlugin;
        public async Task StopDownloadPluginAsync()
        {
            if (download != null)
            {
                download.Stop();
                await uiMessage.ShowAsync(App.Translate("已停止下载插件"));
            }
        }

        /// <summary>
        /// 下载插件
        /// </summary>
        public IAsyncRelayCommand DownloadPlugin => p_DownloadPlugin ??= new AsyncRelayCommand(DownloadPluginAsync, CanChangeStorage);
        private IAsyncRelayCommand? p_DownloadPlugin;
        public Task DownloadPluginAsync() => RunStorageActionAsync(DownloadPluginCoreAsync);

        private async Task DownloadPluginCoreAsync()
        {
            if (Volatile.Read(ref stopping) != 0) return;
            if (!string.IsNullOrEmpty(PluginPath) && Directory.Exists(PluginPath))
            {
                List<PluginBrowseDataGridModel> selectedModels = Plugins.Where(p => p.IsSelected).ToList();

                if (selectedModels.Count > 0)
                {
                    bool zip = await MessageBox.Show(App.Translate("是否需要打包 ZIP？只有打包成 zip 文件后才能进行上传！"), App.Translate("温馨提示"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (Volatile.Read(ref stopping) != 0) return;
                    if (download == null)
                    {
                        download = new PluginDownloadHandler(PluginPath);
                        download.OnInfoEventAsync += Download_OnInfoEventAsync;
                    }
                    await uiMessage.ShowAsync(App.Translate("开始下载插件，请耐心等待"));
                    bool status = await download.DownloadAsync(selectedModels, zip, lifetime.Token);
                    if (Volatile.Read(ref stopping) != 0) return;
                    if (status)
                    {
                        await uiMessage.ShowAsync(App.Translate("插件下载完成"));
                    }
                    else
                    {
                        await uiMessage.ShowAsync(App.Translate("插件下载失败"));
                    }
                }
                else
                {
                    await uiMessage.ShowAsync(App.Translate("请先选择要下载的插件"));
                }
            }
            else
            {
                await uiMessage.ShowAsync(App.Translate("插件存储路径不存在"));
            }
        }

        /// <summary>
        /// 下载的消息
        /// </summary>
        private async Task Download_OnInfoEventAsync(object? sender, EventInfoResult e)
        {
            if (Volatile.Read(ref stopping) == 0 && !string.IsNullOrWhiteSpace(e.Message))
                await uiMessage.ShowAsync(e.Message);
        }


        /// <summary>
        /// 选择插件存储路径
        /// </summary>
        public IAsyncRelayCommand SelectPluginPath => p_SelectPluginPath ??= new AsyncRelayCommand(SelectPluginPathAsync, CanChangeStorage);
        private IAsyncRelayCommand? p_SelectPluginPath;
        public Task SelectPluginPathAsync() => RunStorageActionAsync(SelectPluginPathCoreAsync);

        private async Task SelectPluginPathCoreAsync()
        {
            string path = GlobalConfigModel.SelectFolder();
            if (!string.IsNullOrEmpty(path))
            {
                if (download is not null)
                {
                    download.OnInfoEventAsync -= Download_OnInfoEventAsync;
                    await download.DisposeAsync();
                    download = null;
                }
                if (Volatile.Read(ref stopping) != 0) return;
                PluginPath = path;
                await uiMessage.ShowAsync($"{App.Translate("已选择插件存储路径：")}{PluginPath}");
            }
        }

        /// <summary>
        /// 打开插件存储路径
        /// </summary>
        public IAsyncRelayCommand OpenPluginPath => p_OpenPluginPath ??= new AsyncRelayCommand(OpenPluginPathAsync);
        private IAsyncRelayCommand? p_OpenPluginPath;
        public async Task OpenPluginPathAsync()
        {
            if (!string.IsNullOrEmpty(PluginPath) && Directory.Exists(PluginPath))
            {
                Process.Start("explorer.exe", PluginPath);
            }
            else
            {
                await uiMessage.ShowAsync(App.Translate("插件存储路径不存在"));
            }
        }


        /// <summary>
        /// 清理已下载的插件
        /// </summary>
        public IAsyncRelayCommand ClearPluginPath => p_ClearPluginPath ??= new AsyncRelayCommand(ClearPluginPathAsync, CanChangeStorage);
        private IAsyncRelayCommand? p_ClearPluginPath;
        public Task ClearPluginPathAsync() => RunStorageActionAsync(ClearPluginPathCoreAsync);

        /// <summary>先在后台识别发布产物，再明确提示目录和数量。用户未确认时不修改任何文件。</summary>
        private async Task ClearPluginPathCoreAsync()
        {
            var path = PluginPath;
            if (!Directory.Exists(path))
            {
                await uiMessage.ShowAsync(App.Translate("插件存储路径不存在"));
                return;
            }
            var token = lifetime.Token;
            var entries = await Task.Run(() => FindDownloads(path, token), token);
            token.ThrowIfCancellationRequested();
            if (entries.Length == 0)
            {
                await uiMessage.ShowAsync(App.Translate("没有可清理的插件下载文件"));
                return;
            }

            var prompt = string.Format(App.Translate("确定删除以下路径中的 {0} 个插件目录或压缩包吗？"), entries.Length);
            if (!await MessageBox.Show($"{prompt}{Environment.NewLine}{path}", App.Translate("温馨提示"),
                MessageBoxButton.YesNo, MessageBoxImage.Question)) return;

            try
            {
                await Task.Run(() => DeleteDownloads(entries, token), token);
                await uiMessage.ShowAsync(App.Translate("已清空插件存储路径：") + path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await uiMessage.ShowAsync(App.Translate("清空插件存储路径失败：") + ex.Message);
            }
        }

        /// <summary>只在所选目录的第一层查找 Snet 插件发布物，跳过链接、普通 ZIP 和其他业务目录。</summary>
        private static FileSystemInfo[] FindDownloads(string path, CancellationToken token)
        {
            var root = new DirectoryInfo(path);
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return [];
            var entries = new List<FileSystemInfo>();
            foreach (var entry in root.EnumerateFileSystemInfos("Snet.*"))
            {
                token.ThrowIfCancellationRequested();
                if (IsDownload(entry)) entries.Add(entry);
            }
            return entries.ToArray();
        }

        /// <summary>复用下载处理器的目录与压缩包识别规则，不按名称或扩展名单独判断所有权。</summary>
        private static bool IsDownload(FileSystemInfo entry) => entry is DirectoryInfo
            ? PluginDownloadHandler.IsPublishedOutput(entry.FullName)
            : PluginDownloadHandler.IsPublishedArchive(entry.FullName);

        /// <summary>仅删除确认时列出的产物，确认后新增或已被替换成其他内容的项目不参与清理。</summary>
        private static void DeleteDownloads(FileSystemInfo[] entries, CancellationToken token)
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if ((File.GetAttributes(Path.GetDirectoryName(entry.FullName)!) & FileAttributes.ReparsePoint) != 0
                    || !IsDownload(entry)) continue;
                if (entry is DirectoryInfo directory) directory.Delete(recursive: true);
                else entry.Delete();
            }
        }

        /// <summary>
        /// 清空信息
        /// </summary>
        public IAsyncRelayCommand Clear => p_Clear ??= new AsyncRelayCommand(ClearAsync);
        private IAsyncRelayCommand? p_Clear;
        public async Task ClearAsync()
        {
            await uiMessage.ClearAsync();
        }

        /// <summary>
        /// 信息框事件
        /// 让滚动条一直处在最下方
        /// </summary>
        public IAsyncRelayCommand InfoTextChanged => p_InfoTextChanged ??= new AsyncRelayCommand<TextChangedEventArgs>(InfoTextChangedAsync);
        private IAsyncRelayCommand? p_InfoTextChanged;
        public Task InfoTextChangedAsync(TextChangedEventArgs? e)
        {
            if (e?.Source is TextBox textBox)
            {
                textBox.SelectionStart = textBox.Text.Length;
                textBox.SelectionLength = 0;
                textBox.ScrollToEnd();
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 信息事件
        /// </summary>
        public string Info
        {
            get => GetProperty(() => Info);
            set => SetProperty(() => Info, value);
        }

        /// <summary>
        /// 插件浏览模型
        /// </summary>
        private readonly PluginBrowseHandler pluginBrowseHandler = PluginBrowseHandler.Instance("browse");
        private List<PluginBrowseDataGridModel>? allPlugin;
        /// <summary>
        /// 插件集合
        /// </summary>
        public ObservableCollection<PluginBrowseDataGridModel> Plugins
        {
            get => plugins;
            set => SetProperty(ref plugins, value);
        }
        private ObservableCollection<PluginBrowseDataGridModel> plugins = new ObservableCollection<PluginBrowseDataGridModel>();

        /// <summary>
        /// 插件被选中的项
        /// </summary>
        public PluginBrowseDataGridModel PluginsSelectedItem
        {
            get => GetProperty(() => PluginsSelectedItem);
            set => SetProperty(() => PluginsSelectedItem, value);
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
            set => SetProperty(ref pageSize, Math.Max(1, value));
        }
        private int pageSize = 50;

        /// <summary>
        /// 页索引
        /// </summary>
        public int PageIndex
        {
            get => pageIndex;
            set => SetProperty(ref pageIndex, value);
        }
        private int pageIndex = 1;

        /// <summary>
        /// 全选插件
        /// </summary>
        public IAsyncRelayCommand AllSelect => allSelect ??= new AsyncRelayCommand(AllSelectAsync);
        private IAsyncRelayCommand? allSelect;
        private Task AllSelectAsync()
        {
            foreach (var item in Plugins)
            {
                item.IsSelected = true;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 反选插件
        /// </summary>
        public IAsyncRelayCommand Inverse => inverse ??= new AsyncRelayCommand(InverseAsync);
        private IAsyncRelayCommand? inverse;
        private Task InverseAsync()
        {
            foreach (var item in Plugins)
            {
                item.IsSelected = !item.IsSelected;
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 当前页
        /// </summary>
        public IAsyncRelayCommand PageIndexChanged => pageIndexChanged ??= new AsyncRelayCommand<int>(PageIndexChangedExecuteAsync);
        private IAsyncRelayCommand? pageIndexChanged;
        /// <summary>按当前关键词筛选缓存后分页，保持筛选条件并规范有效页码，不额外请求插件仓库。</summary>
        private async Task PageIndexChangedExecuteAsync(int index)
        {
            if (Volatile.Read(ref stopping) != 0) return;
            await initializationTask;
            ShowPage(index);
        }

        /// <summary>所有请求共用当前的插件快照，分页和搜索不发起第二次网络请求。</summary>
        private void ShowPage(int index)
        {
            if (Volatile.Read(ref stopping) != 0 || allPlugin is not { } table) return;
            var term = QueryContent?.Trim();
            var filtered = string.IsNullOrWhiteSpace(term) ? table : table.Where(plugin =>
                (plugin.PackName ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase)
                || (plugin.Describe ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            Total = filtered.Count;
            PageIndex = Math.Clamp(index, 1, (int)Math.Max(1, (Total + (long)PageSize - 1) / PageSize));
            Plugins = new ObservableCollection<PluginBrowseDataGridModel>(filtered.OrderByDescending(plugin => plugin.UpdateTime)
                .Skip((PageIndex - 1) * PageSize).Take(PageSize));
        }

        /// <summary>
        /// 查询插件
        /// </summary>
        public IAsyncRelayCommand Query => query ??= new AsyncRelayCommand(QueryAsync);
        private IAsyncRelayCommand? query;
        /// <summary>查询当前缓存并刷新第一页；零结果同样更新列表，不保留旧记录。</summary>
        private async Task QueryAsync()
        {
            await PageIndexChangedExecuteAsync(1);
            if (Volatile.Read(ref stopping) == 0 && Total == 0 && !string.IsNullOrWhiteSpace(QueryContent))
                await uiMessage.ShowAsync(App.Translate("未查询到对应内容"));
        }

        /// <summary>
        /// 获取插件
        /// </summary>
        /// <returns></returns>
        private async Task<List<PluginBrowseDataGridModel>> GetNugetPluginAsync()
        {
            var path = GlobalConfigModel.UI_PluginBrowseCachePath;
            var data = await PluginBrowseHandler.ReadCacheAsync(path, lifetime.Token);
            if (data.Count != 0) return data;

            data = await pluginBrowseHandler.GetPluginBrowseDataGridModelsAsync(cancellationToken: lifetime.Token);
            if (!await PluginBrowseHandler.SaveCacheAsync(path, data, lifetime.Token))
                await uiMessage.ShowAsync(App.Translate("刷新失败"));
            return data;
        }
        /// <summary>进入终态并共同等待元数据及下载清理；应用退出前必须异步等待。</summary>
        public ValueTask DisposeAsync()
        {
            lock (disposalGate)
            {
                Volatile.Write(ref stopping, 1);
                return new ValueTask(disposalTask ??= DisposeCoreAsync());
            }
        }

        /// <summary>取消网络读取和下载，再等待初始化及已有刷新完成；消息资源最后退订与释放。</summary>
        private async Task DisposeCoreAsync()
        {
            await Task.Yield();
            lifetime.Cancel();
            pluginBrowseHandler.Dispose();
            await initializationTask;
            if (p_Update?.ExecutionTask is Task updating) await updating;
            // 等待当前作业离开目录临界区，防止释放下载器时仍在回调 UI。
            await storageGate.WaitAsync();
            storageGate.Release();
            if (download is not null)
            {
                download.OnInfoEventAsync -= Download_OnInfoEventAsync;
                await download.DisposeAsync();
            }
            uiMessage.OnInfoEventAsync -= UiMessage_OnInfoEventAsync;
            await uiMessage.DisposeAsync();
            lifetime.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
