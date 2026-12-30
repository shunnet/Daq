using Snet.Iot.Daq.tray;
using System.IO;
using System.Runtime.InteropServices;
using Xunit;

namespace Snet.Iot.Daq.Tests;

/// <summary>隔离验证托盘配置、启动命令和 Windows 通知缓冲区，不修改本机注册表或发送真实通知。</summary>
public sealed class TrayShellTests
{
    /// <summary>首次运行沿用关闭到托盘的行为，恢复旧配置时只接受当前用户的实际登录登记状态。</summary>
    [Fact]
    public void DefaultsAndImportedSettingsDoNotEnableWindowsStartup()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var warnings = new List<string>();
        try
        {
            var settings = TrayPreferences.Load(path, () => false, warnings.Add);
            Assert.True(settings.CloseToTray && settings.ConfirmExit && settings.DynamicIcon && settings.Notifications);
            Assert.True(settings.NotifyDaqFailure && settings.NotifyDaqRecovery && settings.NotifyMqFailure
                && settings.NotifyMqRecovery && settings.NotifyServiceFailure);
            Assert.False(settings.StartHidden || settings.MinimizeToTray || settings.StartWithWindows
                || settings.NotifyQuality || settings.NotifyStartStop);
            Assert.False(File.Exists(path));

            const string imported = """{"StartWithWindows":true,"NotifyDaqFailure":false}""";
            File.WriteAllText(path, imported);
            Assert.Equal(settings with { NotifyDaqFailure = false }, TrayPreferences.Load(path, () => false, warnings.Add));
            Assert.Equal(imported, File.ReadAllText(path));
            Assert.Empty(warnings);

            var denied = TrayPreferences.Load(path, () => throw new UnauthorizedAccessException(), warnings.Add);
            Assert.False(denied.StartWithWindows || denied.NotifyDaqFailure);
            Assert.Single(warnings);

            File.WriteAllText(path, "{");
            Assert.Equal(settings with { StartWithWindows = true }, TrayPreferences.Load(path, () => true, warnings.Add));
            Assert.Equal("{", File.ReadAllText(path));
            Assert.Equal(2, warnings.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>普通偏好切换不触碰注册表，通知总开关与分类选择独立保存，登录启动也不写进 UI 文件。</summary>
    [Fact]
    public async Task PreferencesRoundTripWithoutTouchingRegistration()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var original = new TrayPreferences { StartWithWindows = true };
        var next = original with
        {
            CloseToTray = false, ConfirmExit = false, StartHidden = true, MinimizeToTray = true,
            DynamicIcon = false, Notifications = false, NotifyDaqFailure = false, NotifyDaqRecovery = false,
            NotifyMqFailure = false, NotifyMqRecovery = false, NotifyServiceFailure = false,
            NotifyQuality = true, NotifyStartStop = true
        };
        try
        {
            await next.SaveAsync(original, path, _ => throw new InvalidOperationException());
            string serialized = File.ReadAllText(path);
            Assert.DoesNotContain(nameof(TrayPreferences.StartWithWindows), serialized);
            var warnings = new List<string>();
            Assert.Equal(next, TrayPreferences.Load(path, () => true, warnings.Add));
            Assert.Empty(warnings);

            var changes = new List<bool>();
            await (next with { StartWithWindows = false }).SaveAsync(next, path, value => { changes.Add(value); return true; });
            Assert.Equal([false], changes);
            Assert.Equal(serialized, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>登录启动项被其他目标占用时，保存应报告原错误，配置文件保持原样。</summary>
    [Fact]
    public async Task RefusedStartupChangePreservesExistingPreferences()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var next = new TrayPreferences { StartWithWindows = true, StartHidden = true };
        var conflict = new InvalidOperationException("occupied");
        try
        {
            File.WriteAllText(path, "{}");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                next.SaveAsync(new(), path, _ => throw conflict));
            Assert.Same(conflict, error);
            Assert.Equal("{}", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>目标文件被其他进程占用时，保留完整旧文件，只撤销本次保存实际变更的模拟登记值。</summary>
    /// <param name="changed">模拟本机登记值是否发生了变化。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockedSettingsRollBackOnlyOwnedStartupChanges(bool changed)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var changes = new List<bool>();
        var next = new TrayPreferences { StartWithWindows = true, StartHidden = true };
        try
        {
            File.WriteAllText(path, "{}");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                // Windows 拒绝覆盖未共享删除权限的目标文件时，File.Move 报告访问被拒绝。
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => next.SaveAsync(new(), path, value =>
                {
                    changes.Add(value);
                    return changed;
                }));
            }
            Assert.Equal(changed ? new[] { true, false } : new[] { true }, changes);
            Assert.Equal("{}", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>相同目录不同拼写生成相同登记名，命令完整引用程序路径，拒绝其他目标和附加参数。</summary>
    [Fact]
    public void StartupIsDirectoryScopedAndMatchesOnlyTheExactCommand()
    {
        const string folder = @"C:\Snet 应用\Daq";
        var startup = new TrayStartup(folder);
        var same = new TrayStartup(folder.ToUpperInvariant() + @"\.");
        var other = new TrayStartup(folder + "2");
        Assert.Equal(startup.Name, same.Name);
        Assert.NotEqual(startup.Name, other.Name);
        Assert.Equal("\"C:\\Snet 应用\\Daq\\Snet.Iot.Daq.exe\" --tray-startup", startup.Command);
        Assert.True(startup.Matches(same.Command));
        Assert.False(startup.Matches(other.Command));
        Assert.False(startup.Matches(startup.Command + " extra"));
        Assert.False(startup.Matches(null));
        Assert.False(startup.Matches(1));
    }

    /// <summary>通知标题、正文和悬浮提示按 UTF-16 码元计数，边界处截断保留完整 Emoji。</summary>
    /// <param name="max">固定缓冲区中扣除结尾空字符的长度。</param>
    [Theory]
    [InlineData(63)]
    [InlineData(127)]
    [InlineData(255)]
    public void ShellStringsRespectUnicodeBufferBoundaries(int max)
    {
        string prefix = new('中', max - 2);
        string exact = prefix + "🌐";
        Assert.Same(exact, TrayShell.Limit(exact, max));
        Assert.Equal(prefix + "…", TrayShell.Limit(exact + "!", max));
        Assert.Equal(prefix + "英…", TrayShell.Limit(prefix + "英文!", max));
        Assert.Equal("中", TrayShell.Limit("中\0文", max));
        Assert.Equal("…", TrayShell.Limit("🌐", 1));
    }

    /// <summary>验证 NOTIFYICONDATAW 的平台布局，以及无回调句柄时拒绝隐藏所需的探测结果。</summary>
    [Fact]
    public void MissingCallbackCannotPassShellProbe()
    {
        Assert.Equal(IntPtr.Size == 8 ? 976 : 956, Marshal.SizeOf<TrayShell>());
        Assert.False(new TrayShell(0, 1).Send());
    }
}
