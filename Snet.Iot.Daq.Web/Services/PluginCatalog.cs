using Snet.Iot.Daq.Core.data;
using Snet.Iot.Daq.Core.handler;

namespace Snet.Iot.Daq.Web.Services;

/// <summary>宿主、设备同步、插件设置与下载队列共用的本地插件清单，统一处理跨目录迁移和历史重复条目。</summary>
internal static class PluginCatalog
{
    /// <summary>加载当前清单。变更前必须严格读取，不能用空清单覆盖损坏或正被占用的文件。</summary>
    /// <param name="forUpdate">写操作为真；展示场景允许在读取失败时降级为空列表。</param>
    /// <returns>按插件类名去重并补全本机安装路径的清单快照。</returns>
    internal static List<PluginListModel> Load(bool forUpdate = false)
    {
        if (!File.Exists(WebPaths.PluginListConfigPath)) return [];
        try
        {
            var entries = PluginHandlerCore.GetPluginUIConfig<List<PluginListModel>>(WebPaths.PluginListConfigPath)
                ?? throw new InvalidDataException("插件清单无法读取");
            if (entries.Any(p => p?.PluginDetails is null || string.IsNullOrWhiteSpace(p.Name)))
                throw new InvalidDataException("插件清单包含无效记录");

            foreach (var plugin in entries)
            {
                // 配置可能来自另一个系统，仅取末级包名；即使旧目录仍在，也不能加载或删除原实例目录。
                string original = plugin.PluginDetails.Path;
                string package = string.IsNullOrWhiteSpace(original) ? plugin.Name
                    : Path.GetFileName(original.Replace('\\', '/').TrimEnd('/'));
                var local = Path.Combine(WebPaths.FilePath, plugin.Type.ToString().ToLowerInvariant(), package);
                if (Directory.Exists(local) && PluginDirectory.IsPackage(WebPaths.FilePath, plugin.Type, local))
                    plugin.PluginDetails.Path = local;
            }
            return entries.GroupBy(plugin => (plugin.Type, plugin.Name)).Select(group => group.Last()).ToList();
        }
        catch (Exception) when (!forUpdate)
        {
            return [];
        }
    }

    /// <summary>同一安装目录中的插件来自同一个包，路径比较遵循本机大小写规则。</summary>
    internal static bool SamePath(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
