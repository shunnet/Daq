using Snet.Iot.Daq.Web.Services;
using System.IO;

namespace Snet.Iot.Daq.Tests;

/// <summary>共享 WebPaths 是进程级状态，使用此入口的测试须加入 WebBuiltInServiceTests 独占集合。</summary>
internal static class WebStateFixture
{
    /// <summary>每个测试使用单独目录，终止时等待异步写入完成再恢复原有路径。</summary>
    /// <param name="check">在独立的实际 SQLite 连接和应用状态下执行检查，不得向外传递资源。</param>
    internal static async Task WithStateAsync(Func<AppStateService, LoggerBuffer, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory("snet-web-sync-");
        var path = typeof(WebPaths).GetProperty(nameof(WebPaths.DataDir))!;
        var previous = WebPaths.DataDir;
        try
        {
            path.SetValue(null, directory.FullName);
            Directory.CreateDirectory(WebPaths.UiConfigPath);
            using var db = new DbGate();
            var log = new LoggerBuffer();
            var state = new AppStateService(db, log);
            try { await check(state, log); }
            finally { await state.FlushPendingChangesAsync(); }
        }
        finally
        {
            path.SetValue(null, previous);
            directory.Delete(recursive: true);
        }
    }
}
