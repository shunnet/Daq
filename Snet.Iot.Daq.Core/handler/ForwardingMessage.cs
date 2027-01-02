using Snet.Model.@enum;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 目标发送所需的不可变字段。多个目标共享同一个报文字符串，单目标可移交独占字节，解包子项单独保留自己的地址名与编码。
/// </summary>
internal readonly record struct ForwardingMessage(string Address, string Topic, MqPayload Payload, EncodingType Encoding);
