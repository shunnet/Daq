using Snet.Iot.Daq.Core.services;
using Snet.Iot.Daq.tray;
using System.ComponentModel;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace Snet.Iot.Daq.viewModel;

/// <summary>内置服务的 WPF 绑定适配器。控制台与托盘共用同一个状态，显示时读取当前语言。</summary>
public sealed class ConsoleServiceState : BuiltInServiceState
{
    /// <summary>创建本地服务操作入口，运行状态由控制台在界面线程更新。</summary>
    /// <param name="mqtt">为真表示 MQTT，否则表示 OPC UA。</param>
    internal ConsoleServiceState(bool mqtt) : base(mqtt) { }

    /// <summary>托盘、快捷面板和详情使用同一个操作判定，忙碌时仅展示进度。</summary>
    internal TrayAction ToggleAction => Running == true ? TrayAction.StopService : TrayAction.StartService;

    /// <summary>当前操作的图标。失败重试与常规启动使用不同符号。</summary>
    public Symbol ActionIcon => IsBusy ? Symbol.Clock20 : Running switch
    {
        true => Symbol.Stop20,
        false => Symbol.ArrowClockwise20,
        null => Symbol.Play20
    };

    /// <summary>最近一次服务故障的本地化说明。</summary>
    public string? Error => ErrorKey is string key ? App.Translate(key) : null;

    /// <summary>紧凑按钮和托盘菜单使用的短文案。</summary>
    public string ActionText => App.Translate(ActionKey);

    /// <summary>详情区使用的完整动作名称。</summary>
    public string DetailActionText => App.Translate(DetailActionKey);

    /// <summary>展示当前运行状态，区分启动失败和停止失败。</summary>
    public string StatusText => App.Translate(StatusKey);

    /// <summary>详情中的故障描述，仅在端口冲突时包含实际失败端口。</summary>
    public new string? FailureText => base.FailureText(App.Translate);

    /// <summary>根据上次失败原因和保存配置提供重试建议。</summary>
    public new string FailureHint => base.FailureHint(App.Translate);

    /// <summary>显示正在使用的端口，未配置时显示对应提示。</summary>
    public new string PortText => base.PortText(App.Translate);

    /// <summary>显示已保存但尚未用于运行实例的端口。</summary>
    public new string? PendingHint => base.PendingHint(App.Translate);

    /// <summary>将公共状态变更映射到受影响的 WPF 属性，避免重新加载配置或刷新无关控件。</summary>
    /// <param name="e">变更属性的名称。</param>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(ActionKey):
                OnPropertyChanged(nameof(ActionIcon));
                OnPropertyChanged(nameof(ActionText));
                break;
            case nameof(DetailActionKey):
                OnPropertyChanged(nameof(DetailActionText));
                break;
            case nameof(StatusKey):
                OnPropertyChanged(nameof(StatusText));
                break;
            case nameof(ErrorKey):
                OnPropertyChanged(nameof(Error));
                OnPropertyChanged(nameof(FailureText));
                OnPropertyChanged(nameof(FailureHint));
                break;
            case nameof(HasConfiguration):
            case nameof(Port):
                OnPropertyChanged(nameof(PortText));
                OnPropertyChanged(nameof(FailureHint));
                break;
            case nameof(PendingPort):
                OnPropertyChanged(nameof(PendingHint));
                break;
        }
    }

    /// <summary>切换语言后重读所有依赖翻译的绑定，不重置服务状态和端口。</summary>
    internal void RefreshLabels()
    {
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(DetailActionText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(FailureText));
        OnPropertyChanged(nameof(FailureHint));
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(PendingHint));
    }
}
