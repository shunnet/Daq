using CommunityToolkit.Mvvm.Input;
using Snet.Iot.Daq.Core.@interface;
using Snet.Model.data;
using Snet.Model.@event;
using SQLite;
using System.ComponentModel;

namespace Snet.Iot.Daq.Core.data
{
    /// <summary>
    /// 地址的模型
    /// </summary>
    public class AddressModelCore : DaqPluginOperateModel.ReadModel, IAddressModel
    {
        /// <summary>
        /// 信息传递包装器异步<br/>
        /// 包含事件委托，序列化会循环引用或报错，必须忽略
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        private EventingWrapperAsync<EventInfoResult> OnInfoEventWrapperAsync;

        /// <inheritdoc/>
        public event EventHandlerAsync<EventInfoResult> OnInfoEventAsync
        {
            add => OnInfoEventWrapperAsync.AddHandler(value);
            remove => OnInfoEventWrapperAsync.RemoveHandler(value);
        }
        /// <inheritdoc/>
        public async Task OnInfoEventHandlerAsync(object? sender, EventInfoResult e)
        {
            await OnInfoEventWrapperAsync.InvokeAsync(sender, e);
        }

        /// <inheritdoc/>
        [PrimaryKey, AutoIncrement]
        [Browsable(false)]
        [Description("序号")]
        [System.Text.Json.Serialization.JsonIgnore]
        public int Index
        {
            get => GetBoundValue<int>();
            set => SetBoundValue(value);
        }

        /// <inheritdoc/>
        [Description("唯一标识")]
        [Browsable(false)]
        public string Guid { get; set; } = System.Guid.NewGuid().ToString();

        /// <summary>最近一次用于 MQ 的完整 SN。只保存一个不可变字符串，不持有设备、采样或连接。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        private string? _forwardingSn;

        /// <summary>
        /// 运行时以点位快照为单位复用路径和 Guid 的拼接结果。调试或共享地址可能同时用于不同设备，
        /// 必须按本次路径和标识完整核对，返回本次读取或创建的局部值，不能回读可能已被其他线程替换的缓存。
        /// </summary>
        /// <param name="prefix">转义并带层级分隔符的完整设备路径。</param>
        /// <returns>与直接拼接设备路径及当前地址标识完全一致的 SN。</returns>
        internal string ForwardingSn(string prefix)
        {
            var id = Guid ?? string.Empty;
            var cached = Volatile.Read(ref _forwardingSn);
            if (cached is not null && cached.Length == prefix.Length + id.Length &&
                cached.StartsWith(prefix, StringComparison.Ordinal) && cached.EndsWith(id, StringComparison.Ordinal))
                return cached;

            var sn = prefix + id;
            Volatile.Write(ref _forwardingSn, sn);
            return sn;
        }

        /// <inheritdoc/>
        [Description("别名")]
        [Indexed(Unique = true)]
        public string AnotherName
        {
            get => GetBoundValue<string>();
            set => SetBoundValue(value);
        }

        /// <inheritdoc/>
        [Description("描述")]
        public string Describe
        {
            get => GetBoundValue<string>();
            set => SetBoundValue(value);
        }

        /// <inheritdoc/>
        [Description("数据传输主题")]
        public string Topic
        {
            get => GetBoundValue<string>();
            set => SetBoundValue(value);
        }

        /// <inheritdoc/>
        [Description("数据传输精简值")]
        public bool SimplifyValue
        {
            get => GetBoundValue<bool>();
            set => SetBoundValue(value);
        }

        /// <summary>
        /// 扩展参数
        /// </summary>
        /// [InputFilePath(".json", "json files (*.json)|*.json")]  选择文件路径的输入框
        /// [Height(200, 80, double.NaN)]
        [Description("扩展参数")]
        public virtual string? ExpandParam
        {
            get => GetBoundValue<string?>();
            set => SetBoundValue(value);
        }

        /// <inheritdoc/>
        [Browsable(false)]
        [Description("最后更新时间")]
        public DateTime Time
        {
            get => _time;
            set => SetProperty(ref _time, value);
        }
        [System.Text.Json.Serialization.JsonIgnore]
        private DateTime _time = DateTime.Now;

        /// <inheritdoc/>
        [Browsable(false)]
        [SQLite.Ignore]
        [System.Text.Json.Serialization.JsonIgnore]
        [Description("选中")]
        public bool IsSelected
        {
            get => GetProperty(() => IsSelected);
            set => SetProperty(() => IsSelected, value);
        }

        /// <inheritdoc/>
        [Browsable(false)]
        [SQLite.Ignore]
        [System.Text.Json.Serialization.JsonIgnore]
        public IAsyncRelayCommand Update
        {
            get => update ??= new AsyncRelayCommand(UpdateAsync);
            set => SetProperty(ref update, value);
        }
        private IAsyncRelayCommand? update;

        /// <inheritdoc/>
        public virtual Task UpdateAsync() => Task.CompletedTask;

        /// <inheritdoc/>
        public virtual void Revoke(int index) { }

        /// <inheritdoc/>
        public AddressDetails Convert()
        {
            AddressDetails address = new AddressDetails(Address, Type, Length, EncodingType);
            address.AddressAnotherName = AnotherName;
            // 编辑器清空输入框会产生空字符串；空白表示未启用扩展解析。
            address.AddressExtendParam = string.IsNullOrWhiteSpace(ExpandParam) ? null : ExpandParam;
            address.AddressDescribe = Describe;
            address.SN = Guid;
            return address;
        }

    }
}
