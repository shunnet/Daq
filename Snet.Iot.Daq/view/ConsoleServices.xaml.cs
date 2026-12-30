using Snet.Core.handler;
using Snet.Iot.Daq.Core.notifications;
using Snet.Iot.Daq.data;
using Snet.Iot.Daq.tray;
using Snet.Iot.Daq.viewModel;
using Snet.Model.data;
using MqttStep = Snet.Mqtt.service.MqttServiceData.Steps;
using Snet.Windows.Core.data;
using Snet.Windows.Core.@enum;
using SkinHandler = Snet.Windows.Core.handler.SkinHandler;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Symbol = Wpf.Ui.Controls.SymbolRegular;
using Ui = Wpf.Ui.Controls;
using static Snet.Iot.Daq.App;

namespace Snet.Iot.Daq.view;

/// <summary>
/// 控制台的服务入口、快捷面板和详情抽屉。仅管理展示与焦点，服务实例和启停逻辑由当前会话持有。
/// </summary>
public partial class ConsoleServices : UserControl
{
    /// <summary>窄窗下复用同一行模板，隐藏次要按钮的文字并保留辅助名称。</summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(ConsoleServices), new PropertyMetadata(false));

    /// <summary>是否需要为服务面板使用紧凑布局。</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
    }

    /// <summary>只在详情可见期间合并高频日志的重绘请求，服务状态另由属性通知直接更新。</summary>
    private readonly DispatcherTimer _events = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>当前订阅的控制台实例，导航缓存或数据源切换时成对解除事件。</summary>
    private ConsoleModel? _console;

    /// <summary>最近事件列表对应的来源版本，切换协议或语言后丢弃。</summary>
    private long _version = -1;

    /// <summary>详情区数据上下文是原有状态对象，始终与托盘命令引用同一个实例。</summary>
    private ConsoleServiceState? Selected => DetailBody.DataContext as ConsoleServiceState;

    /// <summary>完成界面初始化，尚未显示控制台时不创建定时任务或订阅全局事件。</summary>
    public ConsoleServices()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
        SizeChanged += (_, _) => ArrangeToolbar();
        DataContextChanged += (_, _) => { if (IsLoaded) Observe(DataContext as ConsoleModel); };
        _events.Tick += (_, _) => ReadRecent();
    }

    /// <summary>进入控制台时同步当前状态，包括窗口隐藏期间由托盘完成的操作。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LanguageHandler.OnLanguageEvent += LanguageChanged;
        SkinHandler.OnSkinEvent += SkinChanged;
        ApplyTheme();
        Observe(DataContext as ConsoleModel);
        RefreshLanguage();
        if (Selected != null && IsVisible) _events.Start();
    }

    /// <summary>跟随宿主皮肤切换，避免深色背景下直接使用系统的深蓝强调色。</summary>
    private void SkinChanged(object? sender, EventSkinResult e) => Dispatcher.InvokeAsync(ApplyTheme);

    /// <summary>仅为本面板补充有足够对比度的协议色，其余颜色始终由宿主动态资源提供。</summary>
    private void ApplyTheme()
    {
        bool light = SkinHandler.GetSkin() == SkinType.Light;
        Resources["ServiceAccent"] = light ? Brushes.RoyalBlue : Brushes.LightSkyBlue;
        Resources["UaAccent"] = light ? Brushes.DarkOrchid : Brushes.Plum;
    }

    /// <summary>离开页面或关闭窗口后释放语言订阅和服务引用。</summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LanguageHandler.OnLanguageEvent -= LanguageChanged;
        SkinHandler.OnSkinEvent -= SkinChanged;
        _events.Stop();
        // 皮肤切换会重建宿主模板，同一页在一次布局内经历卸载和重载，不能丢弃当前协议。
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded) Observe(null);
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>真正离开控制台或隐藏到托盘时才收起面板，跳过主题重排引发的瞬间隐藏。</summary>
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsVisible) ClosePanel(false);
            }, DispatcherPriority.ContextIdle);
    }

    /// <summary>服务对象的寿命长于当前视图，避免缓存页面重复注册和展示过期状态。</summary>
    private void Observe(ConsoleModel? console)
    {
        if (ReferenceEquals(_console, console)) return;
        ClosePanel(false);
        if (_console != null)
        {
            _console.MqttServer.PropertyChanged -= StateChanged;
            _console.UaServer.PropertyChanged -= StateChanged;
        }
        _console = console;
        if (console == null) return;
        console.MqttServer.PropertyChanged += StateChanged;
        console.UaServer.PropertyChanged += StateChanged;
        UpdateSummary();
    }

    /// <summary>状态更新由控制台派发到 UI 线程。单个协议的变化不会重排设备列表。</summary>
    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleServiceState.Running)) UpdateSummary();
        if (sender == Selected && e.PropertyName is nameof(ConsoleServiceState.Running)
            or nameof(ConsoleServiceState.HasConfiguration) or nameof(ConsoleServiceState.PendingPort)
            or nameof(ConsoleServiceState.IsBusy))
        {
            UpdateDetails();
            ReadRecent();
        }
    }

    /// <summary>语言事件可在非界面线程触发，已卸载的页面忽略队列中迟到的回调。</summary>
    private void LanguageChanged(object? sender, EventLanguageResult e) => Dispatcher.InvokeAsync(RefreshLanguage);

    /// <summary>静态文本由 Snet 资源扩展更新，动态文案、当前事件和布局依据新语言重算。</summary>
    private void RefreshLanguage()
    {
        if (!IsLoaded || _console == null) return;
        _console.MqttServer.RefreshLabels();
        _console.UaServer.RefreshLabels();
        UpdateSummary();
        UpdateDetails();
        _version = -1;
        ReadRecent();
        ArrangeToolbar();
    }

    /// <summary>保留标题居中；英文和窄窗优先保证服务状态、操作按钮及返回入口不重叠。</summary>
    private void ArrangeToolbar()
    {
        bool english = Translate("控制台") != "控制台";
        double width = ActualWidth;
        double panelWidth = english ? 564 : 476;
        double room = Math.Max(0, width - 12);
        bool compact = width < (english ? 605 : 480);
        IsCompact = room < panelWidth;
        GraphLabel.Visibility = RefreshLabel.Visibility = VisibleWhen(!compact);
        Title.HorizontalAlignment = width < (english ? 1100 : 820) ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Title.Margin = Title.HorizontalAlignment == HorizontalAlignment.Left ? new Thickness(10, 0, 0, 0) : default;
        Title.Visibility = VisibleWhen(width >= (english ? 455 : 356));
        QuickPanel.Width = Math.Min(room, panelWidth);
        double right = compact ? 6 : english ? 92 : 72;
        QuickPanel.Margin = new Thickness(6, 6, Math.Min(right, Math.Max(6, width - panelWidth - 6)), 0);
        DetailsPane.Width = Math.Min(width, english ? 488 : 436);
        MqttIcon.Visibility = UaIcon.Visibility = VisibleWhen(width >= (english ? 458 : 394));
    }

    /// <summary>所有服务均未运行时显示零，启动失败以独立的醒目标记取代数量。</summary>
    private void UpdateSummary()
    {
        if (_console == null) return;
        bool? mqtt = _console.MqttRunning, ua = _console.UaRunning;
        int failures = (mqtt == false ? 1 : 0) + (ua == false ? 1 : 0);
        int running = (mqtt == true ? 1 : 0) + (ua == true ? 1 : 0);
        Summary.Text = failures > 0 ? string.Format(Translate("{0} 项失败"), failures) : $"{running}/2";
        AlertIcon.Visibility = VisibleWhen(failures > 0);
        SummaryBadge.SetResourceReference(Border.BackgroundProperty, failures > 0 ? "SystemFillColorCriticalBackgroundBrush" :
            running == 2 ? "SystemFillColorSuccessBackgroundBrush" : "SubtleFillColorTertiaryBrush");
        SummaryBadge.SetResourceReference(TextBlock.ForegroundProperty, failures > 0 ? "SystemFillColorCriticalBrush" :
            running == 2 ? "SystemFillColorSuccessBrush" : "TextFillColorPrimaryBrush");
    }

    /// <summary>按服务入口切换快捷菜单，不复用上一次详情的选择。</summary>
    private void TogglePanel(object sender, RoutedEventArgs e)
    {
        if (Overlay.IsVisible) ClosePanel(true);
        else ShowList();
    }

    /// <summary>显示快捷面板并将键盘焦点还给原协议；默认从 MQTT 开始。</summary>
    private void ShowList()
    {
        bool ua = Selected != null && Selected == _console?.UaServer;
        _events.Stop();
        DetailBody.DataContext = null;
        Overlay.Visibility = QuickPanel.Visibility = Visibility.Visible;
        DetailsPane.Visibility = Visibility.Collapsed;
        Chevron.Symbol = Symbol.ChevronUp20;
        ServiceToggle.SetResourceReference(BackgroundProperty, "SubtleFillColorTertiaryBrush");
        // 首次展开后行模板才进入可视树，延迟至布局完成再定位，快速切换详情时不抢焦点。
        Dispatcher.InvokeAsync(() =>
        {
            if (QuickPanel.IsVisible && !QuickPanel.IsKeyboardFocusWithin)
                (ua ? UaDetails : MqttDetails).MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, DispatcherPriority.Loaded);
    }

    /// <summary>点击服务名、箭头或详情页签进入对应协议。仅在首次打开时播放滑入动画。</summary>
    private void ShowDetails(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ConsoleServiceState service } || _console == null) return;
        bool opening = !DetailsPane.IsVisible;
        bool mqtt = service == _console.MqttServer;
        QuickPanel.Visibility = Visibility.Collapsed;
        DetailsPane.Visibility = Visibility.Visible;
        DetailBody.DataContext = service;
        SelectTab(MqttTab, mqtt);
        SelectTab(UaTab, !mqtt);
        UpdateDetails();
        DetailScroll.ScrollToTop();
        _version = -1;
        ReadRecent();
        _events.Start();
        if (opening && SystemParameters.ClientAreaAnimation)
        {
            var animation = new DoubleAnimation(42, 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            };
            ((TranslateTransform)DetailsPane.RenderTransform).BeginAnimation(TranslateTransform.XProperty, animation);
        }
        (mqtt ? MqttTab : UaTab).Focus();
    }

    /// <summary>选中协议使用主题强调色，保留当前状态文字和图标。</summary>
    private static void SelectTab(Ui.Button tab, bool selected)
    {
        tab.SetResourceReference(BackgroundProperty, selected ? "SystemFillColorAttentionBackgroundBrush" : "SubtleFillColorSecondaryBrush");
        tab.SetResourceReference(BorderBrushProperty, selected ? "ServiceAccent" : "ControlStrokeColorDefaultBrush");
    }

    /// <summary>对照当前运行结果更新提示，保存后不将配置端口误作正在监听的端口。</summary>
    private void UpdateDetails()
    {
        if (Selected is not { } state) return;
        bool failed = state.Running == false;
        Failure.Visibility = VisibleWhen(failed);
        Readout.Visibility = VisibleWhen(!failed);
        TimeLabel.Text = Translate(state.Running == true ? "启动时间" : "停止时间");
        Hint.Text = state.PendingHint ?? (state.HasConfiguration ? "" : Translate("首次启动前可先保存服务配置。"));
        Hint.Visibility = VisibleWhen(!failed && Hint.Text.Length > 0);
    }

    /// <summary>仅按选中服务读取最近四条，版本未改变时不分配事件行，也不解析原始消息。</summary>
    private void ReadRecent()
    {
        if (!IsVisible || Selected is not { } state ||
            !GlobalConfigModel.TrayNotices.Logs.TryReadRecentService(state.Id, ref _version, out var items)) return;

        NoEvents.Visibility = VisibleWhen(items.Length == 0);
        while (EventList.Children.Count < items.Length)
            EventList.Children.Add(new ContentPresenter { ContentTemplate = (DataTemplate)Resources["RecentServiceEvent"] });

        for (int i = 0; i < EventList.Children.Count; i++)
        {
            var row = (ContentPresenter)EventList.Children[i];
            row.Visibility = VisibleWhen(i < items.Length);
            row.Content = i < items.Length ? new
            {
                Time = items[i].Time.LocalDateTime.ToString("HH:mm:ss"),
                Message = EventSummary(items[i]),
                items[i].IsError
            } : null;
        }
    }

    /// <summary>宿主事件根据资源键重译。驱动只展示消息首行，跳过协议头及 JSON 数据，正文留在运行日志。</summary>
    internal static string EventSummary(TrayLogEntry entry)
    {
        if ((entry.Notice?.TitleKey ?? entry.MessageKey) is string key) return Translate(key);
        string fallback = Translate(entry.IsError ? "服务异常" : "服务事件");
        string message = entry.Message ?? "";
        int json = message.IndexOf('{');
        if (json >= 0)
        {
            try
            {
                using var document = JsonDocument.Parse(message.AsMemory(json));
                if (!document.RootElement.TryGetProperty("Message", out var text) || text.ValueKind != JsonValueKind.String)
                    return fallback;
                message = text.GetString() ?? "";
            }
            catch (JsonException) { return fallback; }
        }
        // 只认所属驱动的固定事件名，避免把客户端标识、主题、消息体或证书路径复制到摘要和悬浮提示。
        int end = message.IndexOf(" ]", StringComparison.Ordinal);
        if (entry.DeviceId == "service:mqtt" && end > 2 && message.StartsWith("[ ", StringComparison.Ordinal))
        {
            string? eventKey = message.AsSpan(2, end - 2) switch
            {
                nameof(MqttStep.服务启动事件) => "MQTT 服务启动成功",
                nameof(MqttStep.服务停止事件) => "MQTT 服务已停止",
                nameof(MqttStep.客户端连接事件) => "MQTT 客户端已连接",
                nameof(MqttStep.客户端断开事件) => "MQTT 客户端已断开",
                nameof(MqttStep.客户端订阅事件) => "MQTT 客户端已订阅主题",
                nameof(MqttStep.客户端取消订阅事件) => "MQTT 客户端已取消订阅",
                nameof(MqttStep.客户端消息事件) => "收到 MQTT 客户端消息",
                nameof(MqttStep.客户端身份验证事件) => entry.IsError ? "MQTT 客户端身份验证失败" : "MQTT 客户端身份验证成功",
                _ => null
            };
            if (eventKey != null) return Translate(eventKey);
        }
        if (entry.DeviceId == "service:ua")
        {
            if (message.StartsWith("证书认证已启用", StringComparison.Ordinal)) return Translate("OPC UA 已启用证书认证");
            if (message.StartsWith("服务端应用证书使用指定证书", StringComparison.Ordinal)) return Translate("OPC UA 已加载指定证书");
        }
        int newline = message.IndexOfAny(['\r', '\n', '{']);
        string first = (newline < 0 ? message : message[..newline]).Trim();
        return first.Length == 0 ? fallback : first;
    }

    /// <summary>由相同控制器处理按钮操作，保留当前页，在弹窗返回后继续查看本次操作的结果。</summary>
    private async Task InvokeAsync(object sender, Func<ConsoleServiceState, TrayAction> action)
    {
        if (sender is not FrameworkElement { DataContext: ConsoleServiceState state } || Window.GetWindow(this) is not MainWindow window) return;
        await window.ExecuteServiceAsync(action(state), state);
        if (IsVisible && Overlay.IsVisible && sender is Ui.Button button && button.IsVisible && window.IsActive)
            button.Focus();
    }

    /// <summary>打开现有参数编辑器，保存后下次启动时使用。</summary>
    private async void EditService(object sender, RoutedEventArgs e) => await InvokeAsync(sender, _ => TrayAction.EditService);

    /// <summary>根据本次点击时的状态发起启动、重试或带确认的停止。</summary>
    private async void ToggleService(object sender, RoutedEventArgs e) => await InvokeAsync(sender, state => state.ToggleAction);

    /// <summary>打开现有运行日志窗口并自动选择协议来源。</summary>
    private async void OpenServiceLog(object sender, RoutedEventArgs e) => await InvokeAsync(sender, _ => TrayAction.Logs);

    /// <summary>从标题栏进入原有全部设备图谱。</summary>
    private void OpenGraph(object sender, RoutedEventArgs e)
    {
        ClosePanel(false);
        DeviceGraphWindow.Open(this);
    }

    /// <summary>返回服务列表而不退出控制台。</summary>
    private void Back(object sender, RoutedEventArgs e) => ShowList();

    /// <summary>关闭详情或使用刷新按钮时同步收起服务面板。</summary>
    private void Dismiss(object sender, RoutedEventArgs e) => ClosePanel(ReferenceEquals(sender, CloseButton));

    /// <summary>点击空白区域只关闭浮层，防止事件落到后面的设备启停按钮。</summary>
    private void DismissOutside(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ClosePanel(true);
    }

    /// <summary>Esc 从详情返回列表，再按一次收起。参数编辑器在独立的对话框中处理自身按键。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !Overlay.IsVisible) return;
        e.Handled = true;
        if (DetailsPane.IsVisible) ShowList();
        else ClosePanel(true);
    }

    /// <summary>收起后停止读取事件并清除详情的上下文，避免后台窗口消耗刷新资源。</summary>
    private void ClosePanel(bool focus)
    {
        _events.Stop();
        DetailBody.DataContext = null;
        Overlay.Visibility = DetailsPane.Visibility = Visibility.Collapsed;
        Chevron.Symbol = Symbol.ChevronDown20;
        ServiceToggle.ClearValue(BackgroundProperty);
        if (focus) ServiceToggle.Focus();
    }

    /// <summary>未显示的区域不参与排版或键盘导航。</summary>
    private static Visibility VisibleWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}
