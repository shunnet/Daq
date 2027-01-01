namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// 全局状态只向当前仍在线的电路发布通知。某个页面在导航或断线过程中抛出的同步异常，
/// 不得阻断后续订阅方，也不能让已提交的操作被误判成失败。异步页面回调自行管理调度生命周期。
/// </summary>
internal static class CircuitNotifications
{
    /// <summary>按订阅顺序通知页面重读最新快照；枚举委托不创建临时数组。</summary>
    internal static void Publish(this Action? subscribers)
    {
        foreach (var notify in Delegate.EnumerateInvocationList(subscribers))
        {
            try { notify(); }
            catch (Exception ex) { Report(ex); }
        }
    }

    /// <summary>逐个传递本次发生变化的实体或变更类型，调用时不持有任何界面锁。</summary>
    internal static void Publish<T>(this Action<T>? subscribers, T value)
    {
        foreach (var notify in Delegate.EnumerateInvocationList(subscribers))
        {
            try { notify(value); }
            catch (Exception ex) { Report(ex); }
        }
    }

    /// <summary>不回写全局日志缓冲，避免日志订阅方失败后递归通知；不记录设备配置及异常正文。</summary>
    private static void Report(Exception error)
    {
        // 切换页面时旧订阅可能正好处于释放阶段，这是正常的电路生命周期。
        if (error is not ObjectDisposedException)
            Console.Error.WriteLine($"[Web] 状态通知失败 ({error.GetType().Name})");
    }
}
