using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;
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

    /// <summary>只复用空快照。重入时临时借用另一份快照，最终字符串可安全共享给各个转发目标。</summary>
    /// <param name="sn">本次发送的设备路径和地址标识，或采样的原始 SN。</param>
    /// <param name="sample">当前采样，读取顺序与 SDK 的 GetSimplify 保持一致。</param>
    internal static string Serialize(string sn, AddressValue sample)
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
            payload.VAL = MqSimplifiedValueConverter.Prepare(sample.ResultValue);
            payload.Msg = sample.Message;
            payload.Ts = sample.Time.Ticks;
            payload.DT = sample.AddressDataType;
            return payload.ToJson(true);
        }
        finally
        {
            payload.SN = payload.Add = payload.Msg = null;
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
