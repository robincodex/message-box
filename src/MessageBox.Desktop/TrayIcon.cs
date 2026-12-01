using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MessageBox.Desktop;

/// <summary>
/// 通过 Shell_NotifyIcon 提供托盘图标、右键菜单和系统通知；必须在 UI 线程创建和释放。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class TrayIcon : IDisposable
{
    /// <summary>
    /// 获取托盘回调使用的窗口消息（WM_APP + 1）。
    /// </summary>
    private const uint CallbackMessage = 0x8001;

    /// <summary>
    /// 获取右键菜单“显示”命令标识。
    /// </summary>
    private const int MenuOpen = 1;

    /// <summary>
    /// 获取右键菜单“退出”命令标识。
    /// </summary>
    private const int MenuExit = 2;

    /// <summary>
    /// 获取隐藏窗口的类名。
    /// </summary>
    private const string ClassName = "MessageBox.Desktop.Tray";

    /// <summary>
    /// 获取当前唯一实例，供静态窗口过程转发消息。
    /// </summary>
    private static TrayIcon? s_current;

    /// <summary>
    /// 获取资源管理器重启后广播的消息，用于重新添加图标。
    /// </summary>
    private static readonly uint s_taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    /// <summary>
    /// 获取创建托盘的 UI 上下文，事件处理在此上下文中执行以便异常交给界面框架处理。
    /// </summary>
    private readonly SynchronizationContext _ui;

    /// <summary>
    /// 获取接收托盘回调的隐藏窗口句柄。
    /// </summary>
    private readonly nint _window;

    /// <summary>
    /// 获取托盘图标句柄。
    /// </summary>
    private readonly nint _icon;

    /// <summary>
    /// 获取图标是否由本实例加载并负责销毁。
    /// </summary>
    private readonly bool _ownsIcon;

    /// <summary>
    /// 获取鼠标悬停提示。
    /// </summary>
    private readonly string _tooltip;

    /// <summary>
    /// 获取右键菜单“显示”文本。
    /// </summary>
    private readonly string _openLabel;

    /// <summary>
    /// 获取右键菜单“退出”文本。
    /// </summary>
    private readonly string _exitLabel;

    /// <summary>
    /// 在左键单击图标或选择“显示”时触发。
    /// </summary>
    public event Action? OpenRequested;

    /// <summary>
    /// 在选择“退出”时触发。
    /// </summary>
    public event Action? ExitRequested;

    /// <summary>
    /// 在用户点击系统通知时触发。
    /// </summary>
    public event Action? NotificationClicked;

    /// <summary>
    /// 创建隐藏窗口并添加托盘图标。
    /// </summary>
    /// <param name="tooltip">鼠标悬停提示。</param>
    /// <param name="openLabel">“显示”菜单文本。</param>
    /// <param name="exitLabel">“退出”菜单文本。</param>
    public TrayIcon(string tooltip, string openLabel, string exitLabel)
    {
        if (s_current is not null)
            throw new InvalidOperationException("托盘图标已经存在。");
        _ui = SynchronizationContext.Current
            ?? throw new InvalidOperationException("托盘图标必须在 UI 线程创建。");
        _tooltip = tooltip;
        _openLabel = openLabel;
        _exitLabel = exitLabel;
        nint instance = GetModuleHandleW(null);
        fixed (char* className = ClassName)
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                WindowProcedure = &WindowProcedure,
                Instance = instance,
                ClassName = className,
            };
            // 类已注册（例如重复创建）时返回 0，随后的 CreateWindowExW 仍可使用已有类。
            RegisterClassExW(&windowClass);
            _window = CreateWindowExW(0, className, null, 0, 0, 0, 0, 0, 0, 0, instance, 0);
        }
        if (_window == 0)
            throw new InvalidOperationException("无法创建托盘消息窗口。");
        // 优先加载程序内嵌图标（资源 32512），按系统小图标尺寸缩放；没有时使用系统默认图标。
        _icon = LoadImageW(instance, 32512, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0);
        _ownsIcon = _icon != 0;
        if (!_ownsIcon)
            _icon = LoadIconW(0, 32512);
        s_current = this;
        Add();
    }

    /// <summary>
    /// 显示一条系统通知；新通知会替换尚未消失的旧通知。
    /// </summary>
    /// <param name="title">通知标题。</param>
    /// <param name="text">通知正文。</param>
    public void ShowNotification(string title, string text)
    {
        NotifyIconData data = Create(0x10);
        Copy(title, data.InfoTitle, 64);
        Copy(text.Length == 0 ? " " : text, data.Info, 256);
        // NIIF_RESPECT_QUIET_TIME：系统处于专注或演示模式时不打扰。
        data.InfoFlags = 0x80;
        Shell_NotifyIconW(1, &data);
    }

    /// <summary>
    /// 移除托盘图标并销毁隐藏窗口。
    /// </summary>
    public void Dispose()
    {
        if (s_current != this)
            return;
        NotifyIconData data = Create(0);
        Shell_NotifyIconW(2, &data);
        DestroyWindow(_window);
        if (_ownsIcon)
            DestroyIcon(_icon);
        s_current = null;
    }

    /// <summary>
    /// 添加图标并启用第 4 版回调格式；资源管理器重启后也通过此方法恢复。
    /// </summary>
    private void Add()
    {
        // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
        NotifyIconData data = Create(0x01 | 0x02 | 0x04 | 0x80);
        Shell_NotifyIconW(0, &data);
        data.Version = 4;
        Shell_NotifyIconW(4, &data);
    }

    /// <summary>
    /// 创建填好公共字段的图标数据。
    /// </summary>
    /// <param name="flags">本次调用有效的字段标志。</param>
    /// <returns>图标数据。</returns>
    private NotifyIconData Create(uint flags)
    {
        var data = new NotifyIconData
        {
            Size = (uint)sizeof(NotifyIconData),
            Window = _window,
            Id = 1,
            Flags = flags,
            CallbackMessage = CallbackMessage,
            Icon = _icon,
        };
        Copy(_tooltip, data.Tip, 128);
        return data;
    }

    /// <summary>
    /// 在 UI 上下文中显示右键菜单并执行选择的命令。
    /// </summary>
    private void ShowMenu()
    {
        nint menu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, 0, MenuOpen, _openLabel);
            AppendMenuW(menu, 0x800, 0, null);
            AppendMenuW(menu, 0, MenuExit, _exitLabel);
            Point point;
            GetCursorPos(&point);
            // 先激活隐藏窗口，否则点击菜单外部时菜单不会关闭。
            SetForegroundWindow(_window);
            int command = TrackPopupMenuEx(menu, 0x0100 | 0x0002, point.X, point.Y, _window, 0);
            PostMessageW(_window, 0, 0, 0);
            if (command == MenuOpen)
                OpenRequested?.Invoke();
            else if (command == MenuExit)
                ExitRequested?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    /// <summary>
    /// 将字符串截断后复制到以零结尾的定长缓冲区。
    /// </summary>
    /// <param name="value">源字符串。</param>
    /// <param name="destination">目标缓冲区。</param>
    /// <param name="capacity">缓冲区字符数，含结尾零。</param>
    private static void Copy(string value, char* destination, int capacity)
    {
        int length = Math.Min(value.Length, capacity - 1);
        value.AsSpan(0, length).CopyTo(new Span<char>(destination, capacity));
        destination[length] = '\0';
    }

    /// <summary>
    /// 处理隐藏窗口消息：托盘事件投递到 UI 上下文执行，其余交给默认窗口过程。
    /// </summary>
    /// <param name="window">窗口句柄。</param>
    /// <param name="message">消息编号。</param>
    /// <param name="wParam">消息参数。</param>
    /// <param name="lParam">消息参数；第 4 版回调的低位为事件编号。</param>
    /// <returns>消息处理结果。</returns>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        TrayIcon? tray = s_current;
        if (tray is not null && window == tray._window)
        {
            if (message == CallbackMessage)
            {
                Action? action = (uint)(lParam & 0xFFFF) switch
                {
                    // WM_LBUTTONUP、NIN_SELECT、NIN_KEYSELECT
                    0x0202 or 0x0400 or 0x0401 => () => tray.OpenRequested?.Invoke(),
                    // WM_CONTEXTMENU
                    0x007B => tray.ShowMenu,
                    // NIN_BALLOONUSERCLICK
                    0x0405 => () => tray.NotificationClicked?.Invoke(),
                    _ => null,
                };
                if (action is not null)
                    tray._ui.Post(_ => action(), null);
                return 0;
            }
            if (message == s_taskbarCreated)
            {
                tray.Add();
                return 0;
            }
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    /// <summary>
    /// 对应 Win32 WNDCLASSEXW。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        /// <summary>结构大小。</summary>
        public uint Size;

        /// <summary>类样式。</summary>
        public uint Style;

        /// <summary>窗口过程。</summary>
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> WindowProcedure;

        /// <summary>类额外字节。</summary>
        public int ClassExtra;

        /// <summary>窗口额外字节。</summary>
        public int WindowExtra;

        /// <summary>模块句柄。</summary>
        public nint Instance;

        /// <summary>大图标。</summary>
        public nint Icon;

        /// <summary>光标。</summary>
        public nint Cursor;

        /// <summary>背景画刷。</summary>
        public nint Background;

        /// <summary>菜单资源名。</summary>
        public char* MenuName;

        /// <summary>类名。</summary>
        public char* ClassName;

        /// <summary>小图标。</summary>
        public nint SmallIcon;
    }

    /// <summary>
    /// 对应 Win32 NOTIFYICONDATAW。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconData
    {
        /// <summary>结构大小。</summary>
        public uint Size;

        /// <summary>接收回调的窗口。</summary>
        public nint Window;

        /// <summary>图标标识。</summary>
        public uint Id;

        /// <summary>有效字段标志。</summary>
        public uint Flags;

        /// <summary>回调消息。</summary>
        public uint CallbackMessage;

        /// <summary>图标句柄。</summary>
        public nint Icon;

        /// <summary>悬停提示。</summary>
        public fixed char Tip[128];

        /// <summary>图标状态。</summary>
        public uint State;

        /// <summary>状态掩码。</summary>
        public uint StateMask;

        /// <summary>通知正文。</summary>
        public fixed char Info[256];

        /// <summary>回调版本（与超时共用）。</summary>
        public uint Version;

        /// <summary>通知标题。</summary>
        public fixed char InfoTitle[64];

        /// <summary>通知标志。</summary>
        public uint InfoFlags;

        /// <summary>图标 GUID。</summary>
        public Guid Item;

        /// <summary>通知自定义图标。</summary>
        public nint BalloonIcon;
    }

    /// <summary>
    /// 对应 Win32 POINT。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        /// <summary>横坐标。</summary>
        public int X;

        /// <summary>纵坐标。</summary>
        public int Y;
    }

    /// <summary>添加、修改或删除托盘图标。</summary>
    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconW(uint message, NotifyIconData* data);

    /// <summary>获取模块句柄。</summary>
    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(char* name);

    /// <summary>注册窗口类。</summary>
    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WindowClass* windowClass);

    /// <summary>创建窗口。</summary>
    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(
        uint exStyle,
        char* className,
        char* windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter
    );

    /// <summary>销毁窗口。</summary>
    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint window);

    /// <summary>默认窗口过程。</summary>
    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    /// <summary>注册全局窗口消息。</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    /// <summary>创建弹出菜单。</summary>
    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    /// <summary>追加菜单项。</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AppendMenuW(nint menu, uint flags, nuint id, string? text);

    /// <summary>显示菜单并返回选择的命令。</summary>
    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(
        nint menu,
        uint flags,
        int x,
        int y,
        nint window,
        nint parameters
    );

    /// <summary>销毁菜单。</summary>
    [LibraryImport("user32.dll")]
    private static partial int DestroyMenu(nint menu);

    /// <summary>激活窗口。</summary>
    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint window);

    /// <summary>读取光标位置。</summary>
    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(Point* point);

    /// <summary>投递窗口消息。</summary>
    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);

    /// <summary>按尺寸加载图像资源。</summary>
    [LibraryImport("user32.dll")]
    private static partial nint LoadImageW(
        nint instance,
        nint name,
        uint type,
        int width,
        int height,
        uint flags
    );

    /// <summary>加载共享图标。</summary>
    [LibraryImport("user32.dll")]
    private static partial nint LoadIconW(nint instance, nint name);

    /// <summary>销毁图标。</summary>
    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);

    /// <summary>读取系统度量。</summary>
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
