using System.Buffers;
using Snet.Utility;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 仅作用于精简消息的 VAL 属性。该字段是紧凑 JSON 的字符串表示，
/// 所以数值和布尔值仍要写入外层字符串，字符串本身则需要保留内层 JSON 引号和转义。
/// </summary>
internal sealed class MqSimplifiedValueConverter : JsonConverter<object>
{
    /// <summary>
    /// 保留可直接格式化的内置数值与布尔值。其余类型按 SDK 生成紧凑 JSON，
    /// 包括有内层引号的字符串、非有限浮点、日期、数组、枚举和插件对象。空值保留 JSON null。
    /// </summary>
    /// <param name="value">采样中未经处理的原始结果。</param>
    internal static object? Prepare(object? value) => value switch
    {
        null or bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal => value,
        double d when double.IsFinite(d) => value,
        float f when float.IsFinite(f) => value,
        _ => value.ToJson()
    };

    /// <summary>本转换器只绑定发送视图，不参与 SDK 模型或接收数据的反序列化。</summary>
    public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException();

    /// <summary>
    /// 内置数值按 JSON 使用的固定区域设置直接写到栈上，数值精度与负零均保留。
    /// 其余值已经由 Prepare 生成内层 JSON，按原样写成外层字符串。null 由外层 JSON 写入器处理。
    /// </summary>
    public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
    {
        if (value is bool flag)
        {
            writer.WriteStringValue(flag ? "true"u8 : "false"u8);
            return;
        }

        if (value is ArrayBufferWriter<byte> bufferValue)
        {
            writer.WriteStringValue(bufferValue.WrittenSpan);
            return;
        }

        if (value is string encoded)
        {
            writer.WriteStringValue(encoded);
            return;
        }

        // 覆盖 decimal 全精度与双精度指数表示。格式化失败仍能回退至完整 SDK 路径。
        Span<byte> buffer = stackalloc byte[64];
        if (value is IUtf8SpanFormattable number && number.TryFormat(buffer, out var written, default, CultureInfo.InvariantCulture))
            writer.WriteStringValue(buffer[..written]);
        else
            writer.WriteStringValue(value.ToJson());
    }
}
