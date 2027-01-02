using Snet.Model.data;
using Snet.Model.@interface;

namespace Snet.Iot.Daq.Tests;

/// <summary>模拟为二进制消息显式重映射接口的插件。继承的文本入口仍通过基类的虚拟字节方法发送。</summary>
internal sealed class RemappedByteProducer : SdkByteProducer, IProducer
{
    /// <summary>只有直接调用接口的字节重载才会进入此处，可检测错误绕过原始文本入口的行为。</summary>
    Task<OperateResult> IProducer.ProduceAsync(string topic, byte[] content, CancellationToken token)
        => throw new InvalidOperationException("文本消息不能走独立的二进制协议");
}
