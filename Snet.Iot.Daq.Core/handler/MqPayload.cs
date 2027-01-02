using Snet.Utility;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 一个逻辑点的完整报文。多目标及自定义字符串协议共享只读字符串，
/// 仅单目标且已确认插件使用 SDK 编码时持有该次发送独占的 UTF-8 数组。
/// </summary>
internal readonly struct MqPayload
{
    /// <summary>仅保存一种表示，避免扩大每个通路的消息数组。不跨报文缓存或归还插件接收的字节。</summary>
    private readonly object _content;

    /// <summary>包装 SDK 生成的字符串。</summary>
    private MqPayload(string text) => _content = text;

    /// <summary>包装序列化器为本次消息创建的独占字节。</summary>
    private MqPayload(byte[] bytes)
    {
        // 插件转换器可通过 WriteRawValue 跳过校验。原字符串路径在 UTF-8 转为 UTF-16 时
        // 会拒绝非法字节，直出也必须在报文入队前失败，不能把损坏的数据交给插件。
        if (!System.Text.Unicode.Utf8.IsValid(bytes))
            throw new InvalidOperationException("Cannot transcode invalid UTF-8 JSON text to UTF-16 string.");
        _content = bytes;
    }

    /// <summary>与 Snet.Utility 26.357.1 的 ToJson(true) 相同。SDK 未提供直接输出 UTF-8 的重载。</summary>
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    /// <summary>按同一种声明类型序列化一次。动态结果可能只能枚举一次，不能先生成字符串再重复序列化。</summary>
    /// <param name="sample">已填好发送 SN 的完整或精简快照。</param>
    /// <param name="utf8">本条是否可以将独占数组直接交给唯一的发送目标。</param>
    internal static MqPayload Serialize<T>(T sample, bool utf8) =>
        utf8 ? new(JsonSerializer.SerializeToUtf8Bytes(sample, Options)) : new(sample.ToJson(true));

    /// <summary>沿用原有 UTF-16 长度核算分块和背压，中文、代理项与缩进均不改变调度边界。</summary>
    internal int Length => _content is string text ? text.Length : Encoding.UTF8.GetCharCount((byte[])_content);

    /// <summary>仅在 SDK 编码路径使用此数组，交给插件后不再读取。</summary>
    internal byte[]? Utf8 => _content as byte[];

    /// <summary>排队后连接或编码改变时从已有快照还原文本，不再访问原始采样。</summary>
    internal string Text => _content as string ?? Encoding.UTF8.GetString((byte[])_content);
}
