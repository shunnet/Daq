namespace Snet.Iot.Daq.Web.Components.Pages;

/// <summary>控制台单张设备卡片的稳定操作委托。只保存事件入口，不缓存可用状态、界面文案或权限。</summary>
internal sealed class ConsoleCardActions
{
    /// <summary>打开图谱并定位当前设备。</summary>
    internal required Action Graph { get; init; }

    /// <summary>启动本机采集。</summary>
    internal required Func<Task> Collect { get; init; }

    /// <summary>停止当前采集。</summary>
    internal required Func<Task> Stop { get; init; }

    /// <summary>重新尝试采集。</summary>
    internal required Func<Task> Retry { get; init; }

    /// <summary>切换当前卡片的操作菜单。</summary>
    internal required Func<Task> More { get; init; }

    /// <summary>调用设备的 WebApi 启动命令。</summary>
    internal required Func<Task> WebApiStart { get; init; }

    /// <summary>调用设备的 WebApi 停止命令。</summary>
    internal required Func<Task> WebApiStop { get; init; }

    /// <summary>将当前设备的 WebApi 请求示例输出到日志。</summary>
    internal required Func<Task> WebApiExample { get; init; }

    /// <summary>将当前设备加入软启采集。</summary>
    internal required Func<Task> SoftStart { get; init; }

    /// <summary>取消当前设备的软启采集。</summary>
    internal required Func<Task> CancelSoftStart { get; init; }
}
