using Microsoft.Web.WebView2.Core;
using Snet.Core.handler;
using Snet.Iot.Daq.Core.graph;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.handler;
using Snet.Iot.Daq.tray;
using Snet.Model.data;
using Snet.Iot.Daq.viewModel;
using Snet.Windows.Core.data;
using Snet.Windows.Core.@enum;
using SkinHandler = Snet.Windows.Core.handler.SkinHandler;
using WindowHandler = Snet.Windows.Core.handler.WindowHandler;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Snet.Iot.Daq.view;

/// <summary>设备图谱的桌面宿主。只装载 Core 内嵌的离线页面，窗口控制由 WPF 负责。</summary>
/// <remarks>图谱只读取当前语言。WindowBase 构造时同步广播语言切换，会阻塞等待界面线程的订阅者。</remarks>
public partial class DeviceGraphWindow : FluentWindow
{
    // 图标只在首次打开图谱时解码，后续窗口复用同一份小尺寸 PNG。
    private static readonly Lazy<string> Logo = new(CreateLogo);

    /// <summary>将 WPF 资源缩至三倍显示尺寸，避免把整张原图写入 WebView2 内嵌文档。</summary>
    private static string CreateLogo()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Snet.Iot.Daq;component/resources/image/nuget.png");
        image.DecodePixelWidth = 96;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private readonly ConsoleDeviceModel? _device;
    // 启动阶段限制等待时间，页面就绪后改为每秒刷新，不额外创建后台轮询任务。
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(15) };
    /// <summary>当前窗口独占的图谱版本，多个窗口分别维护自己的增量基线。</summary>
    private readonly GraphSession _frames = new();
    /// <summary>限制正在计算的帧和等待 WebView2 确认的帧总数不超过一张。</summary>
    private readonly GraphDelivery _delivery = new();
    private bool _preparing;
    /// <summary>语言切换或页面请求重同步后，禁止把旧视图尚未发出的差量投递给新视图。</summary>
    private int _generation;
    private bool _closed;
    private bool _light;

    /// <summary>在所属控制台居中显示。小屏幕按工作区缩小默认尺寸，保留最大化与还原能力。</summary>
    /// <param name="device">点击图谱按钮的采集卡片，工具栏入口为空。</param>
    public DeviceGraphWindow(ConsoleDeviceModel? device = null)
    {
        InitializeComponent();
        _device = device;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        UpdateLabels();
        Loaded += LoadGraph;
        _refresh.Tick += OnLoadTimeout;
    }

    /// <summary>两个入口共用同一模态窗口，关闭后将键盘焦点交回原按钮。</summary>
    /// <param name="button">触发本次打开的控制台或设备卡片按钮。</param>
    /// <param name="device">初次定位的设备，默认为全部设备。</param>
    internal static void Open(FrameworkElement button, ConsoleDeviceModel? device = null)
    {
        new DeviceGraphWindow(device) { Owner = Window.GetWindow(button) }.ShowDialog();
        if (MenuFocus.CanRestore(button)) button.Focus();
    }

    /// <summary>先设置原生加载层和浏览器底色，再让内嵌页面使用同一主题，避免浅色模式打开时闪黑。</summary>
    private void ApplyTheme(bool light)
    {
        _light = light;
        var background = light ? System.Drawing.Color.FromArgb(235, 242, 249) : System.Drawing.Color.FromArgb(7, 19, 35);
        Background = new SolidColorBrush(Color.FromRgb(background.R, background.G, background.B));
        LoadingText.Foreground = CloseButton.Foreground = light ? Brushes.DarkSlateGray : Brushes.LightBlue;
        Surface.DefaultBackgroundColor = background;
        if (Loading.Visibility == Visibility.Collapsed)
            Surface.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { theme = ThemeName }));
    }

    /// <summary>与 Web 根元素的 data-theme 取值一致，不在图谱内保存第二份主题偏好。</summary>
    private string ThemeName => _light ? "light" : "dark";

    /// <summary>语言通知可能来自后台线程，异步入队以免阻塞窗口构造或主题初始化。</summary>
    private void OnLanguageChanged(object? sender, EventLanguageResult e) => Dispatcher.InvokeAsync(UpdateLabels);

    /// <summary>更新原生窗口和图谱词条，保留当前设备、筛选条件与已积累的历史曲线。</summary>
    private void UpdateLabels()
    {
        if (_closed) return;
        Title = App.Translate("设备通信图谱") + (_device is null ? "" : " · " + _device.DeviceName);
        CloseButton.ToolTip = App.Translate("关闭");
        if (Loading.Visibility == Visibility.Collapsed)
        {
            // 文档重新装入词条后需要一张完整帧，后续仍只推送指标。
            InvalidateFrame();
            Surface.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { labels = CommunicationGraph.Labels(App.Translate) }));
        }
        else
            LoadingText.Text = !IsLoaded || _refresh.IsEnabled ? Title + "…" : App.Translate("图谱加载失败");
    }

    /// <summary>主题改变时只替换配色，不重新导航或清空当前选择和历史采样。</summary>
    private void OnSkinChanged(object? sender, EventSkinResult e)
    {
        if (e.Skin is not { } skin) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!_closed) ApplyTheme(skin == SkinType.Light);
        });
    }

    /// <summary>由系统按当前显示器工作区最大化窗口，避免在 WebView2 外留出任务栏高度的空白。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(InteropHelper.Handle)?.AddHook(ApplyWorkArea);
    }

    /// <summary>最大化位置相对于显示器原点。Win32 均使用物理像素，无需按 WPF 的 DPI 再次换算。</summary>
    private static IntPtr ApplyWorkArea(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WindowHandler.WM_GETMINMAXINFO) return IntPtr.Zero;

        var monitor = WindowHandler.MonitorFromWindow(hwnd, WindowHandler.MONITOR_DEFAULTTONEAREST);
        var info = new WindowHandler.MONITORINFO();
        if (!WindowHandler.GetMonitorInfo(monitor, info)) return IntPtr.Zero;

        var work = info.rcWork;
        var limits = Marshal.PtrToStructure<WindowHandler.MINMAXINFO>(lParam);
        limits.ptMaxPosition.x = work.left - info.rcMonitor.left;
        limits.ptMaxPosition.y = work.top - info.rcMonitor.top;
        limits.ptMaxSize.x = work.right - work.left;
        limits.ptMaxSize.y = work.bottom - work.top;
        Marshal.StructureToPtr(limits, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>复用现有 WebView2 运行时。仅将受信任的静态脚本写入文档，所有动态数据均通过 JSON 消息传输。</summary>
    private async void LoadGraph(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadGraph;
        _refresh.Start();
        try
        {
            // Snet 切换皮肤时同步更新 Wpf.Ui，优先使用当前界面的实际主题。
            var theme = ApplicationThemeManager.GetAppTheme();
            ApplyTheme(theme == ApplicationTheme.Light || (theme == ApplicationTheme.Unknown && SkinHandler.GetSkin() == SkinType.Light));
            SkinHandler.OnSkinEvent += OnSkinChanged;
            LanguageHandler.OnLanguageEvent += OnLanguageChanged;
            // 相对路径会被 WebView2 解析到宿主程序目录，安装在只读目录时会初始化失败。
            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Snet.Iot.Daq", "Graph");
            var environment = await CoreWebView2Environment.CreateAsync(null, cache);
            if (_closed || !_refresh.IsEnabled) return;
            await Surface.EnsureCoreWebView2Async(environment);
            if (_closed || !_refresh.IsEnabled) return;
            var browser = Surface.CoreWebView2;
            browser.Settings.AreDefaultContextMenusEnabled = false;
            browser.Settings.AreDevToolsEnabled = false;
            browser.Settings.IsZoomControlEnabled = false;
            browser.WebMessageReceived += OnGraphMessage;
            // NavigateToString 初次导航使用 data:，完成后消息来源才是 about:blank。
            // 只允许这一次宿主发起的内嵌文档导航，后续跳转和新窗口一律禁止。
            var initialNavigation = true;
            browser.NavigationStarting += (_, args) =>
            {
                args.Cancel |= !initialNavigation ||
                    !(args.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) || args.Uri == "about:blank");
                initialNavigation = false;
            };
            browser.NewWindowRequested += (_, args) => args.Handled = true;
            browser.ProcessFailed += (_, args) =>
            {
                // 渲染器异常退出后停止向失效页面推送，控制台仍可重新打开图谱。
                if (!_closed && args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Dispatcher.InvokeAsync(Close);
            };
            using var stream = CommunicationGraph.OpenScript();
            using var reader = new StreamReader(stream);
            var script = reader.ReadToEnd();
            browser.NavigateToString($$"""
                <!doctype html><html data-theme="{{ThemeName}}"><meta charset="utf-8">
                <style>body { margin:0 } #surface { height:100vh }</style>
                <div id="surface" data-logo="{{Logo.Value}}"></div>
                <script type="module">
                {{script}}
                openWindow(document.getElementById('surface'));
                </script>
                """);
        }
        catch (Exception ex)
        {
            // 用户在初始化过程中退出时，WebView2 可能因释放而结束异步操作。
            if (!_closed) ShowLoadFailure(ex.Message);
        }
    }

    /// <summary>覆盖环境创建、浏览器初始化以及脚本未发出就绪消息三种超时。</summary>
    private void OnLoadTimeout(object? sender, EventArgs e) => ShowLoadFailure("WebView2 timeout");

    /// <summary>在当前窗口内提示失败，保留 WPF 关闭按钮，避免再打开一个依赖语言初始化的窗口。</summary>
    private void ShowLoadFailure(string reason)
    {
        _refresh.Stop();
        LoadingText.Text = App.Translate("图谱加载失败");
        Snet.Log.LogHelper.Error($"{LoadingText.Text}：{reason}");
    }

    /// <summary>仅接受图谱页面约定的就绪、数据重同步、切换窗口及关闭指令，禁止从页面调用任意宿主方法。</summary>
    private void OnGraphMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || !_refresh.IsEnabled || e.Source != "about:blank") return;
        var message = e.TryGetWebMessageAsString();
        switch (message)
        {
            case "ready" when Loading.Visibility == Visibility.Visible:
                _refresh.Stop();
                _refresh.Tick -= OnLoadTimeout;
                _refresh.Interval = TimeSpan.FromSeconds(1);
                _refresh.Tick += UpdateGraph;
                Loading.Visibility = Visibility.Collapsed;
                Surface.Visibility = Visibility.Visible;
                if (MenuFocus.CanRestore(Surface)) Surface.Focus();
                Surface.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { theme = ThemeName, labels = CommunicationGraph.Labels(App.Translate) }));
                UpdateGraph(this, EventArgs.Empty);
                _refresh.Start();
                break;
            case "resync":
                // 先标记失效，下一次定时刷新重发拓扑，避免在 WebView2 消息回调中递归推送。
                _delivery.Acknowledge(_delivery.Pending);
                InvalidateFrame();
                break;
            case string ack when ack.StartsWith("ack:", StringComparison.Ordinal) &&
                long.TryParse(ack.AsSpan(4), out var sequence):
                _delivery.Acknowledge(sequence);
                break;
            case "toggle":
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                Surface.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { maximized = WindowState == WindowState.Maximized }));
                break;
            case "close":
                // 退出 WebView2 消息回调后再销毁宿主，避免在 COM 回调中重入。
                Dispatcher.InvokeAsync(Close);
                break;
        }
    }

    /// <summary>失效通知不等待后台取帧，旧帧即使已经消费重同步标记，丢弃时仍会补发请求。</summary>
    private void InvalidateFrame()
    {
        _generation++;
        _frames.Resync();
    }

    /// <summary>按秒取帧。设备列表属于界面线程，计数差量与 JSON 序列化在线程池完成，慢帧期间跳过额外时钟。</summary>
    private async void UpdateGraph(object? sender, EventArgs e)
    {
        if (_closed || _preparing) return;
        _preparing = true;
        try
        {
            if (_delivery.Pending != 0)
            {
                if (_delivery.ProbeDue(Environment.TickCount64))
                {
                    _frames.Resync();
                    Surface.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { probe = _delivery.Pending }));
                }
                return;
            }
            var generation = _generation;
            var initialId = _device?.GraphId;
            var sources = GlobalConfigModel.TrayDevices.Select(item => item.GraphSource()).ToArray();
            var maximized = WindowState == WindowState.Maximized;
            var payload = await Task.Run(() => JsonSerializer.Serialize(new
            {
                data = _frames.NextDelta(initialId, sources), maximized
            }));
            if (_closed) return;
            if (generation != _generation)
            {
                _frames.Resync();
                return;
            }
            Surface.CoreWebView2.PostWebMessageAsJson(payload);
            _delivery.Sent(_frames.Sequence, Environment.TickCount64);
        }
        catch (Exception ex)
        {
            // WebView2 关闭、序列化异常或运行时已重建时，不能沿用未投递的数值作为下一次差量的依据。
            _frames.Resync();
            if (!_closed) Snet.Log.LogHelper.Error($"{App.Translate("图谱加载失败")}：{ex.Message}");
        }
        finally { _preparing = false; }
    }

    /// <summary>释放计时器与浏览器，防止关闭后继续持有设备模型。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SkinHandler.OnSkinEvent -= OnSkinChanged;
        LanguageHandler.OnLanguageEvent -= OnLanguageChanged;
        _refresh.Stop();
        _refresh.Tick -= OnLoadTimeout;
        _refresh.Tick -= UpdateGraph;
        if (Surface.CoreWebView2 is { } browser) browser.WebMessageReceived -= OnGraphMessage;
        Surface.Dispose();
        base.OnClosed(e);
    }
}
