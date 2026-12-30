using System.Runtime.InteropServices;

namespace Snet.Iot.Daq.tray;

/// <summary>对应 NOTIFYICONDATAW，仅用 NIM_MODIFY 校验或通知，图标注册、图像及鼠标回调始终由 Snet 管理。</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal sealed class TrayShell
{
    /// <summary>当前进程位数下的结构字节数。</summary>
    private readonly int _size = Marshal.SizeOf<TrayShell>();

    /// <summary>接收通知的 Snet 回调窗口。</summary>
    private readonly nint _window;

    /// <summary>当前回调窗口内的 Snet 图标编号。</summary>
    private readonly int _id;

    /// <summary>普通探测时为零，发送气泡时仅设置 NIF_INFO。</summary>
    private readonly uint _flags;

    /// <summary>保留 Snet 已注册的鼠标消息号。</summary>
    private readonly uint _callback;

    /// <summary>保留 Snet 持有的图标句柄。</summary>
    private readonly nint _icon;

    /// <summary>保留悬浮提示的固定缓冲区，不覆盖当前文字。</summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    private readonly string _tooltip = string.Empty;

    /// <summary>不更改现有图标的显示状态。</summary>
    private readonly uint _state;

    /// <summary>没有需要更新的图标状态位。</summary>
    private readonly uint _stateMask;

    /// <summary>通知正文，末尾预留空字符。</summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    private readonly string _message;

    /// <summary>不改变 Snet 使用的托盘协议版本。</summary>
    private readonly uint _version;

    /// <summary>通知标题，末尾预留空字符。</summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    private readonly string _title;

    /// <summary>Windows 内置的信息或警告图标。</summary>
    private readonly uint _infoFlags;

    /// <summary>使用窗口与编号定位，不使用 GUID。</summary>
    private readonly Guid _guid;

    /// <summary>不额外分配气泡图标句柄。</summary>
    private readonly nint _balloon;

    /// <summary>绑定已经注册的 Snet 托盘图标，不提供通知正文时仅检查图标是否存在。</summary>
    /// <param name="window">Snet 注册的回调窗口句柄。</param>
    /// <param name="id">Snet 分配的图标编号。</param>
    /// <param name="title">已按界面语言生成的标题。</param>
    /// <param name="message">已筛选、合并的正文。</param>
    /// <param name="warning">是否使用警告图标。</param>
    internal TrayShell(nint window, int id, string title = "", string? message = null, bool warning = false)
    {
        _window = window;
        _id = id;
        _flags = message == null ? 0u : 0x10u;
        _title = Limit(title, 63);
        _message = Limit(message ?? string.Empty, 255);
        _infoFlags = warning ? 2u : 1u;
    }

    /// <summary>按 Shell 的 UTF-16 缓冲区截断，保留完整代理对和省略号，忽略嵌入空字符之后的内容。</summary>
    /// <param name="text">要传给 Shell 的原文。</param>
    /// <param name="max">允许写入的码元数，不计末尾空字符。</param>
    /// <returns>符合缓冲区大小的文本。</returns>
    internal static string Limit(string text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        int end = text.AsSpan(0, text.Length <= max ? text.Length : max + 1).IndexOf('\0');
        if (end >= 0)
            return text[..end];
        if (text.Length <= max)
            return text;
        int length = max - 1;
        if (length > 0 && char.IsHighSurrogate(text[length - 1]))
            length--;
        return string.Concat(text.AsSpan(0, length), "…");
    }

    /// <summary>直接请求 Shell 确认图标，避免把控件的注册标记当作系统确认。</summary>
    /// <returns>Windows 已接受本次请求。通知是否显示仍取决于系统通知策略。</returns>
    internal bool Send() => _window != 0 && Notify(1, this);

    /// <summary>操作已注册图标，使用 Unicode 字符缓冲区。</summary>
    /// <param name="operation">NIM_MODIFY 操作编号。</param>
    /// <param name="data">图标标识和可选通知内容。</param>
    /// <returns>Shell 返回的操作结果。</returns>
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    private static extern bool Notify(uint operation, [In] TrayShell data);

    /// <summary>获取资源管理器重建任务栏时发送的系统广播编号。</summary>
    /// <param name="name">系统广播消息名称。</param>
    /// <returns>当前会话中注册的消息编号，失败时为零。</returns>
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint RegisterMessage(string name);
}
