using Snet.Iot.Daq.tray;
using Snet.Windows.Controls.handler;
using Snet.Windows.Core;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Snet.Iot.Daq;

/// <summary>主窗口负责导航、隐藏和恢复。菜单、状态采样、系统图标由托盘控制器统一管理。</summary>
public partial class MainWindow : WindowBase
{
    /// <summary>窗口句柄和视图模型就绪后创建，关闭时释放。</summary>
    private TrayController? _tray;

    /// <summary>记录最小化前的窗口尺寸模式，避免从托盘恢复时丢失最大化状态。</summary>
    private WindowState _previousState = WindowState.Normal;

    /// <summary>仅在控制台清理完毕、应用真正退出时跳过关闭拦截。</summary>
    public bool IsForceClose { get; set; }

    /// <summary>先加载默认控制台，确保托盘操作复用同一个采集会话。</summary>
    public MainWindow()
    {
        InitializeComponent();
        NavigationViewControls.SelectNavigationViewDefaultItem(this, typeof(view.Console), App.LanguageOperate, "mainGrid");
    }

    /// <summary>由 App 在登记单实例句柄后调用。托盘不可用时始终保留可操作的主窗口。</summary>
    internal void InitializeTray()
    {
        _tray ??= new TrayController(this, (ContextMenu)mainGrid.Resources["TrayContextMenu"]);
        if (_tray.Start() && _tray.Preferences.StartHidden)
            HideToTray();
    }

    /// <summary>隐藏前再次验证图标，任务栏重启或注册失败时不会产生无法唤回的后台进程。</summary>
    internal void HideToTray()
    {
        if (_tray?.CanHide() != true) return;
        Hide();
        ShowInTaskbar = false;
    }

    /// <summary>从菜单或图标恢复原有窗口，兼容最小化和仅隐藏两种情况。</summary>
    internal void RestoreFromTray()
    {
        if (IsForceClose) return;
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _previousState;
        Activate();
        Focus();
    }

    /// <summary>按用户偏好拦截最小化，避免还原时重复隐藏。</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized) _previousState = WindowState;
        else if (_tray?.Preferences.MinimizeToTray == true) HideToTray();
    }

    /// <summary>服务面板与托盘共用同一命令入口，串行执行确认、参数编辑、启停和按来源打开日志。</summary>
    /// <param name="action">本次点击时确定的操作，不因异步等待期间状态改变而反向执行。</param>
    /// <param name="service">控制台当前会话内的服务，拒绝已卸载页面的旧请求。</param>
    internal Task ExecuteServiceAsync(TrayAction action, viewModel.ConsoleServiceState service) =>
        _tray?.ExecuteServiceAsync(action, service) ?? Task.CompletedTask;

    /// <summary>所有普通退出入口共用同一确认和异步释放流程。</summary>
    internal Task RequestExitAsync() => _tray?.RequestExitAsync() ?? Task.CompletedTask;

    /// <summary>离开同步关闭事件后再显示确认框和请求 Shutdown，防止重入关闭。</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (IsForceClose || _tray is null)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        if (_tray.Preferences.CloseToTray) HideToTray();
        else Dispatcher.InvokeAsync(RequestExitAsync);
    }

    /// <summary>即使由系统结束会话，也注销消息钩子、计时器和通知图标。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        base.OnClosed(e);
    }
}
