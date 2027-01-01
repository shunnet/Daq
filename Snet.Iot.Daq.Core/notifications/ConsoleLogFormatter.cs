namespace Snet.Iot.Daq.Core.notifications;

/// <summary>控制台消息格式及编辑器高亮词表。两端共享日志语义，控件和浏览器分别负责渲染。</summary>
public static class ConsoleLogFormatter
{
    /// <summary>按完整标记或单词匹配的颜色。关键字不区分大小写，驱动原文保持不变。</summary>
    public static IReadOnlyDictionary<string, string> Colors { get; } = CreateColors();

    /// <summary>给一条消息加上级别与发生时间。多行正文只在首行显示前缀。</summary>
    public static string Format(DateTime time, string message, string level = "Info") =>
        $"[ {level} ] {time} : {message}";

    /// <summary>服务事件在首行展示来源和状态，下一行保留驱动原始 JSON 的缩进。</summary>
    public static string Service(string source, bool success, string json) =>
        $"[ {source} ] {(success ? "TRUE" : "FALSE")}\r\n{json}";

    /// <summary>按颜色分组注册，防止重复的关键字在不同端被覆盖为不同颜色。</summary>
    private static IReadOnlyDictionary<string, string> CreateColors()
    {
        var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string color, params ReadOnlySpan<string> words)
        {
            foreach (string word in words)
                colors.Add(word, color);
        }

        Add("#4CAF50", "[ Info ]", "TRUE", "SUCCESS", "[OK]", "Produce success");
        Add("#F44336", "[ Error ]", "异常", "Exception", "FALSE", "FAILURE", "[ZIP FAIL]", "解包失败", "插件尚未加载",
            "地址自动组包失败", "下载失败", "Download failed", "删除目录失败");
        Add("#2196F3", "[ Mq ]", "[ Daq ]", "[ MqttService ]", "[ OpcUaService ]", "[ MqttServiceOperate ]",
            "[ OpcUaServiceOperate ]");
        Add("#FBC31D", ">", "<");
        Add("#00BCD4", "On", "OnAsync", "Off", "OffAsync", "Read", "ReadAsync", "Write", "WriteAsync",
            "Send", "SendAsync", "SendWait", "SendWaitAsync", "Subscribe", "SubscribeAsync", "UnSubscribe",
            "UnSubscribeAsync", "Produce", "ProduceAsync", "Consume", "ConsumeAsync", "UnConsume",
            "UnConsumeAsync", "LogOperateSet", "LogOperateSetAsync", "LogOperateGet", "LogOperateGetAsync",
            "GetNodeID", "GetAllNode", "GetNodeIconType", "DetailedReadAllNodeData", "GetAccessLevel",
            "TypeConvert", "GetNodeValueType", "WAOn", "WAOnAsync", "WAOff", "WAOffAsync", "WAStatus",
            "WAStatusAsync", "WARequestExample", "WARequestExampleAsync", "GetLanguageValue",
            "GetLanguageValueAsync", "GetLanguage", "GetLanguageAsync", "SetLanguage", "SetLanguageAsync",
            "Remove", "RemoveAsync", "GetStatus", "GetStatusAsync", "CreateInstance", "CreateInstanceAsync",
            "GetBaseObject", "GetBaseObjectAsync", "CloneThis", "CloneThisAsync", "UpdateArgs",
            "UpdateArgsAsync", "GetBasicsArgs", "GetBasicsArgsAsync", "GetArgs", "GetArgsAsync",
            "GetAutoAllocatingArgs", "GetAutoAllocatingArgsAsync", "ExistsAutoAllocatingArgs",
            "ExistsAutoAllocatingArgsAsync", "Packer", "PackerAsync", "UnPacker", "UnPackerAsync", "[ZIP]");
        Add("#FF9800", "[SingleInstance]", "exceed limit value", "下载已被取消", "Download canceled", "[ Warn ]");
        Add("#9C27B0", "[ UaSyncChannelDataEventAsync ]", "[ DataSyncChannelDataEventAsync ]");
        Add("#607D8B", "set event");
        Add("#3F51B5", "Snet.Mqtt", "Snet.Kafka", "Snet.RabbitMQ", "Snet.Netty", "Snet.NetMQ",
            "Snet.AllenBradley", "Snet.Beckhoff", "Snet.DB", "Snet.Delta", "Snet.Fatek", "Snet.Fuji",
            "Snet.GE", "Snet.Inovance", "Snet.Invt", "Snet.Keyence", "Snet.LSis", "Snet.MegMeet",
            "Snet.Mitsubishi", "Snet.Modbus", "Snet.Opc", "Snet.Panasonic", "Snet.PQDIF", "Snet.Siemens",
            "Snet.Omron", "Snet.Sim", "Snet.TEP", "Snet.Toyota", "Snet.Vigor", "Snet.WeCon", "Snet.XinJE",
            "Snet.Yamatake", "Snet.Yaskawa", "Snet.Yokogawa", "Snet.Freedom", "Snet.RKC", "Snet.Turck",
            "Snet.Fanuc", "Snet.OrientalMotor", "Snet.Kossi", "Snet.YuDian");
        return colors.AsReadOnly();
    }
}
