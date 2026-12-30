using Microsoft.Win32;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Snet.Iot.Daq.tray;

/// <summary>仅管理当前用户为本目录登记的登录启动项。启动命令由本机程序路径构造，不从配置文件读入。</summary>
internal sealed class TrayStartup
{
    /// <summary>当前用户的登录启动项，不需要管理员权限。</summary>
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>区分登录启动和手工启动，以免改变手工指定的工作目录。</summary>
    private const string StartupArgument = "--tray-startup";

    /// <summary>与 Daq 发布目录中的应用宿主对应的绝对路径。</summary>
    private readonly string _executable;

    /// <summary>按安装目录区分登记值，避免一个副本覆盖另一个副本。</summary>
    internal string Name { get; }

    /// <summary>程序路径始终带双引号，仅附加固定的登录启动标记。</summary>
    internal string Command => $"\"{_executable}\" {StartupArgument}";

    /// <summary>规范化路径后生成稳定的登记名称，不创建文件或注册表项。</summary>
    /// <param name="directory">当前应用所在目录。</param>
    internal TrayStartup(string directory)
    {
        _executable = Path.GetFullPath(Path.Combine(directory, "Snet.Iot.Daq.exe"));
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(_executable.ToUpperInvariant()));
        Name = "Snet.Iot.Daq." + Convert.ToHexString(digest.AsSpan(0, 12));
    }

    /// <summary>登录启动没有指定工作目录，加载插件和项目之前切回应用目录，确保相对配置路径有效。</summary>
    /// <param name="args">当前进程接收的命令行参数，不含可执行文件名。</param>
    internal static void PrepareWorkingDirectory(string[] args)
    {
        if (args is [StartupArgument])
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    }

    /// <summary>核对未展开环境变量的实际命令，禁止将同名的其他目标视作本程序。</summary>
    /// <param name="value">注册表中读取的原始值。</param>
    /// <returns>仅当值为当前目录生成的完整启动命令时为真。</returns>
    internal bool Matches(object? value) => value is string text && Command.Equals(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>只读核对当前用户的登记值，未登记时不创建注册表项。</summary>
    /// <returns>本目录的启动命令是否已登记。</returns>
    internal bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return Matches(key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
    }

    /// <summary>只响应用户明确切换登录启动的操作，遇到同名但不同目标的登记值时保留原值。</summary>
    /// <param name="enabled">是否登记本目录的启动命令。</param>
    /// <returns>只有实际创建或删除了登记值才返回真，供偏好写入失败时撤销本次修改。</returns>
    internal bool SetEnabled(bool enabled)
    {
        if (enabled && (Command.Length > 260 || !File.Exists(_executable)))
            throw new InvalidOperationException(App.Translate("无法设置登录启动，请检查程序路径。"));

        using var key = enabled ? Registry.CurrentUser.CreateSubKey(RunKey) : Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (key == null)
            return false;
        var existing = key.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (existing != null && !Matches(existing))
            throw new InvalidOperationException(App.Translate("登录启动项已被其他程序占用。"));
        if (enabled == (existing != null))
            return false;

        if (enabled)
            key.SetValue(Name, Command, RegistryValueKind.String);
        else
            key.DeleteValue(Name, false);
        return true;
    }
}
