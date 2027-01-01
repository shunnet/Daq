using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Ui = Wpf.Ui.Controls;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace Snet.Iot.Daq.tray;

/// <summary>托盘级联菜单从空间充足的一侧展开，深层菜单到达屏幕边界时优先避开已展开的路径。</summary>
internal static class TrayPlacement
{
    /// <summary>在实际模板上设置子菜单定位，保留 WPF 的菜单导航、捕获及关闭机制。</summary>
    /// <param name="item">持有子菜单的可见行。</param>
    internal static void Attach(Ui.MenuItem item)
    {
        if (!item.HasItems || item.Template?.FindName("Popup", item) is not Popup popup)
            return;
        // 向上折返时，默认的 18 DIP 底部阴影会截获父项中央的鼠标。上下保留等宽阴影。
        if (item.Template.FindName("SubmenuBorder", item) is FrameworkElement border)
        {
            var inset = border.Margin;
            double vertical = Math.Min(10, Math.Min(inset.Top, inset.Bottom));
            border.Margin = new Thickness(inset.Left, vertical, inset.Right, vertical);
        }
        var chevron = item.Template.FindName("Chevron", item) as Ui.SymbolIcon;
        if (chevron != null && PresentationSource.FromVisual(item) is HwndSource { IsDisposed: false } host)
        {
            var work = MenuMonitor.WorkArea(host);
            var center = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
            bool toLeft = ItemsControl.ItemsControlFromItemContainer(item) is MenuItem parent && PresentationSource.FromVisual(parent) != null
                ? center.X < parent.PointToScreen(new Point(parent.ActualWidth / 2, 0)).X
                : center.X >= work.Left + work.Width / 2;
            chevron.Symbol = toLeft ? Symbol.ChevronLeft16 : Symbol.ChevronRight16;
        }
        popup.PlacementTarget = item;
        popup.HorizontalOffset = popup.VerticalOffset = 0;
        popup.Placement = PlacementMode.Custom;
        popup.CustomPopupPlacementCallback = (size, target, _) =>
        {
            if (PresentationSource.FromVisual(item) is not HwndSource source || source.IsDisposed)
                return [];
            var row = new Rect(item.PointToScreen(new Point()), target);
            var screen = MenuMonitor.WorkArea(source);
            var ancestors = new List<Rect>();
            for (var parent = ItemsControl.ItemsControlFromItemContainer(item) as MenuItem;
                 parent != null && PresentationSource.FromVisual(parent) != null;
                 parent = ItemsControl.ItemsControlFromItemContainer(parent) as MenuItem)
                ancestors.Add(new Rect(parent.PointToScreen(new Point()), parent.PointToScreen(new Point(parent.ActualWidth, parent.ActualHeight))));

            // Popup 的尺寸含模板阴影，目标行不含阴影。只对模板的逻辑边距做一次 DPI 换算。
            var margin = (item.Template.FindName("SubmenuBorder", item) as FrameworkElement)?.Margin ?? new Thickness();
            var dpi = VisualTreeHelper.GetDpi(item);
            var shadow = new Thickness(margin.Left * dpi.DpiScaleX, margin.Top * dpi.DpiScaleY,
                margin.Right * dpi.DpiScaleX, margin.Bottom * dpi.DpiScaleY);
            var point = Position(screen, row, size, shadow, ancestors);
            if (chevron != null)
            {
                chevron.Symbol = point.Y + size.Height - shadow.Bottom <= row.Top + 0.5 ? Symbol.ChevronUp16 :
                    point.Y + shadow.Top >= row.Bottom - 0.5 ? Symbol.ChevronDown16 :
                    point.X + size.Width / 2 < row.Left + row.Width / 2 ? Symbol.ChevronLeft16 : Symbol.ChevronRight16;
            }
            return [new CustomPopupPlacement(new Point(point.X - row.Left, point.Y - row.Top), PopupPrimaryAxis.None)];
        };
    }

    /// <summary>在屏幕坐标中规划可见内容，左右相接时不留会打断悬停的透明间隙。</summary>
    /// <param name="screen">当前显示器工作区。</param>
    /// <param name="row">打开子菜单的父项边界。</param>
    /// <param name="size">包含阴影的弹窗尺寸。</param>
    /// <param name="shadow">模板阴影占用的四周留白。</param>
    /// <param name="ancestors">从直接上级开始的已展开菜单行。</param>
    /// <returns>弹窗外框的屏幕左上角。</returns>
    internal static Point Position(Rect screen, Rect row, Size size, Thickness shadow, IReadOnlyList<Rect> ancestors)
    {
        bool left = ancestors.Count == 0 ? row.Left - screen.Left >= screen.Right - row.Right :
            row.Left + row.Right < ancestors[0].Left + ancestors[0].Right;
        double x = left ? row.Left - size.Width + shadow.Right : row.Right - shadow.Left;
        double y = row.Top - shadow.Top;
        double maxX = Math.Max(screen.Left, screen.Right - size.Width);
        double maxY = Math.Max(screen.Top, screen.Bottom - size.Height);
        // 屏幕放不下整条链时，优先沿父项上下转弯。只有侧面可用时才考虑反向。
        var best = new Point();
        double least = double.PositiveInfinity;
        void Consider(double horizontal, double vertical)
        {
            var origin = new Point(Math.Clamp(horizontal, screen.Left, maxX), Math.Clamp(vertical, screen.Top, maxY));
            var content = new Rect(origin.X + shadow.Left, origin.Y + shadow.Top,
                Math.Max(0, size.Width - shadow.Left - shadow.Right), Math.Max(0, size.Height - shadow.Top - shadow.Bottom));
            double overlap = Area(content, row);
            double score = overlap > 0 ? screen.Width * screen.Height + overlap : 0;
            foreach (var ancestor in ancestors)
                score += Area(content, ancestor);
            if (score < least)
            {
                best = origin;
                least = score;
            }
        }

        // 祖先可能已上下转弯。即使当前侧还能容纳整列，也要核对它是否遮挡之前的入口。
        if (x >= screen.Left && x <= maxX)
        {
            Consider(x, y);
            if (least == 0)
                return best;
            Consider(x, row.Bottom - size.Height + shadow.Bottom);
        }
        // 转向剩余空间较大的一侧。居中会碰到相邻的分组时，沿父项外沿对齐，为后续层级留出空间。
        double turn = (row.Left + row.Right - size.Width - shadow.Left + shadow.Right) / 2;
        double aligned = left ? row.Right - size.Width + shadow.Right : row.Left - shadow.Left;
        double above = row.Top - size.Height + shadow.Bottom;
        double below = row.Bottom - shadow.Top;
        bool up = row.Top - screen.Top >= screen.Bottom - row.Bottom;
        Consider(turn, up ? above : below);
        Consider(aligned, up ? above : below);
        Consider(turn, up ? below : above);
        Consider(aligned, up ? below : above);
        Consider(left ? row.Right - shadow.Left : row.Left - size.Width + shadow.Right, y);
        return best;
    }

    /// <summary>计算内容与已展开行相交的可见面积，空矩形不计入。</summary>
    /// <param name="content">去掉阴影的菜单区域。</param>
    /// <param name="row">可点击的行区域。</param>
    /// <returns>重叠的设备像素面积。</returns>
    private static double Area(Rect content, Rect row)
    {
        var intersection = Rect.Intersect(content, row);
        return intersection.IsEmpty ? 0 : intersection.Width * intersection.Height;
    }
}
