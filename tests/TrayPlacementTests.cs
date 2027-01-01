using System.Windows;
using Snet.Iot.Daq.tray;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>按实际托盘弹窗尺寸复核屏幕右侧折返、左侧镜像、多屏和跨缩放定位。</summary>
public sealed class TrayPlacementTests
{
    /// <summary>仅计算设备像素坐标，不更改系统显示设置和鼠标位置。</summary>
    [Fact]
    public void PlacementRespectsDpiScreenAndOpenPath()
    {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        foreach (double origin in new[] { -1920, 0, 1920 })
        foreach (bool left in new[] { true, false })
        {
            var screen = new Rect(origin * scale, -40 * scale, 1920 * scale, 1032 * scale);
            var row = new Rect((origin + (left ? 1435 : 219)) * scale, 687 * scale, 266 * scale, 33 * scale);
            var margin = new Thickness(12 * scale, 10 * scale, 12 * scale, 18 * scale);
            var path = new List<Rect>();
            foreach (double width in new[] { 197, 276, 156, 182, 211, 150, 185 })
            {
                var size = new Size(width * scale, (path.Count == 6 ? 388 : 69) * scale);
                var at = TrayPlacement.Position(screen, row, size, margin, path);
                Assert.True(screen.Contains(new Rect(at, size)), "tray popup left work area");
                var content = new Rect(at.X + margin.Left, at.Y + margin.Top, size.Width - margin.Left - margin.Right,
                    size.Height - margin.Top - margin.Bottom);
                Assert.True(left ? content.Right == row.Left : content.Left == row.Right, "tray reversed or left a mouse gap");
                Assert.True(path.All(parent => !content.Contains(new Point(parent.Left + parent.Width / 2, parent.Top + parent.Height / 2))),
                    "tray path hidden");
                path.Insert(0, row);
                row = new Rect(content.Left, content.Top + scale * 4, content.Width, 33 * scale);
            }
        }

        var edge = new Rect(30, 520, 160, 32);
        var ancestor = new Rect(190, 520, 250, 32);
        var fallback = TrayPlacement.Position(new Rect(0, 0, 800, 600), edge, new Size(300, 210), new Thickness(10), [ancestor]);
        Assert.True(fallback.X == 0 && fallback.Y + 200 == edge.Top, "tray near edge should turn above the parent");
        var next = TrayPlacement.Position(new Rect(0, 0, 800, 600), new Rect(10, 450, 280, 32),
            new Size(200, 230), new Thickness(10), [edge, ancestor]);
        Assert.True(next.X == 280 && next.Y + 220 <= ancestor.Top, "tray second turn must keep the ancestor accessible");
        var corner = TrayPlacement.Position(new Rect(0, 0, 800, 600), new Rect(287, 520, 160, 32),
            new Size(300, 210), new Thickness(12), [new Rect(447, 520, 180, 32)]);
        Assert.True(corner.X + 12 <= 287 && corner.X + 288 >= 447, "tray turn needs a usable mouse corridor");
    }

    /// <summary>回放八级分组实测路径，检查末级操作展开后所有入口仍能命中。</summary>
    [Fact]
    public void DeepProjectMenusKeepTheParentRowsReachable()
    {
        var screen = new Rect(0, 0, 1920, 1032);
        var shadow = new Thickness(12, 10, 12, 10);
        foreach (bool left in new[] { true, false })
        foreach (int gap in new[] { 0, 8 })
        {
            // 根菜单底边靠近任务栏，设备入口下方包含分组分隔线。兼测原始尺寸与新增的上下留白。
            var row = new Rect(left ? 1435 : 219, 694 - 3 * gap, 266, 33);
            var path = new List<Rect>();
            foreach (int width in new[] { 124, 149, 148, 136, 136, 136, 136, 136, 136, 244, 154, 120, 158 })
            {
                int height = path.Count switch { 10 => 266 + gap, 12 => 360, _ => 41 };
                var size = new Size(width + shadow.Left + shadow.Right, height + shadow.Top + shadow.Bottom);
                var at = TrayPlacement.Position(screen, row, size, shadow, path);
                var content = new Rect(at.X + shadow.Left, at.Y + shadow.Top, width, height);
                path.Insert(0, row);
                var bounds = new Rect(at, size);
                Assert.True(screen.Contains(bounds) && path.All(parent =>
                    !bounds.Contains(new Point(parent.Left + parent.Width / 2, parent.Top + parent.Height / 2))),
                    $"tray depth {path.Count + 1} covered an earlier group (divider spacing {gap})");
                row = new Rect(content.Left, content.Top + (path.Count == 11 ? 201 + gap : 4), width, 33);
            }
        }
    }
}
