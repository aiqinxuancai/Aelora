using System.Diagnostics;
using Aria2Fast.Web.Infrastructure;

namespace Aria2Fast.Web.Services;

internal static class MacDesktopLauncher
{
    public const string ServerArgument = "--server";
    public const string LauncherArgument = "--desktop-launcher";
    public const string ChildArgument = "--desktop-child";
    private const string FailurePrefix = "Aria2Fast Web 启动错误：";

    public static int Run(AppPaths paths, string[] args)
    {
        if (FindRunningServer(paths.DataDirectory) is { } existing)
        {
            DesktopService.OpenBrowser(existing.Url);
            Console.WriteLine("重新打开已有实例：" + existing.Url);
            return 0;
        }

        Directory.CreateDirectory(paths.DataDirectory);
        var logPath = Path.Combine(paths.DataDirectory, "desktop.log");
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
        while (wait.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (FindRunningServer(paths.DataDirectory) is not null) return 0;
            if (process.WaitForExit(100))
            {
                if (FindRunningServer(paths.DataDirectory) is not null) return 0;
                var summary = ReadFailure(logPath, previousLogLength) ?? $"后台服务提前退出（退出码 {process.ExitCode}）";
                throw new InvalidOperationException(summary + "\n\n服务日志：\n" + logPath);
            }
        }

        if (FindRunningServer(paths.DataDirectory) is not null) return 0;
        if (!process.HasExited) MacShell.StopDetachedProcess(process.Id);
        throw new TimeoutException("后台服务在 20 秒内未完成启动。\n\n服务日志：\n" + logPath);
    }

    public static void ReportChildFailure(string message) => Console.Error.WriteLine(FailurePrefix + message);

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
