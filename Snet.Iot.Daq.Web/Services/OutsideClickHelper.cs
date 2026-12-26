using Microsoft.JSInterop;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>
/// snet.outsideClick（区域外点击收起菜单）所用的 DotNetObjectReference 释放流程。
/// 必须先让 JS 移除 document 上的全局外部点击监听，再释放引用。
/// 若组件 Dispose 时立即 _jsRef.Dispose()，而 JS 监听因异步尚未移除，残留监听在下一次点击
/// （例如头部的中/EN 语言切换按钮，它永远位于 .tree-actions 之外）就会对已释放对象调用
/// invokeMethodAsync('CloseAllActions')，Blazor Server 端随即报：
/// System.NullReferenceException ... Microsoft.AspNetCore.Components.Server.Circuits.RemoteJSRuntime.EndInvokeDotNet
/// </summary>
public static class OutsideClickHelper
{
    /// <summary>按当前菜单状态注册或撤销监听，页面连接中断时不再操作 DOM。</summary>
    /// <param name="js">当前 Blazor 电路的脚本通道。</param>
    /// <param name="owner">提供收起菜单回调的组件。</param>
    /// <param name="reference">当前组件持有的回调引用；只在首次打开时创建。</param>
    /// <param name="ownerId">当前组件的监听身份。</param>
    /// <param name="open">菜单是否展开。</param>
    /// <returns>本次脚本通知任务。同步创建引用以确保异步等待期间组件销毁时仍能清理。</returns>
    public static ValueTask SetOpenAsync<T>(IJSRuntime js, T owner, ref DotNetObjectReference<T>? reference,
        string ownerId, bool open) where T : class
    {
        if (open) reference ??= DotNetObjectReference.Create(owner);
        return NotifyAsync(js, open ? reference : null, ownerId);
    }

    /// <summary>断线不再有可通知的页面，其他脚本错误仍向调用方报告。</summary>
    private static async ValueTask NotifyAsync<T>(IJSRuntime js, DotNetObjectReference<T>? reference, string ownerId) where T : class
    {
        try
        {
            if (reference is null) await js.InvokeVoidAsync("snet.outsideClick.unregister", ownerId);
            else await js.InvokeVoidAsync("snet.outsideClick.register", reference, ownerId);
        }
        catch (JSDisconnectedException) { }
    }

    /// <summary>
    /// 先异步让 JS 移除该组件拥有的 document 监听，待其完成（无论成败）后再释放引用，
    /// 确保引用存活到监听确实不再被触发，杜绝 EndInvokeDotNet 的 NullReferenceException。
    /// </summary>
    /// <param name="js">当前电路的 JS 调用通道。</param>
    /// <param name="jsRef">待释放的组件引用，为空时无操作。</param>
    /// <param name="ownerId">注册监听时使用的组件身份；旧组件释放不影响新组件监听。</param>
    public static void DisposeAfterUnregister<T>(IJSRuntime js, DotNetObjectReference<T>? jsRef, string ownerId) where T : class
    {
        if (jsRef is null) return;
        if (js is null)
        {
            jsRef.Dispose();
            return;
        }

        try
        {
            // 触发的监听一旦被移除，之后就不会再有 JS → .NET 回调指向该引用。
            // ValueTask.AsTask() 后可用 ContinueWith：任务结束（成功/失败/取消）同步执行释放并吞掉未观察异常。
            var unregister = js.InvokeVoidAsync("snet.outsideClick.unregister", ownerId).AsTask();
            _ = unregister.ContinueWith(
                t => { _ = t.Exception; jsRef.Dispose(); },
                TaskContinuationOptions.ExecuteSynchronously);
        }
        catch
        {
            // 无法发出 JS 调用（例如电路已断开）时立即释放，避免引用悬挂
            jsRef.Dispose();
        }
    }
}
