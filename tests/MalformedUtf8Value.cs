using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.Tests;

/// <summary>自定义插件值同时充当自己的 JSON 转换器，模拟插件绕过写入校验并输出非法 UTF-8 的情况。</summary>
[JsonConverter(typeof(MalformedUtf8Value))]
internal sealed class MalformedUtf8Value : JsonConverter<MalformedUtf8Value>
{
    /// <summary>本测试只覆盖发送。接收方不应读到此值。</summary>
    public override MalformedUtf8Value Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException();

    /// <summary>引号内为非法的 UTF-8 字节，正常的序列化器不会生成这种报文。</summary>
    public override void Write(Utf8JsonWriter writer, MalformedUtf8Value value, JsonSerializerOptions options)
        => writer.WriteRawValue(new byte[] { 0x22, 0xff, 0x22 }, skipInputValidation: true);
}
