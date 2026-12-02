using System.Diagnostics;
using Aria2Fast.Web.Infrastructure;

namespace Aria2Fast.Web.Services;

internal static class MacDesktopLauncher
{
    public const string ServerArgument = "--server";
    public const string LauncherArgument = "--desktop-launcher";
    public const string ChildArgument = "--desktop-child";
    private const string FailurePrefix = "Aria2Fast Web 启动错误：";
    private static readonly TimeSpan StartupWait = TimeSpan.FromSeconds(20);

    public static int Run(AppPaths paths, string[] args)
    {
        if (FindRunningServer(paths.DataDirectory) is { } existing)
        {
            Console.WriteLine("重新打开已有实例：" + existing.Url);
            // A second open right after a fresh start would add another tab next to the one the server just opened.
            if (InstanceLock.ShouldOpenRunningBrowser(existing, DateTimeOffset.UtcNow, autoStart: false))
                OpenRunningInstance(existing.Url);
            return 0;
        }

        Directory.CreateDirectory(paths.DataDirectory);
        var logPath = DesktopLog.PathIn(paths.DataDirectory);
        // No server owns the log here, so it is safe to rotate before the new one appends to it.
        DesktopLog.Rotate(logPath);
        var previousLogLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径");
        // A file-backed descriptor survives this launcher, unlike streams redirected to its pipes.
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("log=$1; shift; exec \"$@\" </dev/null >>\"$log\" 2>&1");
        start.ArgumentList.Add("Aria2Fast.Web");
        start.ArgumentList.Add(logPath);
        start.ArgumentList.Add(executable);
        if (Path.GetFileName(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Aria2Fast.Web.dll"));
        start.ArgumentList.Add(ServerArgument);
        start.ArgumentList.Add(ChildArgument);
        foreach (var arg in args) start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动后台服务");
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < StartupWait)
        {
            if (FindRunningServer(paths.DataDirectory) is not null) return 0;
            if (process.WaitForExit(100))
            {
                if (FindRunningServer(paths.DataDirectory) is not null) return 0;
                var summary = ReadFailure(logPath, previousLogLength) ?? $"后台服务提前退出（退出码 {process.ExitCode}）";
                throw new InvalidOperationException(summary + "\n\n服务日志：\n" + logPath);
            }
        }

        // A slow start is not a failure: aria2 may need up to 15 s per attempt and occupied ports restart the host.
        // Leave the server running. It opens the browser once ready and, finding this launcher gone, reports a later
        // startup failure itself.
        Console.WriteLine($"后台服务仍在启动，完成后会自动打开浏览器。服务日志：{logPath}");
        return 0;
    }

    public static void ReportChildFailure(string message) => Console.Error.WriteLine(FailurePrefix + message);

    private static void OpenRunningInstance(string url)
    {
        try { DesktopService.OpenBrowser(url); }
        catch (Exception ex)
        {
            // The server is healthy; do not let a browser failure surface as a startup failure.
            var message = $"Aria2Fast Web 正在运行，但无法自动打开浏览器：{ex.Message}\n\n请手动访问：{url}";
            Console.Error.WriteLine(message);
            if (!DesktopDialogs.HasTerminal) DesktopDialogs.ShowError("打开浏览器失败", message);
        }
    }

    private static InstanceLock.RunningInstance? FindRunningServer(string dataDirectory)
    {
        if (InstanceLock.ReadRunning(dataDirectory) is not { } running) return null;

        // A previous server may have been killed and its PID reused. The lock proves a server still owns this directory.
        using var staleLock = InstanceLock.TryAcquire(dataDirectory);
        return staleLock is null ? running : null;
    }

    private static string? ReadFailure(string path, long previousLength)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Position = Math.Max(Math.Min(previousLength, stream.Length), stream.Length - 8192);
            using var reader = new StreamReader(stream);
            string? failure = null;
            while (reader.ReadLine() is { } line)
                if (line.StartsWith(FailurePrefix, StringComparison.Ordinal)) failure = line[FailurePrefix.Length..];
            return failure;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
