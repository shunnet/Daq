namespace Snet.Iot.Daq.tray;

/// <summary>菜单只传递动作和稳定标识。命令执行时由主窗口再解析当前设备及服务。</summary>
internal enum TrayAction
{
    /// <summary>恢复工作台。</summary>
    Show,
    /// <summary>全部或单台采集设备图谱。</summary>
    Graph,
    /// <summary>打开按来源筛选的运行记录。</summary>
    Logs,
    /// <summary>异常记录。</summary>
    Faults,
    /// <summary>恢复时间与持续时长。</summary>
    Recoveries,
    /// <summary>打开当前日志目录。</summary>
    Folder,
    /// <summary>复制不含连接参数的运行摘要。</summary>
    Copy,
    /// <summary>启动指定设备或所有未运行设备。</summary>
    Start,
    /// <summary>停止指定设备或所有运行设备。</summary>
    Stop,
    /// <summary>仅重试当前仍有故障的设备。</summary>
    Retry,
    /// <summary>按控制台刷新规则重新加载配置。</summary>
    Refresh,
    /// <summary>按指定内置服务显示启动配置。</summary>
    StartService,
    /// <summary>只保存指定内置服务的参数，运行中的实例保持原有监听端口。</summary>
    EditService,
    /// <summary>停止指定内置服务。</summary>
    StopService,
    /// <summary>有序退出程序。</summary>
    Exit
}
