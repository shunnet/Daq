using Snet.Model.data;
using System.Text;

namespace Snet.Iot.Daq.Tests;

/// <summary>模拟区分文本及二进制协议的插件。即使继承 SDK 基类，重写过的字符串入口也必须原样调用。</summary>
internal sealed class CustomTextProducer : SdkByteProducer
{
    /// <summary>插件最后一次收到的文本及编码。</summary>
    internal (string Text, Encoding? Encoding) Last { get; private set; }

    /// <inheritdoc/>
    public override Task<OperateResult> ProduceAsync(string topic, string content, Encoding? encoding = null,
        CancellationToken token = default)
    {
        Last = (content, encoding);
        return Task.FromResult(OperateResult.CreateSuccessResult("text"));
    }
}
