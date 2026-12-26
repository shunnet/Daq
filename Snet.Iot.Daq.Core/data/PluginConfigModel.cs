using Snet.Core.handler;
using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.Core.mvvm;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@event;

namespace Snet.Iot.Daq.Core.data
{
    /// <summary>
    /// 插件配置模型
    /// </summary>
    public class PluginConfigModel : BindNotify
    {
        /// <summary>
        /// 信息事件
        /// </summary>
        public event EventHandlerAsync<EventInfoResult> OnInfoEventAsync
        {
            add => OnInfoEventWrapperAsync.AddHandler(value);
            remove => OnInfoEventWrapperAsync.RemoveHandler(value);
        }
        /// <summary>
        /// 信息传递包装器异步<br/>
        /// 包含事件委托，序列化会循环引用或报错，必须忽略
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        private EventingWrapperAsync<EventInfoResult> OnInfoEventWrapperAsync;
        /// <summary>
        /// 异步消息源传递
        /// </summary>
        /// <param name="sender">自身对象</param>
        /// <param name="e">事件结果</param>
        public async Task OnInfoEventHandlerAsync(object? sender, EventInfoResult e)
        {
            await OnInfoEventWrapperAsync.InvokeAsync(sender, e);
        }

        /// <summary>
        /// 构造函数
        /// </summary>
        public PluginConfigModel()
        {
            Status = false;
        }
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="index">序号</param>
        /// <param name="status">状态</param>
        /// <param name="sn">唯一标识符</param>
        /// <param name="type">类型</param>
        /// <param name="name">名称</param>
        /// <param name="time">最后更新时间</param>
        /// <param name="param">参数</param>
        /// <param name="configPath">配置文件路径</param>
        public PluginConfigModel(int index, bool status, string sn, PluginType type, string name, DateTime time, string param, string configPath)
        {
            Index = index;
            Status = status;
            SN = sn;
            Type = type;
            Time = time;
            Name = name;
            Param = param;
            ConfigPath = configPath;
        }

        /// <summary>
        /// 唯一标识
        /// </summary>
        public string Guid { get; set; } = System.Guid.NewGuid().ToString();

        /// <summary>
        /// 序号
        /// </summary>
        public int Index
        {
            get => GetProperty(() => Index);
            set => SetProperty(() => Index, value);
        }

        /// <summary>
        /// 状态
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public bool Status
        {
            get => GetProperty(() => Status);
            set
            {
                var status = value ? "正常" : "异常";
                StatusMessage = Core.LanguageOperate.GetLanguageValue(status) ?? status;
                SetProperty(() => Status, value);
            }
        }

        /// <summary>
        /// 状态消息
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }
        private string _statusMessage = string.Empty;

        /// <summary>
        /// 唯一标识符
        /// </summary>
        public string SN
        {
            get => GetProperty(() => SN);
            set => SetProperty(() => SN, value, () => OnPropertyChanged(nameof(DisplaySn)));
        }

        /// <summary>
        /// 类型
        /// </summary>
        public PluginType Type
        {
            get => GetProperty(() => Type);
            set => SetProperty(() => Type, value);
        }


        /// <summary>
        /// 配置名称
        /// </summary>
        public string Name
        {
            get => GetProperty(() => Name);
            set => SetProperty(() => Name, value);
        }

        /// <summary>
        /// 最后更新时间
        /// </summary>
        public DateTime Time
        {
            get => GetProperty(() => Time);
            set => SetProperty(() => Time, value);
        }

        /// <summary>
        /// 配置路径
        /// </summary>
        public string ConfigPath { get; set; } = string.Empty;

        /// <summary>
        /// 参数
        /// </summary>
        public string Param
        {
            get => field;
            set
            {
                if (field == value) return;
                field = value;
                // 只在参数变化时提取标识，避免界面或图谱反复解析同一份 JSON。
                _parameterSn = ExtractSnFromParam(value);
                OnPropertyChanged(nameof(DisplaySn));
            }
        } = string.Empty;

        /// <summary>当前参数快照解析出的标识，旧配置可能没有可用的 SN。</summary>
        private string? _parameterSn;

        /// <summary>
        /// webapi数据
        /// </summary>
        public WAModel? WebApi
        {
            get => _webApi;
            set => SetProperty(ref _webApi, value);
        }
        private WAModel? _webApi;

        /// <summary>
        /// 自动组包数据
        /// </summary>
        public AddressAutoPackModel? AutoPack
        {
            get => _autoPack;
            set => SetProperty(ref _autoPack, value);
        }
        private AddressAutoPackModel? _autoPack;

        /// <summary>
        /// 修改本地参数配置：将当前参数写入到本地配置文件。
        /// </summary>
        /// <returns>是否修改成功</returns>
        public bool UpdateLocalConfig() => WriteLocalConfig(overwrite: true);

        /// <summary>新增配置时禁止覆盖其他请求已创建的同名文件，消除检查与写入之间的竞争。</summary>
        public bool CreateLocalConfig() => WriteLocalConfig(overwrite: false);

        /// <summary>仅提交完整参数文件，失败由调用方回滚配置列表和绑定对象。</summary>
        private bool WriteLocalConfig(bool overwrite)
        {
            try
            {
                if (!TryResolveConfigFilePath(ConfigPath, SN, out var path))
                    throw new InvalidDataException($"非法的插件配置文件名：{SN}");
                ProjectHandlerCore.WriteConfigFile(path, Param, overwrite);
                return true;
            }
            catch (Exception ex)
            {
                Snet.Log.LogHelper.Error($"插件配置写入失败：{SN}，{ex.Message}", "PluginConfigModel", ex);
                return false;
            }
        }

        /// <summary>界面使用的设备标识。参数中的 SN 可以含点号，旧配置缺少参数时才从文件名提取。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public string DisplaySn => GetObjSn();

        /// <summary>获取当前设备标识，供项目树、图谱与配置列表共用。</summary>
        public string GetObjSn()
        {
            var raw = _parameterSn;
            return string.IsNullOrWhiteSpace(raw) ? PluginHandlerCore.PluginFileNameToSN(SN ?? string.Empty, Type) : raw;
        }

        /// <summary>从参数 JSON 顶层读取字符串或数字 SN，兼容大小写不同的字段名和历史空参数。</summary>
        public static string? ExtractSnFromParam(string? param)
        {
            if (string.IsNullOrWhiteSpace(param)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(param);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("SN", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind is System.Text.Json.JsonValueKind.String or System.Text.Json.JsonValueKind.Number)
                        return prop.Value.ToString();
                }
            }
            catch (System.Text.Json.JsonException) { /* 旧参数可能不是 JSON，保留文件名回退。 */ }
            return null;
        }

        /// <summary>使用清单声明的单个 SN 占位符，避免把外部清单当作任意格式化表达式执行。</summary>
        public static string BuildConfigFileName(string? format, string sn) =>
            format?.Contains("{0}", StringComparison.Ordinal) == true ? format.Replace("{0}", sn) : sn;

        /// <summary>修改时优先保留现有前缀和后缀，不再对命名空间、类名和协议名做全局替换。</summary>
        public string GetConfigFileName(string newSn, string? format)
        {
            var original = GetObjSn();
            if (string.Equals(original, newSn, StringComparison.Ordinal)) return SN;
            return ReplaceIdentifier(newSn, original) ?? BuildConfigFileName(format, newSn);
        }

        /// <summary>兼容传入完整文件名和只传原始标识的调用方；不匹配的历史文件交由模板重建。</summary>
        private string? ReplaceIdentifier(string newSn, string oldSn)
        {
            if (string.IsNullOrWhiteSpace(newSn) || string.IsNullOrWhiteSpace(oldSn)) return null;
            if (string.Equals(SN, oldSn, StringComparison.Ordinal)) return newSn;
            string suffix = $".{Type}.Config.json";
            string tail = oldSn + suffix;
            int start = SN.Length - tail.Length;
            if (start < 0 || (start > 0 && SN[start - 1] != '.') || !SN.EndsWith(tail, StringComparison.Ordinal)) return null;
            return SN[..start] + newSn + suffix;
        }

        /// <summary>只在 Windows 上将大小写不同的同一路径视为原文件。</summary>
        private static StringComparison FileComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// 检查文件修改或重命名的合法性
        /// </summary>
        /// <param name="newSn">新的SN</param>
        /// <param name="oldSn">旧的SN</param>
        /// <returns>返回 true 表示校验通过（无冲突）；返回 false 表示文件名已存在（有冲突）</returns>
        public bool Check(string newSn, string oldSn)
        {
            var newFileName = ReplaceIdentifier(newSn, oldSn);
            return newFileName is not null && TryResolveConfigFilePath(ConfigPath, newFileName, out var newPath)
                && (string.Equals(SN, newFileName, FileComparison) || !File.Exists(newPath));
        }

        /// <summary>
        /// 更新SN与文件名称<br/>
        /// 先写新文件、成功后删除旧文件，避免删除后写入失败导致配置丢失
        /// </summary>
        /// <param name="newSn">新的SN</param>
        /// <param name="oldSn">旧的SN</param>
        /// <returns>更新状态</returns>
        public bool UpdateSnAndFileName(string newSn, string oldSn)
        {
            string oldFileName = SN;
            var newFileName = ReplaceIdentifier(newSn, oldSn);

            if (newFileName is null || !TryResolveConfigFilePath(ConfigPath, oldFileName, out var oldPath) ||
                !TryResolveConfigFilePath(ConfigPath, newFileName, out _))
            {
                return false;
            }

            bool sameFile = string.Equals(oldFileName, newFileName, FileComparison);
            SN = newFileName;
            if (!WriteLocalConfig(overwrite: sameFile))
            {
                // 写入失败：回滚文件名，保留旧配置
                SN = oldFileName;
                return false;
            }

            if (!sameFile)
            {
                try
                {
                    File.Delete(oldPath);
                }
                catch (Exception ex)
                {
                    // 旧文件删除失败不影响新配置，仅记录（命名参数消除泛型重载二义性）
                    Snet.Log.LogHelper.Warning(message: $"旧插件配置删除失败：{oldFileName}，{ex.Message}", foldername: "PluginConfigModel");
                }
            }
            return true;
        }

        /// <summary>验证配置文件名并解析到指定目录，禁止绝对路径和目录穿越。</summary>
        public static bool TryResolveConfigFilePath(string configPath, string fileName, out string path)
        {
            path = string.Empty;
            if (string.IsNullOrWhiteSpace(configPath) || string.IsNullOrWhiteSpace(fileName) ||
                Path.IsPathRooted(fileName) || fileName is "." or ".." ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
            {
                return false;
            }

            try
            {
                var root = Path.GetFullPath(configPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var candidate = Path.GetFullPath(Path.Combine(root, fileName));
                if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                path = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
