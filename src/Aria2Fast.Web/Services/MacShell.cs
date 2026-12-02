using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aria2Fast.Web.Services;

public static class MacShell
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int WriteAccess = 2; // W_OK
    private const int ReadOnlyFileSystem = 30; // EROFS
    private const int StandardOutput = 1;

    public static void ShowErrorDialog(string title, string message)
    {
        // Pass strings through AppleScript's argv to avoid interpolating them into executable source.
        const string script = """
            on run argv
                display dialog (item 2 of argv) with title (item 1 of argv) buttons {"好"} default button 1 with icon stop
            end run
            """;
        RunAppleScript(script, title, message, "显示 macOS 错误提示失败：");
    }

    public static void ShowNotification(string title, string message)
    {
        const string script = """
            on run argv
                display notification (item 2 of argv) with title (item 1 of argv)
            end run
            """;
        RunAppleScript(script, title, message, "显示 macOS 通知失败：");
    }

    private static void RunAppleScript(string script, string title, string message, string failure)
    {
        var start = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
        foreach (var value in new[] { "-e", script, "--", title, message }) start.ArgumentList.Add(value);
        try
        {
            using var process = Process.Start(start);
            process?.WaitForExit();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine(failure + ex.Message);
        }
    }

    public static void DetachFromLauncher()
    {
        if (SetSessionId() < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法将后台服务与启动器分离");
    }

    /// <summary>A detached server is reparented to launchd once the launcher that waited for it has exited.</summary>
    public static bool LauncherExited() => GetParentProcessId() == 1;

    /// <summary>True for a mounted disk image or an App Translocation mount, which are read-only and disappear later.</summary>
    public static bool IsOnReadOnlyVolume(string path) =>
        Access(path, WriteAccess) != 0 && Marshal.GetLastPInvokeError() == ReadOnlyFileSystem;

    /// <summary>Whether this user may create and remove entries in the directory, e.g. replace an app in /Applications.</summary>
    public static bool CanWrite(string path) => Access(path, WriteAccess) == 0;

    /// <summary>Points this process's standard output at another open file descriptor.</summary>
    public static void RedirectStandardOutput(int descriptor)
    {
        if (Duplicate(descriptor, StandardOutput) < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法切换日志文件");
    }

    [DllImport(LibSystem, EntryPoint = "setsid", SetLastError = true)]
    private static extern int SetSessionId();

    [DllImport(LibSystem, EntryPoint = "getppid")]
    private static extern int GetParentProcessId();

    [DllImport(LibSystem, EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport(LibSystem, EntryPoint = "dup2", SetLastError = true)]
    private static extern int Duplicate(int descriptor, int target);
}
