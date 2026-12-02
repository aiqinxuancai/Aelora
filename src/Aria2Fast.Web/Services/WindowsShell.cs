using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;

namespace Aria2Fast.Web.Services;

/// <summary>
/// Native Windows desktop helpers (COM shortcut creation, clipboard, error dialog, embedded icon loading,
/// and CommandLineToArgvW-safe quoting) without relying on VBScript, Windows Script Host, or PowerShell.
/// </summary>
public static class WindowsShell
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;
    private const uint MbSetForeground = 0x00010000;
    private const uint LrDefaultColor = 0x00000000;
    private const int IdiApplication = 32512;

    /// <summary>Quotes a single argument following Microsoft's CommandLineToArgvW rules.</summary>
    public static string QuoteArgument(string value)
    {
        if (value.Length == 0) return "\"\"";
        var needsQuotes = false;
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || ch == '"') { needsQuotes = true; break; }
        }
        if (!needsQuotes) return value;
        var builder = new StringBuilder(value.Length + 8);
        builder.Append('"');
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\') { backslashes++; continue; }
            if (ch == '"')
            {
                builder.Append('\\', backslashes * 2 + 1);
                builder.Append('"');
            }
            else
            {
                if (backslashes > 0) builder.Append('\\', backslashes);
                builder.Append(ch);
            }
            backslashes = 0;
        }
        if (backslashes > 0) builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }

    public static string FormatCommandLine(IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Select(QuoteArgument));

    [SupportedOSPlatform("windows")]
    public static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string workingDirectory, string iconPath, int iconIndex, string description)
    {
        RunSta(() =>
        {
            var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))
                ?? throw new InvalidOperationException("无法初始化 Windows 快捷方式组件");
            var instance = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("无法创建 Windows 快捷方式对象");
            try
            {
                var link = (IShellLinkW)instance;
                link.SetPath(targetPath);
                if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
                if (!string.IsNullOrEmpty(workingDirectory)) link.SetWorkingDirectory(workingDirectory);
                if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, iconIndex);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                ((IPersistFile)instance).Save(shortcutPath, false);
            }
            finally
            {
                Marshal.FinalReleaseComObject(instance);
            }
        });
    }

    [SupportedOSPlatform("windows")]
    public static (string TargetPath, string Arguments, string WorkingDirectory, string IconPath, int IconIndex, string Description) ReadShortcut(string shortcutPath)
    {
        (string, string, string, string, int, string) result = default;
        RunSta(() =>
        {
            var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))
                ?? throw new InvalidOperationException("无法初始化 Windows 快捷方式组件");
            var instance = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("无法创建 Windows 快捷方式对象");
            try
            {
                ((IPersistFile)instance).Load(shortcutPath, 0);
                var link = (IShellLinkW)instance;
                var path = new StringBuilder(1024);
                link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
                var args = new StringBuilder(2048);
                link.GetArguments(args, args.Capacity);
                var workDir = new StringBuilder(1024);
                link.GetWorkingDirectory(workDir, workDir.Capacity);
                var icon = new StringBuilder(1024);
                link.GetIconLocation(icon, icon.Capacity, out var iconIndex);
                var desc = new StringBuilder(1024);
                link.GetDescription(desc, desc.Capacity);
                result = (path.ToString(), args.ToString(), workDir.ToString(), icon.ToString(), iconIndex, desc.ToString());
            }
            finally
            {
                Marshal.FinalReleaseComObject(instance);
            }
        });
        return result;
    }

    [SupportedOSPlatform("windows")]
    public static bool SetClipboardText(string text)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard()) return false;
                    var bytes = Encoding.Unicode.GetBytes(text + '\0');
                    var handle = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
                    if (handle == IntPtr.Zero) return false;
                    var locked = GlobalLock(handle);
                    if (locked == IntPtr.Zero) { GlobalFree(handle); return false; }
                    try { Marshal.Copy(bytes, 0, locked, bytes.Length); }
                    finally { GlobalUnlock(handle); }
                    if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero) { GlobalFree(handle); return false; }
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    public static void ShowErrorBox(string title, string message) =>
        _ = MessageBoxW(IntPtr.Zero, message, title, MbOk | MbIconError | MbSetForeground);

    [SupportedOSPlatform("windows")]
    public static void DestroyIconHandle(IntPtr handle)
    {
        if (handle != IntPtr.Zero) DestroyIcon(handle);
    }

    [SupportedOSPlatform("windows")]
    public static (IntPtr Handle, bool Owns) LoadAppIcon(int width, int height)
    {
        try
        {
            using var stream = typeof(WindowsShell).Assembly.GetManifestResourceStream("Aria2Fast.Web.wwwroot.favicon.ico");
            if (stream is not null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var ico = ms.ToArray();
                var entry = SelectIcoEntry(ico, width, height);
                if (entry is { Length: > 0 })
                {
                    var handle = CreateIconFromResourceEx(entry, (uint)entry.Length, true, 0x00030000, width, height, LrDefaultColor);
                    if (handle != IntPtr.Zero) return (handle, true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception) { }
        return (LoadIconW(IntPtr.Zero, new IntPtr(IdiApplication)), false);
    }

    /// <summary>Selects the best-matching image frame from a multi-resolution .ico buffer.</summary>
    public static byte[]? SelectIcoEntry(byte[] ico, int desiredWidth, int desiredHeight)
    {
        if (ico.Length < 6) return null;
        var type = BitConverter.ToUInt16(ico, 2);
        var count = BitConverter.ToUInt16(ico, 4);
        if (type != 1 || count == 0 || ico.Length < 6 + count * 16) return null;
        var target = Math.Max(desiredWidth, desiredHeight);
        (int Size, int Offset, int Length)? best = null;
        for (var i = 0; i < count; i++)
        {
            var pos = 6 + i * 16;
            var w = ico[pos] == 0 ? 256 : ico[pos];
            var h = ico[pos + 1] == 0 ? 256 : ico[pos + 1];
            var length = BitConverter.ToInt32(ico, pos + 8);
            var offset = BitConverter.ToInt32(ico, pos + 12);
            if (length <= 0 || offset < 0 || offset + length > ico.Length) continue;
            var size = Math.Max(w, h);
            if (best is null || IsBetterIconSize(size, best.Value.Size, target))
                best = (size, offset, length);
        }
        if (best is null) return null;
        var slice = new byte[best.Value.Length];
        Buffer.BlockCopy(ico, best.Value.Offset, slice, 0, best.Value.Length);
        return slice;
    }

    private static bool IsBetterIconSize(int candidate, int current, int target)
    {
        var candidateFits = candidate >= target;
        var currentFits = current >= target;
        if (candidateFits != currentFits) return candidateFits;
        return candidateFits ? candidate < current : candidate > current;
    }

    [SupportedOSPlatform("windows")]
    private static void RunSta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) { action(); return; }
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] presbits, uint dwResSize, [MarshalAs(UnmanagedType.Bool)] bool fIcon, uint dwVer, int cxDesired, int cyDesired, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
