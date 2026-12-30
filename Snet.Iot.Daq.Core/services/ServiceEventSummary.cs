using Snet.Iot.Daq.Core.notifications;
using System.Text.Json;
using MqttStep = Snet.Mqtt.service.MqttServiceData.Steps;

namespace Snet.Iot.Daq.Core.services;

/// <summary>将宿主与驱动事件投影成服务详情中的单行摘要，原始日志和资源键保持不变。</summary>
public static class ServiceEventSummary
{
    /// <summary>宿主事件根据资源键重译。驱动只展示消息首行，跳过协议头及 JSON 数据，正文留在运行日志。</summary>
    /// <param name="entry">已按服务标识筛选的运行日志记录。</param>
    /// <param name="t">调用方当前会话的翻译函数，不在共享日志中缓存已翻译的内容。</param>
    public static string Format(TrayLogEntry entry, Func<string, string> t)
    {
        if ((entry.Notice?.TitleKey ?? entry.MessageKey) is string key) return t(key);
        string fallback = t(entry.IsError ? "服务异常" : "服务事件");
        string message = entry.Message ?? "";
        int json = message.IndexOf('{');
        if (json >= 0)
        {
            try
            {
                using var document = JsonDocument.Parse(message.AsMemory(json));
                if (!document.RootElement.TryGetProperty("Message", out var text) || text.ValueKind != JsonValueKind.String)
                    return fallback;
                message = text.GetString() ?? "";
            }
            catch (JsonException) { return fallback; }
        }
        // 只认所属驱动的固定事件名，避免把客户端标识、主题、消息体或证书路径复制到摘要和悬浮提示。
        int end = message.IndexOf(" ]", StringComparison.Ordinal);
        if (entry.DeviceId == "service:mqtt" && end > 2 && message.StartsWith("[ ", StringComparison.Ordinal))
        {
            string? eventKey = message.AsSpan(2, end - 2) switch
            {
                // 驱动就绪先于宿主发布实例，分别显示两个阶段，避免最近事件连续出现两条“服务启动成功”。
                nameof(MqttStep.服务启动事件) => entry.IsError ? "MQTT 服务启动失败" : "MQTT 监听已就绪",
                nameof(MqttStep.服务停止事件) => "MQTT 服务已停止",
                nameof(MqttStep.客户端连接事件) => "MQTT 客户端已连接",
                nameof(MqttStep.客户端断开事件) => "MQTT 客户端已断开",
                nameof(MqttStep.客户端订阅事件) => "MQTT 客户端已订阅主题",
                nameof(MqttStep.客户端取消订阅事件) => "MQTT 客户端已取消订阅",
                nameof(MqttStep.客户端消息事件) => "收到 MQTT 客户端消息",
                nameof(MqttStep.客户端身份验证事件) => entry.IsError ? "MQTT 客户端身份验证失败" : "MQTT 客户端身份验证成功",
                _ => null
            };
            if (eventKey != null) return t(eventKey);
        }
        if (entry.DeviceId == "service:ua")
        {
            if (message.StartsWith("证书认证已启用", StringComparison.Ordinal)) return t("OPC UA 已启用证书认证");
            if (message.StartsWith("服务端应用证书使用指定证书", StringComparison.Ordinal)) return t("OPC UA 已加载指定证书");
        }
        int newline = message.IndexOfAny(['\r', '\n', '{']);
        string first = (newline < 0 ? message : message[..newline]).Trim();
        return first.Length == 0 ? fallback : first;
    }
}
