using Snet.Iot.Daq.Core.handler;
using Snet.Mqtt.service;
using Snet.Opc.ua.service;
using Snet.Utility;

namespace Snet.Iot.Daq.Core.services;

/// <summary>WPF 与 Web 共用的内置服务配置解析，沿用各协议驱动的参数模型和平台所有权约定。</summary>
public static class BuiltInServiceSettings
{
    /// <summary>读取驱动原有配置。只有尚未创建文件时才能提供默认参数，空白、损坏或内容为 null 的文件必须保留。</summary>
    /// <param name="mqtt">选择与文件对应的配置类型。</param>
    /// <param name="json">已存在文件的原文，首次交互启动时为 null。</param>
    public static object Read(bool mqtt, string? json)
    {
        if (mqtt)
            return json == null ? new MqttServiceData.Basics() : json.ToJsonEntity<MqttServiceData.Basics>() ?? throw new InvalidDataException();
        var ua = json == null ? new OpcUaServiceData.Basics() : json.ToJsonEntity<OpcUaServiceData.Basics>() ?? throw new InvalidDataException();
        return UaForwarding.ApplyPlatformDefaults(ua, json);
    }

    /// <summary>从实际交给驱动的配置对象提取端口，不使用推测的协议默认值。</summary>
    /// <param name="settings">读取成功或已提交的服务配置。</param>
    public static int Port(object settings) =>
        settings is MqttServiceData.Basics mqtt ? mqtt.Port : ((OpcUaServiceData.Basics)settings).Port;

    /// <summary>保存或自动启动前校验驱动必需的字段。读取旧配置时仍保留原值，允许用户在编辑器中修正。</summary>
    /// <param name="settings">即将写入或交给驱动的服务配置。</param>
    /// <exception cref="InvalidDataException">端口、连接数或 OPC UA 的必需配置无效。</exception>
    public static void Validate(object settings)
    {
        if (Port(settings) is < 1 or > 65535 || settings is MqttServiceData.Basics { MaxNumber: < 1 })
            throw new InvalidDataException();

        if (settings is not OpcUaServiceData.Basics ua) return;
        if (string.IsNullOrWhiteSpace(ua.Tag) || string.IsNullOrWhiteSpace(ua.IpAddress) ||
            string.IsNullOrWhiteSpace(ua.AddressSpaceName) || !Enum.IsDefined(ua.AType))
            throw new InvalidDataException();

        // 仅用户名认证要求账号和密码。匿名与证书认证允许保留未填写的账号字段。
        if (ua.AType == Snet.Opc.core.Data.AuType.UserName &&
            (string.IsNullOrWhiteSpace(ua.UserName) || string.IsNullOrWhiteSpace(ua.Password)))
            throw new InvalidDataException();
    }
}
