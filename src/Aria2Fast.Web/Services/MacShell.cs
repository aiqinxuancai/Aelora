using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aria2Fast.Web.Services;

public static class MacShell
{
    public static void ShowErrorDialog(string title, string message)
    {
        // Pass strings through AppleScript's argv to avoid interpolating them into executable source.
        const string script = """
            on run argv
                display dialog (item 2 of argv) with title (item 1 of argv) buttons {"好"} default button 1 with icon stop
            end run
            """;
        var start = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
        foreach (var value in new[] { "-e", script, "--", title, message }) start.ArgumentList.Add(value);
        try
        {
            using var dialog = Process.Start(start);
            dialog?.WaitForExit();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine("显示 macOS 错误提示失败：" + ex.Message);
        }
    }

    public static void DetachFromLauncher()
    {
        if (SetSessionId() < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法将后台服务与启动器分离");
    }

    public static void StopDetachedProcess(int processId) => _ = Kill(processId, 15); // SIGTERM

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setsid", SetLastError = true)]
    private static extern int SetSessionId();

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "kill")]
    private static extern int Kill(int processId, int signal);
}
