using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace Snet.Iot.Daq.tray;

/// <summary>按菜单所在的弹窗句柄读取显示器工作区，坐标与 WPF 自定义弹出位置一样使用设备像素。</summary>
[StructLayout(LayoutKind.Sequential)]
internal sealed class MenuMonitor
{
    private readonly int size = Marshal.SizeOf<MenuMonitor>();
    private readonly int left, top, right, bottom;
    private readonly int workLeft, workTop, workRight, workBottom;
    private readonly int flags;

    /// <summary>获取当前显示器扣除任务栏后的范围，支持负坐标副屏。</summary>
    /// <param name="source">当前菜单项所属的弹窗呈现源。</param>
    /// <returns>屏幕坐标系中的工作区。</returns>
    internal static Rect WorkArea(HwndSource source)
    {
        var info = new MenuMonitor();
        var handle = MonitorFromWindow(source.Handle, 2);
        if (handle != 0 && GetMonitorInfo(handle, info) && info.workRight > info.workLeft && info.workBottom > info.workTop)
            return new Rect(new Point(info.workLeft, info.workTop), new Point(info.workRight, info.workBottom));
        return Rect.Transform(SystemParameters.WorkArea, source.CompositionTarget?.TransformToDevice ?? Matrix.Identity);
    }

    /// <summary>取得与菜单窗口交叠面积最大的显示器。</summary>
    /// <param name="window">弹窗句柄。</param>
    /// <param name="flags">找不到交叠屏幕时的回退选项。</param>
    /// <returns>显示器句柄。</returns>
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    /// <summary>读取 Win32 MONITORINFO 的工作区。</summary>
    /// <param name="monitor">显示器句柄。</param>
    /// <param name="info">接收显示器边界和工作区的记录。</param>
    /// <returns>查询成功时返回真。</returns>
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, [In, Out] MenuMonitor info);
}
