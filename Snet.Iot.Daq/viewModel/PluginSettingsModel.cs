using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;
using Snet.Windows.Controls.@enum;
using Snet.Windows.Controls.handler;
using Snet.Windows.Controls.message;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;

namespace Snet.Iot.Daq.viewModel
{
    /// <summary>
    /// 插件设置视图模型，提供插件上传/移除、配置新建/修改/删除、WebAPI 设置以及状态验证等功能。
    /// </summary>
    public class PluginSettingsModel : GridViewModel
    {
        #region 构造函数
        /// <summary>
        /// 构造函数，用于初始化集合和数据
        /// </summary>
        public PluginSettingsModel()
        {
            _ = InitAsync();
        }
        #endregion

        #region 属性
        /// <summary>
        /// 插件类型下拉框数据源
        /// </summary>
        public ObservableCollection<ComboBoxModel> ComboBoxItemsSource
        {
            get => _ComboBoxItemsSource;
            set => SetProperty(ref _ComboBoxItemsSource, value);
        }
        private ObservableCollection<ComboBoxModel> _ComboBoxItemsSource = new ObservableCollection<ComboBoxModel>();

        /// <summary>
        /// 插件类型下拉框选中的项
        /// </summary>
        public ComboBoxModel ComboBoxSelectedItem
        {
            get => GetProperty(() => ComboBoxSelectedItem);
            set => SetProperty(() => ComboBoxSelectedItem, value);
        }

        /// <summary>
        /// 插件列表
        /// </summary>
        public ObservableCollection<PluginListModel> PluginList
        {
            get => _PluginList;
            set => SetProperty(ref _PluginList, value);
        }
        private ObservableCollection<PluginListModel> _PluginList = new ObservableCollection<PluginListModel>();

        /// <summary>
        /// 列表选中项
        /// </summary>
        public PluginListModel? PluginListSelectedItem
        {
            get => GetProperty(() => PluginListSelectedItem);
            set => SetProperty(() => PluginListSelectedItem, value);
        }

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
        /// 设置自动组包
        /// </summary>
        public IAsyncRelayCommand SettingsAutoPack => p_SettingsAutoPack ??= new AsyncRelayCommand(SettingsAutoPackAsync);
        private IAsyncRelayCommand? p_SettingsAutoPack;
        private async Task SettingsAutoPackAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.AutoPack is not null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("设置失败，已存在"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                string[] keys = PackerHandler.GetSupportAutoPackDeviceTypes();
                string? key = keys.FirstOrDefault(k => plugin.Param.Contains(k));
                if (key != null)
                {
                    GlobalConfigModel.param.SetBasics(new AddressAutoPackModel());
                    if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
                    {
                        await SaveOptionsAsync(plugin, () => plugin.AutoPack = GlobalConfigModel.param.GetBasics().GetSource<AddressAutoPackModel>(), App.Translate("设置成功"));
                    }
                }
                else
                {
                    await Windows.Controls.message.MessageBox.Show(App.Translate("此驱动目前不支持地址自动组包"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// 修改自动组包
        /// </summary>
        public IAsyncRelayCommand UpdateAutoPack => p_UpdateAutoPack ??= new AsyncRelayCommand(UpdateAutoPackAsync);
        private IAsyncRelayCommand? p_UpdateAutoPack;
        private async Task UpdateAutoPackAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.AutoPack is null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("修改失败，尚未添加"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                var current = plugin.AutoPack;
                GlobalConfigModel.param.SetBasics(new AddressAutoPackModel { MaxByteLength = current.MaxByteLength,
                    Format = current.Format, IsStringReverseByteWord = current.IsStringReverseByteWord });
                if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
                {
                    await SaveOptionsAsync(plugin, () => plugin.AutoPack = GlobalConfigModel.param.GetBasics().GetSource<AddressAutoPackModel>(), App.Translate("修改成功"));
                }
            }
        }

        /// <summary>
        /// 移除自动组包
        /// </summary>
        public IAsyncRelayCommand RemoveAutoPack => p_RemoveAutoPack ??= new AsyncRelayCommand(RemoveAutoPackAsync);
        private IAsyncRelayCommand? p_RemoveAutoPack;
        private async Task RemoveAutoPackAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.AutoPack is null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("移除失败，尚未添加"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                await SaveOptionsAsync(plugin, () => plugin.AutoPack = null, App.Translate("移除成功"));
            }
        }


        /// <summary>
        /// 设置 WEBapi
        /// </summary>
        public IAsyncRelayCommand SettingsWebApi => p_SettingsWebApi ??= new AsyncRelayCommand(SettingsWebApiAsync);
        private IAsyncRelayCommand? p_SettingsWebApi;
        private async Task SettingsWebApiAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.WebApi is not null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("设置失败，已存在"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                GlobalConfigModel.param.SetBasics(new WAModel());
                if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
                {
                    await SaveOptionsAsync(plugin, () => plugin.WebApi = GlobalConfigModel.param.GetBasics().GetSource<WAModel>(), App.Translate("设置成功"));
                }
            }
        }

        /// <summary>
        /// 修改 WEBapi
        /// </summary>
        public IAsyncRelayCommand UpdateWebApi => p_UpdateWebApi ??= new AsyncRelayCommand(UpdateWebApiAsync);
        private IAsyncRelayCommand? p_UpdateWebApi;
        private async Task UpdateWebApiAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.WebApi is null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("修改失败，尚未添加"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                var current = plugin.WebApi;
                GlobalConfigModel.param.SetBasics(new WAModel(current.IpAddress, current.Port, current.CrossDomain));
                if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
                {
                    await SaveOptionsAsync(plugin, () => plugin.WebApi = GlobalConfigModel.param.GetBasics().GetSource<WAModel>(), App.Translate("修改成功"));
                }
            }
        }

        /// <summary>
        /// 删除 WEBapi
        /// </summary>
        public IAsyncRelayCommand RemoveWebApi => p_RemoveWebApi ??= new AsyncRelayCommand(RemoveWebApiAsync);
        private IAsyncRelayCommand? p_RemoveWebApi;
        private async Task RemoveWebApiAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            if (plugin.WebApi is null)
            {
                await Windows.Controls.message.MessageBox.Show(App.Translate("移除失败，尚未添加"), App.Translate("温馨提示"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Error);
            }
            else
            {
                await SaveOptionsAsync(plugin, () => plugin.WebApi = null, App.Translate("移除成功"));
            }
        }

        /// <summary>
        /// 上传插件
        /// </summary>
        public IAsyncRelayCommand UploadPlugin => uploadPlugin ??= new AsyncRelayCommand(UploadPluginAsync);
        private IAsyncRelayCommand? uploadPlugin;
        /// <summary>有界解压并独立探测后安装；目录及清单失败时恢复备份，运行设备在清理结束后按原状态恢复。</summary>
        private async Task UploadPluginAsync()
        {
            PluginType type = ComboBoxSelectedItem.Value.GetSource<PluginType>();
            // 该外部 Win32 API 要求具体 Dictionary 类型；过滤器仅作为本次对话框的局部只读参数使用。
            string path = Win32Handler.Select(App.Translate("请选择文件"), false,
                new Dictionary<string, string> { { "(*.zip)", "*.zip" } });
            if (string.IsNullOrWhiteSpace(path)) return;
            var typePath = Path.Combine(GlobalConfigModel.FilePath, type.ToString().ToLowerInvariant());
            var zipName = Path.GetFileNameWithoutExtension(path);
            var libPath = Path.Combine(typePath, zipName);
            var stagingPath = Path.Combine(typePath, "upload-tmp-" + Guid.NewGuid().ToString("N"));
            var interfaceName = string.Format(GlobalConfigModel.InterfaceFullName, type);
            var stopped = new List<ConsoleDeviceModel>();
            var oldList = PluginList.ToList();
            List<(PluginModel Model, object? Param)> discovered = new();
            string? backupPath = null;
            var entered = false;
            var mutationStarted = false;
            var replaced = false;
            var registered = false;
            var committed = false;
            string? feedback = null;
            var feedbackImage = MessageBoxImage.Information;

            // 正式目录和暂存目录均须是当前插件类型下的直接子目录，不能经过目录链接。
            void ValidateUploadPaths()
            {
                if (!PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, libPath) ||
                    !PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, stagingPath))
                    throw new InvalidDataException("插件路径不合法");
            }

            try
            {
                ValidateUploadPaths();
                await PluginArchive.ExtractAsync(path, stagingPath);
                discovered = await PluginHandlerCore.ProbePluginAsync(stagingPath, interfaceName);
                if (discovered.Count == 0)
                {
                    await MessageBox.Show(App.Translate("插件上传失败，未检索到对应接口"),
                        App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var hotUpdate = Directory.Exists(libPath) || oldList.Any(item => SamePackage(item, type, libPath));
                if (hotUpdate && !await MessageBox.Show(App.Translate("此插件已上传，是否进行热更新？"),
                    App.Translate("温馨提示"), MessageBoxButton.YesNo, MessageBoxImage.Question)) return;
                await PluginHandlerCore.MutationGate.WaitAsync();
                entered = true;
                // 等待用户确认或其他操作期间目录可能被替换，取得变更门后复核再开始卸载。
                ValidateUploadPaths();

                mutationStarted = true;
                oldList = PluginList.ToList();
                var names = oldList.Where(item => SamePackage(item, type, libPath)).Select(item => item.Name)
                    .Concat(discovered.Select(item => item.Model.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var device in GlobalConfigModel.TrayDevices.Where(device => device.UsesPlugin(type, names)).ToArray())
                {
                    if (device.IsRun) stopped.Add(device);
                    await device.Stop.ExecuteAsync(null);
                }
                foreach (var name in names)
                    await PluginHandlerCore.PluginOperate.RemovePluginAsync(name);
                ValidateUploadPaths();
                if (Directory.Exists(libPath))
                {
                    backupPath = libPath + ".backup-" + Guid.NewGuid().ToString("N");
                    Directory.Move(libPath, backupPath);
                }
                Directory.Move(stagingPath, libPath);
                replaced = true;
                // 注册可能在抛出异常前完成部分接口，回滚仍须卸载本次接口。
                registered = true;
                var loaded = await PluginHandlerCore.PluginOperate.InitPluginAsync(libPath, interfaceName);
                if (loaded.Count == 0) throw new InvalidDataException("正式目录未检索到插件接口");
                var newList = oldList.Where(item => !SamePackage(item, type, libPath)
                    && !loaded.Any(plugin => plugin.Model.Name == item.Name)).ToList();
                foreach (var item in loaded)
                {
                    item.Model.Path = libPath;
                    newList.Add(new PluginListModel(item.Model.Name, type, item.Model.Version, DateTime.Now, item.Model));
                }
                if (!await ProjectHandlerCore.WriteToFileWithRetryAsync(GlobalConfigModel.UI_PluginListConfigPath, newList.ToJson(true)))
                    throw new IOException("插件清单写入失败");
                committed = true;
                PluginList.Clear();
                foreach (var item in newList) PluginList.Add(item);
                feedback = App.Translate(hotUpdate ? "插件热更新成功" : "插件上传成功");
            }
            catch (Exception ex)
            {
                if (!committed && mutationStarted)
                {
                    try
                    {
                        if (registered)
                            foreach (var item in discovered) await PluginHandlerCore.PluginOperate.RemovePluginAsync(item.Model.Name);
                        if (replaced && Directory.Exists(libPath) && PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, libPath))
                            Directory.Delete(libPath, true);
                        if (backupPath is not null && Directory.Exists(backupPath) &&
                            PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, backupPath) &&
                            PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, libPath))
                        {
                            Directory.Move(backupPath, libPath);
                            backupPath = null;
                        }
                        if (Directory.Exists(libPath) && PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, libPath))
                            await PluginHandlerCore.PluginOperate.InitPluginAsync(libPath, interfaceName);
                    }
                    catch (Exception rollback) { Snet.Log.LogHelper.Error($"插件回滚失败，备份保留在 {backupPath}: {rollback.Message}"); }
                }
                feedback = ex.Message;
                feedbackImage = MessageBoxImage.Error;
            }
            finally
            {
                if (entered) PluginHandlerCore.MutationGate.Release();
                foreach (var device in stopped)
                {
                    try { await device.Collect.ExecuteAsync(null); }
                    catch (Exception ex) { Snet.Log.LogHelper.Error($"恢复设备失败: {device.DeviceType}, {ex.Message}"); }
                }
                foreach (var directory in new[] { stagingPath, committed ? backupPath : null })
                {
                    if (directory is null || !Directory.Exists(directory) || !PluginDirectory.IsPackage(GlobalConfigModel.FilePath, type, directory)) continue;
                    try { Directory.Delete(directory, true); }
                    catch (Exception ex) { Snet.Log.LogHelper.Error($"插件暂存或备份清理失败: {directory}, {ex.Message}"); }
                }
                await GlobalConfigModel.RefreshAsync();
            }
            // 提示框等待用户操作之前，已经完成设备恢复并释放变更门闩。
            if (feedback is not null)
                await MessageBox.Show(feedback, App.Translate("温馨提示"), MessageBoxButton.OK, feedbackImage);
        }

        /// <summary>同一类别下按完整目录比较，兼容清单中的相对路径、绝对路径及 Windows 大小写差异。</summary>
        private static bool SamePackage(PluginListModel item, PluginType type, string path) =>
            item.Type == type && item.PluginDetails?.Path is { Length: > 0 } installed &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(installed)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 移除插件
        /// </summary>
        public IAsyncRelayCommand RemovePlugin => removePlugin ??= new AsyncRelayCommand(RemovePluginAsync);
        private IAsyncRelayCommand? removePlugin;
        private async Task RemovePluginAsync()
        {
            var selected = PluginListSelectedItem;
            if (selected is null || !await MessageBox.Show(App.Translate("确定移除此插件吗？"),
                App.Translate("温馨提示"), MessageBoxButton.OKCancel, MessageBoxImage.Question)) return;
            try
            {
                await PrivateRemovalPlugin(selected);
                await MessageBox.Show(App.Translate("插件移除成功"),
                    App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                await MessageBox.Show(ex.Message, App.Translate("异常"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>串行停止相关设备、卸载整个插件包并保存清单；卸载失败时保留原清单，不显示成功。</summary>
        /// <param name="selected">确认对话框打开前捕获的插件，避免等待过程中选择变化导致误删。</param>
        /// <returns>完成目录清理、清单落盘与控制台刷新的任务。</returns>
        private async Task PrivateRemovalPlugin(PluginListModel selected)
        {
            await PluginHandlerCore.MutationGate.WaitAsync();
            try
            {
                // 确认窗口关闭前清单可能已刷新，禁止旧选择卸载新安装的同名插件。
                var details = selected.PluginDetails;
                if (!PluginList.Contains(selected) || details is null || !PluginDirectory.IsPackage(GlobalConfigModel.FilePath, selected.Type, details.Path))
                    throw new InvalidDataException("插件路径不合法");

                var names = PluginList.Where(item => SamePackage(item, selected.Type, details.Path))
                    .Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var affected = GlobalConfigModel.TrayDevices.Where(device => device.UsesPlugin(selected.Type, names)).ToArray();
                foreach (var device in affected) await device.Stop.ExecuteAsync(null);
                var removed = await PluginHandlerCore.PluginOperate.RemovePluginAsync(details.Name);
                if (!removed && Directory.Exists(details.Path)) throw new IOException("插件卸载失败，已保留插件清单");
                if (Directory.Exists(details.Path))
                {
                    if (!PluginDirectory.IsPackage(GlobalConfigModel.FilePath, selected.Type, details.Path))
                        throw new InvalidDataException("插件路径不合法");
                    Directory.Delete(details.Path, true);
                }
                var remaining = PluginList.Where(item => !SamePackage(item, selected.Type, details.Path)).ToList();
                if (!await ProjectHandlerCore.WriteToFileWithRetryAsync(GlobalConfigModel.UI_PluginListConfigPath, remaining.ToJson(true)))
                    throw new IOException("插件清单写入失败，请刷新后重试");
                PluginList.Clear();
                foreach (var item in remaining) PluginList.Add(item);
                PluginListSelectedItem = null;
            }
            finally { PluginHandlerCore.MutationGate.Release(); }
            await GlobalConfigModel.RefreshAsync();
        }

        /// <summary>
        /// 添加插件配置
        /// </summary>
        public IAsyncRelayCommand AddPluginConfig => addPluginConfig ??= new AsyncRelayCommand(AddPluginConfigAsync);
        private IAsyncRelayCommand? addPluginConfig;
        private async Task AddPluginConfigAsync()
        {
            // 弹窗等待期间列表可能刷新。固定本次选择，参数不可用时不复用上一次打开的表单。
            if (PluginListSelectedItem is not { PluginDetails: { } details } selected) return;
            var plugin = selected.Type;
            object? obj = PluginHandlerCore.PluginOperate.GetPluginParamObject(string.Format(GlobalConfigModel.InterfaceFullName, plugin), details.Name);
            if (obj is null)
            {
                await MessageBox.Show(App.Translate("插件尚未加载"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            GlobalConfigModel.param.SetBasics(obj);
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                obj = GlobalConfigModel.param.GetBasics();  //用户已经修改好的参数

                if (!PluginList.Contains(selected)) return;
                string name = plugin.ToString().ToLowerInvariant();
                string libConfigPath = Path.Combine(GlobalConfigModel.ConfigPath, name);  //插件配置文件存储路径
                string? snValue = obj.GetType().GetProperty(GlobalConfigModel.LibConfigSNKey)?.GetValue(obj)?.ToString();
                if (string.IsNullOrWhiteSpace(snValue))
                {
                    await MessageBox.Show(App.Translate("插件参数中缺少 SN"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                string fileName = PluginConfigModel.BuildConfigFileName(details.ConfigFormat, snValue);
                if (!PluginConfigModel.TryResolveConfigFilePath(libConfigPath, fileName, out string path))
                {
                    await MessageBox.Show(App.Translate("SN 不能包含路径或非法文件名字符"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                if (!File.Exists(path) && !PluginConfig.Any(item => item.SN == fileName))
                {
                    // 与 Web 一致，写入失败时不向界面和运行时发布尚未持久化的配置。
                    var p = new PluginConfigModel(PluginConfig.Count + 1, false, fileName, plugin, details.Name, DateTime.Now, obj.ToJson(), libConfigPath);
                    if (!p.CreateLocalConfig())
                    {
                        await MessageBox.Show(App.Translate("插件配置写入失败"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    //添加到全局集合
                    GlobalConfigModel.PluginDict[p.Guid] = p;
                    PluginConfig.Add(p);
                    await SavePluginConfigAsync(() =>
                    {
                        GlobalConfigModel.PluginDict.TryRemove(p.Guid, out _);
                        PluginConfig.Remove(p);
                        File.Delete(path);
                    });
                }
                else
                {
                    await MessageBox.Show(App.Translate("添加失败，插件配置文件已经存在！"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }
        }

        /// <summary>
        /// 状态验证
        /// </summary>
        public IAsyncRelayCommand StatusVerification => statusVerification ??= new AsyncRelayCommand(StatusVerificationAsync);
        private IAsyncRelayCommand? statusVerification;
        /// <summary>在界面线程捕获配置快照，逐个等待插件验证，再在界面上下文更新状态；不在线程池枚举绑定集合。</summary>
        public Task StatusVerificationAsync() => VerifyAsync(PluginConfig.ToArray());

        /// <summary>插件列表与设备选择器共用验证流程。逐项验证当前配置，返回时按参数和实例双重校验。</summary>
        /// <param name="configs">发起操作时截取的配置引用，避免异步期间枚举被其他操作修改的界面集合。</param>
        internal static async Task VerifyAsync(PluginConfigModel[] configs)
        {
            foreach (var item in configs)
            {
                string interfaceName = string.Format(GlobalConfigModel.InterfaceFullName, item.Type);
                var parameter = item.Param;
                var result = await PluginHandlerCore.PluginOperate.StatusVerifyAsync(interfaceName, item.Name, parameter);
                // 设备响应可能晚于用户保存新参数或导入项目，只更新本次验证的实例和参数版本。
                PluginHandlerCore.ApplyVerification(GlobalConfigModel.PluginDict, item, parameter, result.Status);
            }
        }

        /// <summary>
        /// 修改插件配置
        /// </summary>
        public IAsyncRelayCommand UpdatePluginConfig => updatePluginConfig ??= new AsyncRelayCommand(UpdatePluginConfigAsync);
        private IAsyncRelayCommand? updatePluginConfig;
        private async Task UpdatePluginConfigAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            object? obj = PluginHandlerCore.PluginOperate.ConvertPluginJsonParam(plugin.Name, plugin.Param);
            if (obj is null)
            {
                await MessageBox.Show(App.Translate("插件参数无效或插件尚未加载"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var originalParam = plugin.Param;
            GlobalConfigModel.param.SetBasics(obj);
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                obj = GlobalConfigModel.param.GetBasics();  //用户已经修改好的参数

                // 弹窗期间可能发生重新导入。只修改打开时对应的配置版本。
                if (!ReferenceEquals(plugin.Guid.GetPlugin(), plugin) || originalParam != plugin.Param)
                {
                    await MessageBox.Show(App.Translate("配置已被修改，请重新打开编辑窗口"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                string? newSN = obj.GetType().GetProperty(GlobalConfigModel.LibConfigSNKey)?.GetValue(obj)?.ToString();
                string oldFileName = plugin.SN;
                var format = PluginList.FirstOrDefault(p => p.Name == plugin.Name && p.Type == plugin.Type)?.PluginDetails.ConfigFormat;
                string newFileName = string.IsNullOrWhiteSpace(newSN) ? string.Empty : plugin.GetConfigFileName(newSN, format);
                if (!PluginConfigModel.TryResolveConfigFilePath(plugin.ConfigPath, newFileName, out _))
                {
                    await MessageBox.Show(App.Translate("SN 不能包含路径或非法文件名字符"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (plugin.Check(newFileName, oldFileName) &&
                    !PluginConfig.Any(item => item.Guid != plugin.Guid && item.SN == newFileName))
                {
                    var rollback = StagePluginEdit(plugin, obj.ToJson(), newFileName);
                    if (rollback is null)
                    {
                        await MessageBox.Show(App.Translate("插件配置写入失败"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    await SavePluginConfigAsync(rollback);
                }
                else
                {
                    await MessageBox.Show(App.Translate("修改失败，插件配置文件名称已经存在，请修改SN！"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }
        }

        /// <summary>先写实例参数文件，再由调用方提交全局清单。连接参数变化时，旧参数的验证结果立即失效。</summary>
        /// <param name="plugin">已确认仍为当前版本的插件实例。</param>
        /// <param name="parameter">新的参数 JSON。</param>
        /// <param name="newFileName">已通过冲突检查的实例文件名。</param>
        /// <returns>实例写入失败时返回空。成功时返回清单提交失败所需的补偿操作。</returns>
        internal static Action? StagePluginEdit(PluginConfigModel plugin, string parameter, string newFileName)
        {
            var previous = (plugin.Param, plugin.SN, plugin.Time, plugin.Status);
            plugin.Param = parameter;
            if (!plugin.UpdateSnAndFileName(newFileName, previous.SN))
            {
                plugin.Param = previous.Param;
                return null;
            }

            if (parameter != previous.Param) plugin.Status = false;
            plugin.Time = DateTime.Now;
            return () =>
            {
                plugin.Param = previous.Param;
                plugin.Time = previous.Time;
                plugin.Status = previous.Status;
                if (!plugin.UpdateSnAndFileName(previous.SN, newFileName))
                    throw new IOException(App.Translate("插件配置写入失败"));
            };
        }

        /// <summary>
        /// 复制唯一标识符
        /// </summary>
        public IAsyncRelayCommand CopySN => copySN ??= new AsyncRelayCommand(CopySNAsync);
        private IAsyncRelayCommand? copySN;
        private Task CopySNAsync()
        {
            if (PluginConfigSelectedItem?.SN is { Length: > 0 } sn)
                System.Windows.Clipboard.SetDataObject(sn);
            return Task.CompletedTask;
        }


        /// <summary>
        /// 移除插件配置
        /// </summary>
        public IAsyncRelayCommand RemovePluginConfig => removePluginConfig ??= new AsyncRelayCommand(RemovePluginConfigAsync);
        private IAsyncRelayCommand? removePluginConfig;
        private async Task RemovePluginConfigAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            //检查项目目录是否存在该插件配置文件，如果存在则不能移除
            if (ProjectHandlerCore.IsPluginReferenced(GlobalConfigModel.ProjectDict, plugin.Guid))
            {
                await MessageBox.Show(App.Translate("该插件配置文件在项目设置中有使用"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (await MessageBox.Show(App.Translate("确定移除插件配置？"), App.Translate("温馨提示"), MessageBoxButton.OKCancel, MessageBoxImage.Question))
            {
                // 确认期间若配置已替换或被项目引用，不再删除旧对象对应的文件。
                if (!ReferenceEquals(plugin.Guid.GetPlugin(), plugin) || ProjectHandlerCore.IsPluginReferenced(GlobalConfigModel.ProjectDict, plugin.Guid))
                    return;

                string configDir = Path.Combine(GlobalConfigModel.ConfigPath, plugin.Type.ToString().ToLowerInvariant());
                if (!PluginConfigModel.TryResolveConfigFilePath(configDir, plugin.SN, out string path))
                {
                    await MessageBox.Show(App.Translate("插件配置文件路径不合法"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                // 先保存移除后的清单，失败时原参数文件与选中行均不变。
                GlobalConfigModel.PluginDict.TryRemove(plugin.Guid, out _);
                await SavePluginConfigAsync(() => GlobalConfigModel.PluginDict[plugin.Guid] = plugin, () =>
                {
                    PluginConfig.Remove(plugin);
                    if (ReferenceEquals(PluginConfigSelectedItem, plugin)) PluginConfigSelectedItem = null;
                    File.Delete(path);
                });
            }
        }


        /// <summary>
        /// 读取
        /// </summary>
        public IAsyncRelayCommand Read => read ??= new AsyncRelayCommand(ReadAsync);
        private IAsyncRelayCommand? read;
        /// <summary>在发起读取时固定插件实例，避免异步操作完成后更新其他配置的状态。</summary>
        public async Task ReadAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            var snapshot = plugin.ConnectionSnapshot();
            GlobalConfigModel.param.SetBasics(new DaqPluginOperateModel.ReadModel());
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not DaqPluginOperateModel.ReadModel model)
                    return;

                AddressModel address = new AddressModel() { Address = model.Address, Type = model.Type, EncodingType = model.EncodingType, Length = model.Length };
                if (!await CanTestAsync(plugin, snapshot)) return;
                OperateResult result = await address.TestReadAddressAsync(snapshot);
                if (result.Status)
                    PluginHandlerCore.ApplyVerification(GlobalConfigModel.PluginDict, plugin, snapshot.Param, true);
                if (result.GetDetails(out string? msg, out ConcurrentDictionary<string, AddressValue>? data)
                && data is not null && data.TryGetValue(address.Address, out var value))
                {
                    if (value.Quality == QualityType.Normal)
                    {
                        await Windows.Controls.message.MessageBox.Show($"{App.Translate("读取成功")}\r\n{value.AddressName}\r\n{value.ResultValue}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, Windows.Controls.@enum.MessageBoxImage.Information);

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
        }

        /// <summary>
        /// 写入
        /// </summary>
        public IAsyncRelayCommand Write => write ??= new AsyncRelayCommand(WriteAsync);
        private IAsyncRelayCommand? write;
        /// <summary>在发起写入时固定插件实例，避免异步操作完成后更新其他配置的状态。</summary>
        public async Task WriteAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            var snapshot = plugin.ConnectionSnapshot();
            GlobalConfigModel.param.SetBasics(new DaqPluginOperateModel.WriteModel());
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not DaqPluginOperateModel.WriteModel model)
                    return;

                AddressModel address = new AddressModel() { Address = model.Address, Type = model.AddressDataType, EncodingType = model.EncodingType };
                if (!await CanTestAsync(plugin, snapshot)) return;
                OperateResult result = await address.TestWriteAddressAsync(snapshot, model);
                if (result.Status)
                    PluginHandlerCore.ApplyVerification(GlobalConfigModel.PluginDict, plugin, snapshot.Param, true);
                await Windows.Controls.message.MessageBox.Show($"{App.Translate("写入")}{(result.Status ? App.Translate("成功") : App.Translate("失败") + $":{result.Message}")}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, result.Status ? Windows.Controls.@enum.MessageBoxImage.Information : Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 生产
        /// </summary>
        public IAsyncRelayCommand Produce => produce ??= new AsyncRelayCommand(ProduceAsync);
        private IAsyncRelayCommand? produce;
        /// <summary>在发起生产时固定插件实例，避免异步操作完成后更新其他配置的状态。</summary>
        public async Task ProduceAsync()
        {
            if (PluginConfigSelectedItem is not { } plugin)
                return;

            var snapshot = plugin.ConnectionSnapshot();
            GlobalConfigModel.param.SetBasics(new MqPluginOperateModel());
            if ((await DialogHost.Show(GlobalConfigModel.param, GlobalConfigModel.DialogHostTag))?.ToBool() == true)
            {
                if (GlobalConfigModel.param.GetBasics() is not MqPluginOperateModel model)
                    return;

                if (!await CanTestAsync(plugin, snapshot)) return;
                OperateResult result = await snapshot.TestProduceAsync(model.Topic, model.Content?.ToString() ?? string.Empty);
                if (result.Status)
                    PluginHandlerCore.ApplyVerification(GlobalConfigModel.PluginDict, plugin, snapshot.Param, true);
                await Windows.Controls.message.MessageBox.Show($"{App.Translate("生产")}{(result.Status ? App.Translate("成功") : App.Translate("失败") + $":{result.Message}")}", App.Translate("结果"), Windows.Controls.@enum.MessageBoxButton.OK, result.Status ? Windows.Controls.@enum.MessageBoxImage.Information : Windows.Controls.@enum.MessageBoxImage.Error);
            }
        }

        /// <summary>拒绝在旧对话框上执行已换参或移除的配置，避免把操作发往用户未确认的目标。</summary>
        private static async Task<bool> CanTestAsync(PluginConfigModel plugin, PluginConfigModel snapshot)
        {
            if (PluginHandlerCore.IsCurrent(GlobalConfigModel.PluginDict, plugin, snapshot.Param)) return true;
            await MessageBox.Show(App.Translate("配置已被修改，请重新打开编辑窗口"), App.Translate("温馨提示"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        #endregion

        #region 方法
        /// <summary>
        /// 初始化
        /// </summary>
        /// <returns></returns>
        private Task InitAsync()
        {
            //设置默认选项
            ComboBoxItemsSource.Add(new(PluginType.Daq.ToString(), PluginType.Daq));
            ComboBoxItemsSource.Add(new(PluginType.Mq.ToString(), PluginType.Mq));
            ComboBoxSelectedItem = ComboBoxItemsSource[0];

            //读取插件列表
            PluginList = PluginHandlerCore.GetPluginUIConfig<ObservableCollection<PluginListModel>>(GlobalConfigModel.UI_PluginListConfigPath) ?? new();
            //读取配置
            if (GlobalConfigModel.PluginDict.Count > 0)
            {
                PluginConfig = new ObservableCollection<PluginConfigModel>(GlobalConfigModel.PluginDict.Values);
            }
            else
            {
                PluginConfig = new();
            }
            return Task.CompletedTask;
        }

        /// <summary>项目导入可能补充插件配置，把新增项反映到已打开的插件配置列表。</summary>
        public void RefreshImportedConfigs()
        {
            var known = PluginConfig.Select(p => p.Guid).ToHashSet(StringComparer.Ordinal);
            foreach (var plugin in GlobalConfigModel.PluginDict.Values.OrderBy(p => p.Index))
                if (known.Add(plugin.Guid)) PluginConfig.Add(plugin);
        }

        /// <summary>组包和 Web API 设置共用保存与回退流程，失效的弹窗不能把改动写入已移除的配置。</summary>
        private async Task SaveOptionsAsync(PluginConfigModel plugin, Action apply, string success)
        {
            if (!ReferenceEquals(plugin.Guid.GetPlugin(), plugin)) return;
            var previous = (plugin.AutoPack, plugin.WebApi, plugin.Time);
            apply();
            plugin.Time = DateTime.Now;
            if (await SavePluginConfigAsync(() => (plugin.AutoPack, plugin.WebApi, plugin.Time) = previous))
                await MessageBox.Show(success, App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>在同一次界面调度中提交清单或回滚参数，清单提交完成后再异步刷新引用。</summary>
        /// <param name="rollback">清单未写入时恢复对应的参数和内存状态。</param>
        /// <param name="committed">清单写入后再执行的界面更新和旧文件清理。</param>
        /// <returns>清单写入及项目同步是否全部成功。</returns>
        private static async Task<bool> SavePluginConfigAsync(Action rollback, Action? committed = null)
        {
            try
            {
                PluginHandlerCore.SavePluginUIConfig(new ObservableCollection<PluginConfigModel>(
                    GlobalConfigModel.PluginDict.Values.OrderBy(p => p.Index)), GlobalConfigModel.UI_PluginConfigPath);
            }
            catch (Exception ex)
            {
                Snet.Log.LogHelper.Error(ex.Message, nameof(PluginSettingsModel), ex);
                try { rollback(); }
                catch (Exception error) { Snet.Log.LogHelper.Error(error.Message, nameof(PluginSettingsModel), error); }
                await MessageBox.Show(App.Translate("插件配置写入失败"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            // 清单已持久化，不因后续清理或项目保存异常撤销已提交配置。
            try { committed?.Invoke(); }
            catch (Exception ex)
            {
                Snet.Log.LogHelper.Error(ex.Message, nameof(PluginSettingsModel), ex);
                await MessageBox.Show(ex.Message, App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            try
            {
                await ProjectHandler.RefreshBindingsAsync();
                return true;
            }
            catch (Exception ex)
            {
                Snet.Log.LogHelper.Error(ex.Message, nameof(PluginSettingsModel), ex);
                await MessageBox.Show(App.Translate("项目配置写入失败，请检查磁盘和文件占用情况"), App.Translate("温馨提示"), MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        #endregion

    }
}
