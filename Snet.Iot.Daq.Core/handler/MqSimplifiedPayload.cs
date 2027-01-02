using Snet.Model.data;
using Snet.Model.@enum;
using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 精简消息的发送快照，字段和顺序与 AddressValueSimplify 一致。沿用 SDK 的 JSON 配置、枚举和字符串编码，
/// 由 VAL 转换器直接处理数值和布尔值，省去中间 JSON 字符串。快照仅用于同步序列化。
/// </summary>
internal sealed class MqSimplifiedPayload
{
    /// <summary>只在本线程的同步序列化期间借出。归还前清除引用，避免保留采样和插件对象。</summary>
    [ThreadStatic] private static MqSimplifiedPayload? _spare;

    /// <summary>只在出现字符串或字节数组时创建。缓冲随快照借还，线程重入时不会覆盖外层的 VAL。</summary>
    private ArrayBufferWriter<byte>? _inner;
    private Utf8JsonWriter? _writer;

    /// <summary>
    /// 字符串需要内层引号和 JSON 转义，字节数组需要带引号的 Base64。直接使用 SDK 同款写入器生成
    /// 内层 UTF-8，不先分配中间字符串。大值仍走 SDK，限制每个线程保留的缓冲容量。
    /// </summary>
    /// <param name="value">本次结果，在读取后续诊断字段之前完成内层序列化。</param>
    private object? Prepare(object? value)
    {
        // CLR 允许将 sbyte[] 等数组视作 byte[]，但 SDK 会按实际类型写出数值数组。
        // 只有真正的 byte[] 可以编码为 Base64，否则会改变既有插件的 VAL 内容。
        if (value is not string { Length: <= 1024 } &&
            (value is not byte[] { Length: <= 1024 } || value.GetType() != typeof(byte[])))
            return MqSimplifiedValueConverter.Prepare(value);

        _inner ??= new ArrayBufferWriter<byte>();
        if (_writer is null)
            _writer = new Utf8JsonWriter(_inner, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        else
            _writer.Reset(_inner);
        if (value is string text) _writer.WriteStringValue(text);
        else _writer.WriteBase64StringValue((byte[])value);
        _writer.Flush();
        return _inner;
    }

    /// <summary>只复用空快照。重入时临时借用另一份快照，多目标只共享最终字符串。</summary>
    /// <param name="sn">本次发送的设备路径和地址标识，或采样的原始 SN。</param>
    /// <param name="sample">当前采样，读取顺序与 SDK 的 GetSimplify 保持一致。</param>
    /// <param name="utf8">仅单目标 SDK 字节通路使用独占数组，其他通路共享字符串。</param>
    internal static MqPayload Serialize(string sn, AddressValue sample, bool utf8)
    {
        var payload = _spare ?? new MqSimplifiedPayload();
        _spare = null;
        try
        {
            payload.SN = sn;
            payload.Add = sample.AddressName;
            payload.L = sample.Length;
            payload.ENC = sample.EncodingType;
            payload.Q = sample.Quality;
            // 自定义类型的 JSON 转换器可能在生成内层报文时更新诊断信息，不能提前读取后续字段。
            payload.VAL = payload.Prepare(sample.ResultValue);
            payload.Msg = sample.Message;
            payload.Ts = sample.Time.Ticks;
            payload.DT = sample.AddressDataType;
            return MqPayload.Serialize(payload, utf8);
        }
        finally
        {
            payload.SN = payload.Add = payload.Msg = null;
            payload._inner?.Clear();
            payload.VAL = null;
            _spare = payload;
        }
    }

    /// <summary>消息归属的逻辑地址标识。</summary>
    public string? SN { get; private set; }

    /// <summary>采样点位的原始名称，包含解包子点的实际名称。</summary>
    public string? Add { get; private set; }

    /// <summary>采样数据长度，保留零值。</summary>
    public ushort L { get; private set; }

    /// <summary>采样编码的 SDK 枚举名称，与消息实际使用的传输编码分开。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<EncodingType>))]
    public EncodingType ENC { get; private set; }

    /// <summary>按 SDK 枚举名称传输的采样质量。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<QualityType>))]
    public QualityType Q { get; private set; }

    /// <summary>采样详细信息，空值保留 JSON null。</summary>
    public string? Msg { get; private set; }

    /// <summary>嵌套的紧凑 JSON 字符串，空值保留 JSON null。</summary>
    [JsonConverter(typeof(MqSimplifiedValueConverter))]
    public object? VAL { get; private set; }

    /// <summary>原有采样时间的 Ticks，不进行时区转换。</summary>
    public long Ts { get; private set; }

    /// <summary>逻辑地址数据类型的 SDK 枚举名称。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<DataType>))]
    public DataType DT { get; private set; }
}
