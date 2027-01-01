using Snet.Core.plugin;
using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Model.@interface;
using Snet.Utility;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;

namespace Snet.Iot.Daq.Core.handler
{
    /// <summary>
    /// 插件参数处理类<br/>
    /// 负责插件的加载、移除、实例化、参数转换、状态验证、配置读写等核心操作。
    /// 内部使用 ConcurrentDictionary 缓存程序集类型和实例，支持线程安全的并发访问。
    /// </summary>
    public static class PluginHandlerCore
    {
        /// <summary>
        /// 插件操作核心实例
        /// </summary>
        public static readonly PluginOperate PluginOperate = PluginOperate.Instance(typeof(PluginHandlerCore).Name);

        /// <summary>两端安装、热更新和移除共用的进程内异步门；必须在确认后获取并在 finally 中释放，不等待用户对话框。</summary>
        public static SemaphoreSlim MutationGate { get; } = new(1, 1);

        /// <summary>复制建立连接所需的身份与参数，防止测试窗口或运行中的转发连接在后台改用新配置。</summary>
        /// <param name="config">打开测试窗口或创建转发器时选中的配置。</param>
        /// <returns>独立的连接配置，不复制界面状态、事件订阅及文件路径。</returns>
        public static PluginConfigModel ConnectionSnapshot(this PluginConfigModel config) => new()
        {
            Guid = config.Guid,
            SN = config.SN,
            Name = config.Name,
            Type = config.Type,
            Param = config.Param
        };

        /// <summary>确认发起操作的配置未被删除、替换或修改参数。相同 Guid 的新实例也需要重新确认。</summary>
        /// <param name="plugins">宿主的当前配置清单。</param>
        /// <param name="item">打开操作窗口时的原始实例。</param>
        /// <param name="parameter">操作所使用的连接参数。</param>
        public static bool IsCurrent(IReadOnlyDictionary<string, PluginConfigModel> plugins, PluginConfigModel item,
            string parameter) => plugins.TryGetValue(item.Guid, out var current) && ReferenceEquals(current, item)
                && item.Param == parameter;

        /// <summary>
        /// 异步验证结束后按实例和入参确认结果仍有效。调用方在界面线程或配置写入锁内提交，
        /// 不持锁等待驱动响应；过期、未变化和已更新三种结果应分别处理。
        /// </summary>
        /// <param name="plugins">当前宿主中仍然有效的配置清单。</param>
        /// <param name="item">发起验证时的配置实例。</param>
        /// <param name="parameter">实际传给驱动的参数快照。</param>
        /// <param name="status">本次验证的结果。</param>
        /// <returns>已过期返回空；其余情况返回是否需要通知状态变化。</returns>
        public static bool? ApplyVerification(IReadOnlyDictionary<string, PluginConfigModel> plugins,
            PluginConfigModel item, string parameter, bool status)
        {
            if (!IsCurrent(plugins, item, parameter)) return null;
            if (item.Status == status) return false;
            item.Status = status;
            return true;
        }

        /// <summary>使用独立加载器探测插件接口，避免覆盖正式运行时的注册；探测完毕卸载临时实例，只返回元数据。</summary>
        /// <param name="path">已完整验证及解压的独占暂存目录。</param>
        /// <param name="interfaceName">预期的插件接口完整名称。</param>
        /// <param name="token">取消加载的令牌。</param>
        /// <returns>可安装的插件元数据；参数对象不返回，避免保留临时加载上下文。</returns>
        /// <remarks>探测会构造插件实例，因此压缩包必须来自管理员信任的来源；独立加载器隔离注册，不是代码执行沙箱。</remarks>
        public static async Task<List<(PluginModel Model, object? Param)>> ProbePluginAsync(
            string path, string interfaceName, CancellationToken token = default)
        {
            await using var probe = new PluginOperate("probe-" + Guid.NewGuid().ToString("N"));
            var discovered = await probe.InitPluginAsync(path, interfaceName, token).ConfigureAwait(false);
            return discovered.Select(item => (item.Model, (object?)null)).ToList();
        }

        /// <summary>
        /// 保存插件配置列表到本地 JSON 文件
        /// </summary>
        /// <param name="data">插件配置集合</param>
        /// <param name="path">保存路径</param>
        public static void SavePluginUIConfig(ObservableCollection<PluginConfigModel> data, string path)
        {
            ProjectHandlerCore.WriteConfigFile(path, data.ToJson(true));
        }

        /// <summary>
        /// 保存插件列表配置到本地 JSON 文件
        /// </summary>
        /// <param name="data">插件列表集合</param>
        /// <param name="path">保存路径</param>
        public static void SavePluginUIConfig(ObservableCollection<PluginListModel> data, string path)
        {
            ProjectHandlerCore.WriteConfigFile(path, data.ToJson(true));
        }

        /// <summary>
        /// 从本地 JSON 文件加载插件界面配置<br/>
        /// 文件不存在时返回默认值
        /// </summary>
        /// <typeparam name="T">反序列化目标类型</typeparam>
        /// <param name="filePath">配置文件路径</param>
        /// <returns>反序列化后的对象，文件不存在或反序列化失败时返回 default</returns>
        public static T? GetPluginUIConfig<T>(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return default;
            }
            string json = FileHandler.FileToString(filePath);
            return json.ToJsonEntity<T>();
        }

        /// <summary>每轮设备同步只解析一次插件清单，按插件类名复用版本。重复名称保持原有的首项优先顺序。</summary>
        /// <param name="filePath">当前宿主的 PluginList.json 完整路径。</param>
        /// <returns>独立于配置对象的只读版本索引，清单缺失时为空。</returns>
        public static IReadOnlyDictionary<string, string> GetPluginVersions(string filePath)
            => CreateDaqVersionIndex(GetPluginUIConfig<List<PluginListModel>>(filePath) ?? []);

        /// <summary>按采集插件名称构造控制台版本索引，避免同名消息插件覆盖设备版本。</summary>
        /// <param name="plugins">宿主已加载的插件清单，顺序决定同名采集插件的优先级。</param>
        /// <returns>当前刷新独占的版本快照，忽略空项、空名称和非采集插件。</returns>
        public static IReadOnlyDictionary<string, string> CreateDaqVersionIndex(IEnumerable<PluginListModel> plugins)
        {
            var versions = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            foreach (var plugin in plugins)
                if (plugin?.Type == PluginType.Daq && !string.IsNullOrWhiteSpace(plugin.Name))
                    versions.TryAdd(plugin.Name, plugin.Version ?? "-");
            return versions;
        }

        /// <summary>
        /// 从插件文件名提取设备 SN 码<br/>
        /// 例如 "Namespace.ClassName.MySN.Daq.Config.json" → "MySN"
        /// </summary>
        /// <param name="fileName">插件配置文件名</param>
        /// <param name="type">插件类型（Daq/Mq）</param>
        /// <returns>提取的 SN 码字符串</returns>
        public static string PluginFileNameToSN(string fileName, PluginType type)
        {
            string newData = fileName.Replace($".{type.ToString()}.Config.json", string.Empty);
            return newData.Split('.').LastOrDefault() ?? string.Empty;
        }

        /// <summary>
        /// 通过插件配置创建新的设备实例<br/>
        /// 从 IOC 容器中获取缓存的基础实例，调用其 CreateInstanceAsync 方法创建新连接
        /// </summary>
        /// <typeparam name="T">目标接口类型（IDaq 或 IMq）</typeparam>
        /// <param name="plugin">插件配置信息，包含类名和连接参数</param>
        /// <returns>新创建的实例，失败时返回 default</returns>
        public static async Task<T?> CreateNewObjectAsync<T>(this PluginConfigModel plugin)
            => await PluginOperate.CreateAsync<T>(plugin.Name, plugin.Param, plugin.Type);

        /// <summary>
        /// 测试生产消息<br/>
        /// 创建临时 MQ 实例进行单次消息生产测试，完成后释放资源。
        /// 使用 try/finally 确保资源可靠释放，即使发生异常也不会泄漏连接。
        /// </summary>
        /// <param name="plugin">传输插件配置信息</param>
        /// <param name="topic">消息主题</param>
        /// <param name="content">消息内容</param>
        /// <returns>操作结果，包含生产成功/失败状态</returns>
        public static async Task<OperateResult> TestProduceAsync(this PluginConfigModel plugin, string topic, string content)
        {
            return await ExecuteTestAsync(await plugin.CreateNewObjectAsync<IMq>(), "Failed to create MQ instance",
                mq => mq.ProduceAsync(topic, content));
        }


        /// <summary>
        /// 测试读取地址数据<br/>
        /// 创建临时 DAQ 实例进行单次地址读取测试，完成后释放资源。
        /// 使用 try/finally 确保资源可靠释放。
        /// </summary>
        /// <param name="model">地址模型，包含地址信息和数据类型</param>
        /// <param name="plugin">采集插件配置信息</param>
        /// <returns>操作结果，成功时 ResultData 包含读取到的数据</returns>
        public static async Task<OperateResult> TestReadAddressAsync(this IAddressModel model, PluginConfigModel plugin)
        {
            return await ExecuteTestAsync(await plugin.CreateNewObjectAsync<IDaq>(), "Failed to create DAQ instance",
                daq => model.Convert() is { } address
                    ? daq.ReadAsync(new Address { AddressArray = [address] })
                    : Task.FromResult(OperateResult.CreateFailureResult("地址转换失败")));
        }

        /// <summary>
        /// 测试写入地址数据<br/>
        /// 创建临时 DAQ 实例进行单次地址写入测试，完成后释放资源。
        /// 使用 try/finally 确保资源可靠释放。
        /// </summary>
        /// <param name="model">地址模型，包含目标地址信息</param>
        /// <param name="plugin">采集插件配置信息</param>
        /// <param name="write">待写入的数据模型</param>
        /// <returns>操作结果，包含写入成功/失败状态</returns>
        public static async Task<OperateResult> TestWriteAddressAsync(this IAddressModel model, PluginConfigModel plugin, WriteModel write)
        {
            return await ExecuteTestAsync(await plugin.CreateNewObjectAsync<IDaq>(), "Failed to create DAQ instance",
                daq => daq.WriteAsync(new ConcurrentDictionary<string, WriteModel> { [model.Address] = write }));
        }

        /// <summary>
        /// 测试数据传输<br/>
        /// 创建临时 MQ 实例进行单次数据传输测试，完成后释放资源。
        /// 使用 try/finally 确保资源可靠释放。
        /// </summary>
        /// <param name="address">地址模型，包含主题、精简值设置等</param>
        /// <param name="plugin">传输插件配置信息</param>
        /// <param name="data">待传输的地址值数据</param>
        /// <param name="deviceSnPrefix">项目详情测试使用的设备 SN 路径前缀；通用插件测试可省略。</param>
        /// <returns>操作结果，包含传输成功/失败状态</returns>
        public static async Task<OperateResult> TestTransmitDataAsync(this IAddressModel address, PluginConfigModel plugin,
            AddressValue data, string? deviceSnPrefix = null)
        {
            return await ExecuteTestAsync(await plugin.CreateNewObjectAsync<IMq>(), "Failed to create MQ instance",
                mq => MqHandler.ProduceValueAsync(mq, address, data, deviceSnPrefix));
        }

        /// <summary>
        /// 统一管理插件测试使用的临时连接。仅在可用时执行业务操作，断开失败时仍由异步释放处理剩余资源。
        /// </summary>
        /// <typeparam name="T">采集或传输插件接口。</typeparam>
        /// <param name="instance">本次测试独占的临时实例。</param>
        /// <param name="creationFailure">无法创建实例时返回的提示。</param>
        /// <param name="action">在已连接的插件上执行的单次测试。</param>
        /// <returns>连接失败时返回驱动错误，否则返回测试结果。</returns>
        private static async Task<OperateResult> ExecuteTestAsync<T>(T? instance, string creationFailure,
            Func<T, Task<OperateResult>> action) where T : class, IOn, IOff, IStatus, IAsyncDisposable
        {
            if (instance is null) return OperateResult.CreateFailureResult(creationFailure);

            await using (instance)
            {
                try
                {
                    var status = await instance.GetStatusAsync();
                    if (!status.Status) status = await instance.OnAsync();
                    return status.Status ? await action(instance) : status;
                }
                finally
                {
                    await instance.OffAsync();
                }
            }
        }

        /// <summary>
        /// 将 AddressModel 列表批量转换为底层 Address 对象<br/>
        /// 预分配 AddressArray 容量以减少扩容开销
        /// </summary>
        /// <param name="models">地址模型集合</param>
        /// <returns>转换后的 Address 对象，包含所有地址详情</returns>
        public static Address AddressConvert(this List<IAddressModel> models)
        {
            Address address = new();
            address.AddressArray = new(models.Count);
            foreach (var item in models)
            {
                address.AddressArray.Add(item.Convert());
            }
            return address;
        }

        /// <summary>
        /// 将单个 AddressModel 转换为底层 Address 对象
        /// </summary>
        /// <param name="models">地址模型</param>
        /// <returns>转换后的 Address 对象，包含单个地址详情</returns>
        public static Address AddressConvert(this IAddressModel models)
        {
            Address address = new();
            address.AddressArray = new() { models.Convert() };
            return address;
        }
    }
}
