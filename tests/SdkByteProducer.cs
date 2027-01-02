using Snet.Model.data;
using Snet.Mqtt.client;

namespace Snet.Iot.Daq.Tests;

/// <summary>
/// 继承正式 MQTT 插件的 SDK 字符串入口，仅替换状态查询、底层字节发送和关闭，不建立网络连接。
/// 保留插件持有数组的权利，下一条报文不得覆盖前一次结果。
/// </summary>
internal class SdkByteProducer : MqttClientOperate
{
    /// <summary>复用成功任务以隔离宿主分配，避免把测试替身每次创建的任务计入结果。</summary>
    private static readonly Task<OperateResult> Success = Task.FromResult(OperateResult.CreateSuccessResult("ok"));

    /// <summary>上次发送的原始数组，不复制、不归还。</summary>
    internal byte[]? Bytes { get; private set; }

    /// <summary>上次发送实际使用的主题。</summary>
    internal string? Topic { get; private set; }

    /// <summary>上次发送收到的停采令牌。</summary>
    internal CancellationToken Token { get; private set; }

    /// <inheritdoc/>
    public override Task<OperateResult> GetStatusAsync(CancellationToken token = default) => Success;

    /// <inheritdoc/>
    public override Task<OperateResult> OffAsync(bool hardClose = false, CancellationToken token = default) => Success;

    /// <inheritdoc/>
    public override Task<OperateResult> ProduceAsync(string topic, byte[] content, CancellationToken token = default)
    {
        Bytes = content;
        Topic = topic;
        Token = token;
        return Success;
    }
}
