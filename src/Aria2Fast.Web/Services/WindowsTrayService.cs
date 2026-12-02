using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aria2Fast.Web.Services;

/// <summary>
/// Lightweight pure-Win32 Windows notification area (system tray) icon so Aria2Fast Web can run cleanly
/// in the background without a console window, while remaining easy to reopen, manage, and exit gracefully.
/// </summary>
public sealed class WindowsTrayService(DesktopService desktop, LocalAriaService local, IHostApplicationLifetime lifetime, ILogger<WindowsTrayService> logger) : IHostedService, IDisposable
{
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmNull = 0x0000;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;
    private const uint WmApp = 0x8000;
    private const uint WmTray = WmApp + 1;
    private const uint WmUpdateTip = WmApp + 2;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;

    private const uint MfString = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint MfChecked = 0x00000008;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmNonotify = 0x0080;

    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private const uint CmdOpen = 1001;
    private const uint CmdCopyUrl = 1002;
    private const uint CmdOpenDownloads = 1003;
    private const uint CmdOpenData = 1004;
    private const uint CmdAutoStart = 1005;
    private const uint CmdShortcut = 1006;
    private const uint CmdRestartAria = 1007;
    private const uint CmdExit = 1008;

    private Thread? thread;
    private IntPtr hwnd;
    private IntPtr iconHandle;
    private bool ownsIcon;
    private uint taskbarCreatedMessage;
    private WndProcDelegate? wndProcDelegate;
    private long lastLeftClickTicks;
    private volatile bool stopping;
    private string? currentUrl;

    public Task StartAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !desktop.Available) return Task.CompletedTask;
        desktop.UrlReady += OnUrlReady;
        if (desktop.BrowserUrl is { Length: > 0 } existing) currentUrl = existing;
        var ready = new ManualResetEventSlim(false);
        thread = new Thread(() => { if (OperatingSystem.IsWindows()) RunLoop(ready); })
        {
            Name = "Aria2Fast.Tray",
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(3), ct);
        ready.Dispose();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        Shutdown();
        return Task.CompletedTask;
    }

    public void Dispose() => Shutdown();

    private void OnUrlReady(string url)
    {
        currentUrl = url;
        if (OperatingSystem.IsWindows() && hwnd != IntPtr.Zero)
            PostMessageW(hwnd, WmUpdateTip, IntPtr.Zero, IntPtr.Zero);
    }

    private void Shutdown()
    {
        if (stopping) return;
        stopping = true;
        desktop.UrlReady -= OnUrlReady;
        if (OperatingSystem.IsWindows())
        {
            var handle = hwnd;
            if (handle != IntPtr.Zero) PostMessageW(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        var t = thread;
        if (t is not null && t.IsAlive && Thread.CurrentThread != t)
            t.Join(TimeSpan.FromSeconds(2));
        thread = null;
    }

    [SupportedOSPlatform("windows")]
    private void RunLoop(ManualResetEventSlim ready)
    {
        var className = "Aria2Fast.Web.Tray." + Environment.ProcessId;
        var hInstance = GetModuleHandleW(null);
        wndProcDelegate = WindowProc;
        try
        {
            taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = wndProcDelegate,
                hInstance = hInstance,
                lpszClassName = className
            };
            if (RegisterClassExW(ref wc) == 0)
            {
                logger.LogWarning("无法注册 Windows 托盘窗口类（错误码 {Error}）", Marshal.GetLastWin32Error());
                return;
            }
            // Top-level hidden window (not HWND_MESSAGE) so it receives TaskbarCreated and WM_ENDSESSION.
            hwnd = CreateWindowExW(0, className, "Aria2Fast Web", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                logger.LogWarning("无法创建 Windows 托盘窗口（错误码 {Error}）", Marshal.GetLastWin32Error());
                return;
            }
            var cx = Math.Max(16, GetSystemMetrics(SmCxSmIcon));
            var cy = Math.Max(16, GetSystemMetrics(SmCySmIcon));
            (iconHandle, ownsIcon) = WindowsShell.LoadAppIcon(cx, cy);
            AddTrayIcon();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "初始化 Windows 系统托盘失败");
            return;
        }
        finally
        {
            ready.Set();
        }

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (ownsIcon && iconHandle != IntPtr.Zero)
        {
            DestroyIcon(iconHandle);
            iconHandle = IntPtr.Zero;
            ownsIcon = false;
        }
        UnregisterClassW(className, hInstance);
        hwnd = IntPtr.Zero;
    }

    [SupportedOSPlatform("windows")]
    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (taskbarCreatedMessage != 0 && msg == taskbarCreatedMessage)
        {
            AddTrayIcon();
            return IntPtr.Zero;
        }
        switch (msg)
        {
            case WmTray:
                var trayEvent = (uint)(lParam.ToInt64() & 0xFFFF);
                if (trayEvent == WmLButtonUp)
                {
                    var now = Environment.TickCount64;
                    if (now - lastLeftClickTicks >= 500)
                    {
                        lastLeftClickTicks = now;
                        OpenUi();
                    }
                }
                else if (trayEvent is WmRButtonUp or WmContextMenu)
                {
                    ShowContextMenu(hWnd);
                }
                return IntPtr.Zero;
            case WmUpdateTip:
                UpdateTrayTip();
                return IntPtr.Zero;
            case WmQueryEndSession:
                return new IntPtr(1);
            case WmEndSession:
                if (wParam != IntPtr.Zero) lifetime.StopApplication();
                return IntPtr.Zero;
            case WmClose:
                DestroyWindow(hWnd);
                return IntPtr.Zero;
            case WmDestroy:
                RemoveTrayIcon(hWnd);
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    [SupportedOSPlatform("windows")]
    private void AddTrayIcon()
    {
        if (hwnd == IntPtr.Zero) return;
        var data = BaseIconData(hwnd);
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = WmTray;
        data.hIcon = iconHandle;
        data.szTip = TooltipText();
        Shell_NotifyIconW(NimAdd, ref data);
    }

    [SupportedOSPlatform("windows")]
    private void UpdateTrayTip()
    {
        if (hwnd == IntPtr.Zero) return;
        var data = BaseIconData(hwnd);
        data.uFlags = NifTip;
        data.szTip = TooltipText();
        Shell_NotifyIconW(NimModify, ref data);
    }

    [SupportedOSPlatform("windows")]
    private void ShowBalloon(string title, string message, bool warning = false)
    {
        var handle = hwnd;
        if (stopping || handle == IntPtr.Zero) return;
        var data = BaseIconData(handle);
        data.uFlags = NifInfo;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = warning ? NiifWarning : NiifInfo;
        Shell_NotifyIconW(NimModify, ref data);
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveTrayIcon(IntPtr hWnd)
    {
        var data = BaseIconData(hWnd);
        Shell_NotifyIconW(NimDelete, ref data);
    }

    [SupportedOSPlatform("windows")]
    private void ShowContextMenu(IntPtr hWnd)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var url = currentUrl ?? desktop.BrowserUrl;
            var readyFlags = string.IsNullOrEmpty(url) ? MfString | MfGrayed : MfString;
            var openLabel = string.IsNullOrEmpty(url) ? "打开界面（启动中…）" : $"打开界面（{url.TrimEnd('/')}）";
            AppendMenuW(menu, readyFlags, CmdOpen, openLabel);
            AppendMenuW(menu, readyFlags, CmdCopyUrl, "复制访问地址");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdOpenDownloads, "打开下载目录");
            AppendMenuW(menu, MfString, CmdOpenData, "打开数据目录");
            AppendMenuW(menu, MfSeparator, 0, null);
            var autoStartFlags = MfString | (desktop.IsAutoStartEnabled() ? MfChecked : 0);
            AppendMenuW(menu, autoStartFlags, CmdAutoStart, "开机自动启动");
            AppendMenuW(menu, MfString, CmdShortcut, "创建桌面快捷方式");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdRestartAria, "重启本地 Aria2");
            AppendMenuW(menu, MfString, CmdExit, "退出 Aria2Fast Web");
            if (!string.IsNullOrEmpty(url)) SetMenuDefaultItem(menu, CmdOpen, 0);

            GetCursorPos(out var pt);
            SetForegroundWindow(hWnd);
            var cmd = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd | TpmNonotify, pt.X, pt.Y, hWnd, IntPtr.Zero);
            PostMessageW(hWnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            if (cmd != 0) HandleCommand(cmd);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    [SupportedOSPlatform("windows")]
    private void HandleCommand(uint cmd)
    {
        try
        {
            switch (cmd)
            {
                case CmdOpen:
                    OpenUi();
                    break;
                case CmdCopyUrl:
                    if ((currentUrl ?? desktop.BrowserUrl) is { Length: > 0 } url)
                    {
                        var ok = WindowsShell.SetClipboardText(url);
                        ShowBalloon("Aria2Fast Web", ok ? "已复制访问地址：" + url : "复制地址失败", !ok);
                    }
                    break;
                case CmdOpenDownloads:
                    desktop.OpenFolder("downloads");
                    break;
                case CmdOpenData:
                    desktop.OpenFolder("data");
                    break;
                case CmdAutoStart:
                    var enable = !desktop.IsAutoStartEnabled();
                    desktop.SetAutoStart(enable);
                    ShowBalloon("Aria2Fast Web", enable ? "已开启开机自动启动（登录后静默驻留托盘）" : "已关闭开机自动启动");
                    break;
                case CmdShortcut:
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await desktop.CreateShortcut(CancellationToken.None);
                            ShowBalloon("Aria2Fast Web", "已创建桌面快捷方式");
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "托盘创建桌面快捷方式失败");
                            ShowBalloon("创建快捷方式失败", ex.Message, warning: true);
                        }
                    });
                    break;
                case CmdRestartAria:
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await local.Restart(CancellationToken.None);
                            ShowBalloon("Aria2Fast Web", local.Error is null ? "本地 Aria2 已重启" : local.Error, warning: local.Error is not null);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "托盘重启本地 Aria2 失败");
                            ShowBalloon("重启 Aria2 失败", ex.Message, warning: true);
                        }
                    });
                    break;
                case CmdExit:
                    lifetime.StopApplication();
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "托盘操作执行失败（命令 {Command}）", cmd);
            ShowBalloon("操作失败", ex.Message, warning: true);
        }
    }

    [SupportedOSPlatform("windows")]
    private void OpenUi()
    {
        if ((currentUrl ?? desktop.BrowserUrl) is not { Length: > 0 } url) return;
        try { DesktopService.OpenBrowser(url); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "从托盘打开浏览器失败");
            ShowBalloon("打开浏览器失败", ex.Message, warning: true);
        }
    }

    private string TooltipText()
    {
        var url = currentUrl ?? desktop.BrowserUrl;
        return Truncate(string.IsNullOrEmpty(url) ? "Aria2Fast Web（正在启动…）" : $"Aria2Fast Web\n{url.TrimEnd('/')}", 127);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static NOTIFYICONDATAW BaseIconData(IntPtr hWnd) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hWnd,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = ""
    };

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);
}
