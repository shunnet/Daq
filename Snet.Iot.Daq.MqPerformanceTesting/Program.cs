using Snet.Log;
using Snet.Model.data;
using Snet.Mqtt.client;
using System.Diagnostics;

long count = 0;
await using MqttClientOperate operate = await MqttClientOperate.InstanceAsync(new MqttClientData.Basics
{
    IpAddress = "127.0.0.1",
    Port = 1234
});

var connection = await operate.OnAsync();
if (!connection.Status)
{
    LogHelper.Error($"MQTT 连接失败：{connection.Message}");
    return 1;
}

operate.OnDataEventAsync += CountMessageAsync;
try
{
    // 逐项确认，避免后续成功结果掩盖前面漏订阅的主题。
    foreach (string topic in new[] { "s7real", "s7", "modbus", "ua", "da", "toyota", "ge" })
    {
        var result = await operate.ConsumeAsync(topic);
        if (!result.Status)
        {
            LogHelper.Error($"订阅主题 {topic} 失败：{result.Message}");
            return 1;
        }
    }

    // 排除建立订阅期间的消息。按实际经过时间折算速率，避免计时器延迟造成虚高。
    Interlocked.Exchange(ref count, 0);
    long previous = Stopwatch.GetTimestamp();
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    Task<string?> stop = Task.Run(Console.ReadLine);
    while (!stop.IsCompleted)
    {
        var tick = timer.WaitForNextTickAsync().AsTask();
        if (await Task.WhenAny(stop, tick) == stop) break;
        long now = Stopwatch.GetTimestamp();
        long received = Interlocked.Exchange(ref count, 0);
        LogHelper.Info($"每秒接收次数: {received / Stopwatch.GetElapsedTime(previous, now).TotalSeconds:F0}");
        previous = now;
    }
    await stop;
    return 0;
}
finally
{
    operate.OnDataEventAsync -= CountMessageAsync;
}

// 事件可能并行到达，只统计成功接收的消息，不在回调中输出日志。
Task CountMessageAsync(object? sender, EventDataResult e)
{
    if (e.Status) Interlocked.Increment(ref count);
    return Task.CompletedTask;
}
