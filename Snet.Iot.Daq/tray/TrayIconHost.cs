using Snet.Windows.Controls.tray.Controls;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Snet.Iot.Daq.tray;

/// <summary>在主窗口线程管理单个 Snet 通知图标，负责鼠标交互、状态绘制、Shell 校验及资源管理器重启恢复。</summary>
internal sealed class TrayIconHost : IDisposable
{
    /// <summary>Snet 26.357.1 向 Shell 注册的托盘回调消息号。</summary>
    private const int TrayMessage = 0x800;

    /// <summary>用户点击系统通知时的 NIN_BALLOONUSERCLICK 事件。</summary>
    private const int BalloonClick = 0x405;

    /// <summary>图标所属的 Daq 主窗口。</summary>
    private readonly Window _window;

    /// <summary>复用主窗口提供的 UiContextMenu 宿主，菜单项由调用者创建。</summary>
    private readonly ContextMenu _menu;

    /// <summary>复用主窗口的恢复逻辑，保留最大化、焦点及对话框状态。</summary>
    private readonly Action _restore;

    /// <summary>菜单即将展开时读取当前语言和操作目标。</summary>
    private readonly Action _buildMenu;

    /// <summary>图标注册或更新失败时向宿主报告诊断信息。</summary>
    private readonly Action<string> _warning;

    /// <summary>点击气泡后在恢复的窗口内查看通知详情。</summary>
    private readonly Action? _openNotices;

    /// <summary>按状态色缓存冻结图像，避免定时刷新重复绘制。</summary>
    private readonly Dictionary<Color, ImageSource> _badges = [];

    /// <summary>资源管理器重建任务栏时广播的注册消息。</summary>
    private readonly uint _taskbarCreated = TrayShell.RegisterMessage("TaskbarCreated");

    /// <summary>接收系统广播的主窗口消息源。</summary>
    private HwndSource? _main;

    /// <summary>由 Snet 创建的图标专属回调窗口，注销时一并释放。</summary>
    private HwndSource? _callback;

    /// <summary>当前注册的控件，不挂接到可能重建的页面视觉树。</summary>
    private NotifyIcon? _icon;

    /// <summary>复用无修改标记的探测请求，避免为每次检查创建通知对象。</summary>
    private TrayShell? _probe;

    /// <summary>最近的悬浮提示，任务栏重建时一并恢复。</summary>
    private string _tooltip = "Snet.Iot.Daq";

    /// <summary>最近的状态色，为空时显示原始应用图标。</summary>
    private Color? _badgeColor;

    /// <summary>待执行的任务栏重建回调，合并短时间内的重复广播。</summary>
    private DispatcherOperation? _recovery;

    /// <summary>一旦释放即停止注册和派发点击。</summary>
    private bool _disposed;

    /// <summary>绑定主窗口操作，首次调用 <see cref="EnsureRegistered"/> 时才分配图标资源。</summary>
    /// <param name="window">已创建主窗口句柄的应用窗口。</param>
    /// <param name="menu">由 Snet 托盘控件弹出的现有主题菜单。</param>
    /// <param name="restore">恢复并激活主窗口。</param>
    /// <param name="buildMenu">右键弹出前准备菜单。</param>
    /// <param name="warning">记录托盘异常的回调。</param>
    /// <param name="openNotices">单击通知后打开详情，未提供时仅恢复窗口。</param>
    internal TrayIconHost(Window window, ContextMenu menu, Action restore, Action buildMenu,
        Action<string> warning, Action? openNotices = null)
    {
        _window = window;
        _menu = menu;
        _restore = restore;
        _buildMenu = buildMenu;
        _warning = warning;
        _openNotices = openNotices;
    }

    /// <summary>首次注册、隐藏前及任务栏重建后验证系统确实持有图标，失效时重新创建一次。</summary>
    /// <returns>只有 Shell 确认图标可用时才允许主窗口隐藏。</returns>
    internal bool EnsureRegistered()
    {
        if (_disposed || _window.Dispatcher.HasShutdownStarted)
            return false;
        _window.VerifyAccess();
        string message;
        try
        {
            if (Available())
                return true;
            ReleaseIcon();
            if (_main == null)
            {
                _main = PresentationSource.FromVisual(_window) as HwndSource;
                _main?.AddHook(HandleWindow);
            }
            if (_main is { IsDisposed: false })
            {
                RegisterIcon();
                if (Available())
                    return true;
            }
            message = App.Translate("托盘图标不可用，已保留主窗口。");
        }
        catch (Exception ex)
        {
            message = ex.Message;
        }
        Fail(message);
        return false;
    }

    /// <summary>核对本地注册标记、回调窗口及 Shell 当前持有的图标，缺一不可。</summary>
    /// <returns>系统是否接受对该图标的操作。</returns>
    private bool Available() => _icon is { IsRegistered: true } && _callback is { IsDisposed: false }
        && _probe?.Send() == true;

    /// <summary>通过 Snet 注册。26.357.1 的 HookWindow 可能为空，仅接管此次注册在相同线程新建的 TrayHandler。</summary>
    private void RegisterIcon()
    {
        // 控件构造时就订阅了主题事件。先保存引用，避免后续菜单或图像初始化失败时无法释放。
        _icon = new NotifyIcon();
        _icon.FocusOnLeftClick = false;
        _icon.MenuOnRightClick = true;
        _icon.MenuFontSize = _menu.FontSize;
        _icon.Menu = _menu;
        _icon.TooltipText = _tooltip;
        _icon.Icon = CurrentImage();
        _icon.LeftClick += OnLeftClick;
        _icon.RightClick += OnRightClick;
        var before = PresentationSource.CurrentSources.OfType<HwndSource>().ToHashSet();
        try
        {
            _icon.Register();
        }
        finally
        {
            _callback = _icon.HookWindow ?? PresentationSource.CurrentSources.OfType<HwndSource>().FirstOrDefault(
                source => source.Dispatcher == _window.Dispatcher && !before.Contains(source)
                    && source.GetType().FullName == "Snet.Windows.Controls.tray.TrayHandler");
        }
        if (_callback is { IsDisposed: false })
        {
            _callback.AddHook(HandleNotification);
            _probe = new TrayShell(_callback.Handle, _icon.Id);
        }
    }

    /// <summary>接收主窗口生成的状态摘要。只有内容发生改变时才触发控件的 Shell 更新。</summary>
    /// <param name="tooltip">已按当前语言生成的多行悬浮文本。</param>
    /// <param name="badgeColor">状态标记颜色，关闭动态图标时传空。</param>
    internal void Update(string tooltip, Color? badgeColor)
    {
        if (_disposed)
            return;
        _window.VerifyAccess();
        try
        {
            _tooltip = TrayShell.Limit(tooltip, 127);
            _badgeColor = badgeColor;
            if (_icon == null)
                return;
            var image = CurrentImage();
            if (_icon.Icon != image)
                _icon.Icon = image;
            if (_icon.TooltipText != _tooltip)
                _icon.TooltipText = _tooltip;
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    /// <summary>叠加带对比描边的状态点并冻结位图，关闭状态标记时直接使用窗口图标。</summary>
    /// <returns>供 Snet 转换为 HICON 的应用图标。</returns>
    private ImageSource CurrentImage()
    {
        if (_badgeColor is not { } color)
            return _window.Icon;
        if (_badges.TryGetValue(color, out var cached))
            return cached;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawImage(_window.Icon, new Rect(0, 0, 32, 32));
            drawing.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.Black, 1.5), new Point(24, 24), 7, 7);
        }
        var image = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        // 保留常用状态色，反复更换自定义主题时也限制位图总量。
        if (_badges.Count >= 12)
            _badges.Clear();
        return _badges[color] = image;
    }

    /// <summary>向同一图标发送已合并的通知，不因通知被系统拒绝而修改业务状态。</summary>
    /// <param name="title">本地化标题。</param>
    /// <param name="message">本地化正文。</param>
    /// <param name="warning">异常类通知使用警告图标。</param>
    /// <returns>Shell 是否接受通知请求。</returns>
    internal bool ShowNotice(string title, string message, bool warning) =>
        !string.IsNullOrWhiteSpace(message) && EnsureRegistered()
        && new TrayShell(_callback!.Handle, _icon!.Id, title, message, warning).Send();

    /// <summary>左键单击图标时恢复主窗口，由宿主统一处理焦点。</summary>
    /// <param name="sender">当前托盘控件。</param>
    /// <param name="e">Snet 点击事件。</param>
    private void OnLeftClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => _restore();

    /// <summary>在 Snet 弹出菜单前按当前语言和设备状态准备操作项。</summary>
    /// <param name="sender">当前托盘控件。</param>
    /// <param name="e">Snet 点击事件。</param>
    private void OnRightClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => _buildMenu();

    /// <summary>任务栏重建后离开消息回调再检查图标，避免在窗口消息栈中销毁回调窗口。</summary>
    /// <param name="hwnd">主窗口句柄。</param>
    /// <param name="msg">系统消息编号。</param>
    /// <param name="wParam">消息参数。</param>
    /// <param name="lParam">附加参数。</param>
    /// <param name="handled">不拦截系统默认处理。</param>
    /// <returns>默认消息结果。</returns>
    private nint HandleWindow(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (!_disposed && _taskbarCreated != 0 && msg == _taskbarCreated && _recovery?.Status != DispatcherOperationStatus.Pending)
            _recovery = _window.Dispatcher.InvokeAsync(() => EnsureRegistered(), DispatcherPriority.Background);
        return 0;
    }

    /// <summary>只响应本图标的气泡点击事件，其他鼠标及窗口消息交由 Snet 处理。</summary>
    /// <param name="hwnd">Snet 托盘回调窗口。</param>
    /// <param name="msg">回调消息编号。</param>
    /// <param name="wParam">发送事件的图标编号。</param>
    /// <param name="lParam">托盘事件编号。</param>
    /// <param name="handled">保留控件默认消息处理。</param>
    /// <returns>默认消息结果。</returns>
    private nint HandleNotification(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (!_disposed && msg == TrayMessage && lParam == BalloonClick && _icon?.Id == wParam)
        {
            _restore();
            _openNotices?.Invoke();
        }
        return 0;
    }

    /// <summary>图标失效时及时恢复已隐藏的主窗口，避免用户失去操作入口。</summary>
    /// <param name="message">供宿主记录的错误原因。</param>
    private void Fail(string message)
    {
        ReleaseIcon();
        if (!_window.IsVisible && !_window.Dispatcher.HasShutdownStarted)
            _restore();
        _warning(message);
    }

    /// <summary>解除本次注册的点击处理器与 Shell 回调。旧版控件只移除图标，剩余的专属窗口由此处释放。</summary>
    private void ReleaseIcon()
    {
        _menu.IsOpen = false;
        _probe = null;
        if (_callback is { IsDisposed: false })
            _callback.RemoveHook(HandleNotification);
        if (_icon != null)
        {
            _icon.LeftClick -= OnLeftClick;
            _icon.RightClick -= OnRightClick;
            _icon.Dispose();
            _icon = null;
        }
        if (_callback is { IsDisposed: false })
            _callback.Dispose();
        _callback = null;
    }

    /// <summary>退出时取消待执行的重建请求并移除主窗口钩子、图标及位图缓存，可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _window.VerifyAccess();
        _disposed = true;
        _recovery?.Abort();
        if (_main is { IsDisposed: false })
            _main.RemoveHook(HandleWindow);
        ReleaseIcon();
        _badges.Clear();
    }
}
