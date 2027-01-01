using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Snet.Iot.Daq.tray;

/// <summary>在异步回调实际执行时检查输入归属，避免后台页面抢走新打开的菜单焦点。</summary>
internal static class MenuFocus
{
    /// <summary>系统菜单占用输入或其他弹层捕获鼠标时，放弃本次定位，不在菜单关闭后补抢焦点。</summary>
    /// <param name="target">准备接收焦点的可见控件或容器。</param>
    /// <returns>当前窗口活跃且目标所在的呈现源仍允许接收焦点时返回真。</returns>
    internal static bool CanRestore(FrameworkElement target)
    {
        if (!target.IsVisible || !target.IsEnabled || Window.GetWindow(target)?.IsActive != true ||
            InputManager.Current.IsInMenuMode || Mouse.Captured is ComboBox { IsDropDownOpen: true })
            return false;

        // 普通 Popup 与 WPF-UI Flyout 不一定进入菜单模式，但捕获输入的弹层有独立呈现源。
        return Mouse.Captured is not Visual captured ||
            PresentationSource.FromVisual(captured) == PresentationSource.FromVisual(target);
    }
}
