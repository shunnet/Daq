using Snet.Iot.Daq.Core.handler;
using Snet.Iot.Daq.data;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Iot.Daq.tray;

/// <summary>托盘偏好快照。窗口只在保存成功后替换当前快照，关闭通知总开关时保留各分类选择。</summary>
internal sealed record TrayPreferences
{
    /// <summary>沿用 WPF 端的 UI 配置目录，独立于设备、插件和项目配置。</summary>
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, GlobalConfigModel.UiConfigPath, "TrayPreferences.json");

    /// <summary>本机启动项与当前应用目录绑定，不随配置导入或迁移。</summary>
    private static readonly TrayStartup Startup = new(AppContext.BaseDirectory);

    /// <summary>单击关闭按钮时隐藏到可用的系统托盘，沿用原窗口行为。</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>最小化时是否移除任务栏入口并隐藏到托盘。</summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>当前用户为本目录登记的登录启动状态，仅从 Windows 读取。</summary>
    [JsonIgnore]
    public bool StartWithWindows { get; init; }

    /// <summary>首次显示后是否在确认托盘可用时隐藏主窗口。</summary>
    public bool StartHidden { get; init; }

    /// <summary>主动退出应用时是否请求用户确认。</summary>
    public bool ConfirmExit { get; init; } = true;

    /// <summary>是否在应用图标上叠加运行状态标记。</summary>
    public bool DynamicIcon { get; init; } = true;

    /// <summary>Windows 托盘通知总开关，不影响采集和日志记录。</summary>
    public bool Notifications { get; init; } = true;

    /// <summary>是否提示采集设备进入异常状态。</summary>
    public bool NotifyDaqFailure { get; init; } = true;

    /// <summary>是否提示采集设备从异常中恢复。</summary>
    public bool NotifyDaqRecovery { get; init; } = true;

    /// <summary>是否提示点位质量变化，避免默认推送高频波动。</summary>
    public bool NotifyQuality { get; init; }

    /// <summary>是否提示消息转发异常。</summary>
    public bool NotifyMqFailure { get; init; } = true;

    /// <summary>是否提示消息转发恢复。</summary>
    public bool NotifyMqRecovery { get; init; } = true;

    /// <summary>是否提示本地服务异常。</summary>
    public bool NotifyServiceFailure { get; init; } = true;

    /// <summary>是否提示正常启停操作，默认仅关注异常及恢复。</summary>
    public bool NotifyStartStop { get; init; }

    /// <summary>载入 UI 偏好并独立查询 Windows 登录启动状态，全程不写入。</summary>
    /// <param name="warning">配置损坏或注册表不可读时的诊断回调。</param>
    /// <returns>可用于首次显示的偏好快照。</returns>
    internal static TrayPreferences Load(Action<string> warning) => Load(FilePath, Startup.IsEnabled, warning);

    /// <summary>分别读取配置和登记值，任意一方失败不妨碍另一方生效，保留损坏文件供排查。</summary>
    /// <param name="path">偏好文件的完整路径。</param>
    /// <param name="isEnabled">只读查询当前用户的登录启动状态。</param>
    /// <param name="warning">报告读取失败原因。</param>
    /// <returns>文件缺失或字段缺省时使用对应默认值。</returns>
    internal static TrayPreferences Load(string path, Func<bool> isEnabled, Action<string> warning)
    {
        TrayPreferences settings = new();
        try
        {
            if (File.Exists(path))
                settings = JsonSerializer.Deserialize<TrayPreferences>(File.ReadAllText(path)) ?? settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or SecurityException)
        {
            warning(ex.Message);
        }
        try
        {
            return settings with { StartWithWindows = isEnabled() };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            warning(ex.Message);
            return settings;
        }
    }

    /// <summary>提交一次偏好变更。登录启动状态仅在用户切换此项时写入。</summary>
    /// <param name="previous">调用者上次成功应用的快照。</param>
    /// <returns>成功时调用者可切换快照，失败时由调用者保留旧值并提示错误。</returns>
    internal Task SaveAsync(TrayPreferences previous) => SaveAsync(previous, FilePath, Startup.SetEnabled);

    /// <summary>复用 Core 的同目录临时文件替换逻辑。单独切换登录启动无需写文件，批量保存失败仅撤销本次登记变更。</summary>
    /// <param name="previous">上次成功应用的快照。</param>
    /// <param name="path">偏好文件的完整路径。</param>
    /// <param name="setEnabled">登记或取消登录启动，仅在登记值确有变化时返回真。</param>
    /// <returns>配置文件及本机登记值的提交任务。</returns>
    internal async Task SaveAsync(TrayPreferences previous, string path, Func<bool, bool> setEnabled)
    {
        bool changedStartup = StartWithWindows != previous.StartWithWindows && setEnabled(StartWithWindows);
        if (this == previous with { StartWithWindows = StartWithWindows })
            return;
        try
        {
            await ProjectHandlerCore.WriteToFileAsync(path, JsonSerializer.Serialize(this));
        }
        catch (Exception error) when (changedStartup)
        {
            try
            {
                setEnabled(previous.StartWithWindows);
            }
            catch (Exception rollback)
            {
                throw new AggregateException(error, rollback);
            }
            throw;
        }
    }
}
