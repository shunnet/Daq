using Snet.Model.@interface;

namespace Snet.Iot.Daq.Core.services;

/// <summary>
/// 统一两个宿主内置服务的启动和释放顺序。宿主持有操作门，负责发布运行实例、记录日志及同步界面。
/// </summary>
public static class BuiltInServiceLifecycle
{
    /// <summary>仅在驱动成功启动且宿主未退出时将实例交还宿主管理，其他路径一律退订并释放。</summary>
    /// <typeparam name="T">提供异步启动与资源释放的服务驱动。</typeparam>
    /// <param name="service">已经订阅信息事件，尚未发布到宿主的候选实例。</param>
    /// <param name="state">所属服务的状态，用于识别协议和转换驱动错误，不在此处发布运行状态。</param>
    /// <param name="detach">解除宿主对该候选实例的事件订阅。</param>
    /// <param name="stopping">判定宿主是否正在退出，防止驱动忽略取消后仍发布已失效的服务。</param>
    /// <param name="token">启动操作的取消令牌。</param>
    /// <returns>成功时为 null，失败或取消时为可翻译的安全提示键。驱动异常由宿主统一处理。</returns>
    public static async Task<string?> StartAsync<T>(T service, BuiltInServiceState state, Action detach,
        Func<bool> stopping, CancellationToken token = default) where T : IOn, IAsyncDisposable
    {
        bool keep = false;
        try
        {
            if (token.IsCancellationRequested || stopping()) return "已取消操作";
            var result = await service.OnAsync(token);
            if (token.IsCancellationRequested || stopping()) return "已取消操作";
            if (!result.Status) return state.StartError(result.Message);
            keep = true;
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || stopping())
        {
            return "已取消操作";
        }
        finally
        {
            if (!keep)
            {
                try { detach(); }
                finally { await service.DisposeAsync().ConfigureAwait(false); }
            }
        }
    }

    /// <summary>停止宿主已经撤销引用并退订的服务，即使驱动关闭失败也必须释放其资源。</summary>
    /// <param name="service">支持异步释放的 MQTT 或 OPC UA 驱动实例。</param>
    /// <returns>驱动是否正常停止。异常交给宿主记录并更新状态。</returns>
    public static async Task<bool> StopAsync(IOff service)
    {
        try { return (await service.OffAsync().ConfigureAwait(false)).Status; }
        finally { await ((IAsyncDisposable)service).DisposeAsync().ConfigureAwait(false); }
    }
}
