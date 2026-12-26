using Snet.Model.@enum;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>两端共用的插件目录边界。配置中保存的路径可能来自其他安装，不能直接用作替换或递归删除目标。</summary>
public static class PluginDirectory
{
    /// <summary>仅接受当前插件根目录下指定类型的直接子目录，拒绝跨层、临时目录和链接重定向。</summary>
    /// <param name="libraryRoot">当前实例的插件根目录，支持 WPF 相对路径与 Web 绝对路径。</param>
    /// <param name="type">采集或转发插件类型。</param>
    /// <param name="directory">待安装、替换或移除的单个插件目录。</param>
    /// <returns>各层均为普通目录或尚未创建时返回真，路径无法验证时返回假。</returns>
    public static bool IsPackage(string libraryRoot, PluginType type, string? directory)
    {
        if (type is not (PluginType.Daq or PluginType.Mq) || string.IsNullOrWhiteSpace(libraryRoot)
            || string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
            var category = Path.Combine(root, type.ToString().ToLowerInvariant());
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(Path.GetDirectoryName(candidate), category, comparison)) return false;

            var name = Path.GetFileName(candidate);
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || name.EndsWith('.') ||
                name != name.Trim() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            // 路径归一化会折叠上级引用，不能让原始路径经过链接后再跳回同名目录。
            foreach (var part in directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                if (part == "..") return false;
            return IsOrdinaryDirectory(root) && IsOrdinaryDirectory(category) && IsOrdinaryDirectory(candidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>允许尚未创建的目录，文件、符号链接和 Windows 目录联接均不可作为插件目录。</summary>
    private static bool IsOrdinaryDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }
}
