using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Aria2Fast.Web.Services;

/// <summary>
/// Runs from the downloaded version (<c>Aria2Fast.Web --apply-update …</c>): waits for the running version to save its session and
/// exit, replaces the program and starts it again. Windows replaces each top-level entry of the program folder except <c>data</c>
/// and an existing <c>appsettings.json</c>; macOS replaces the application bundle. The previous files are kept until the copy has
/// finished and are restored if it fails, and the program is started again either way.
/// </summary>
public static class UpdateInstaller
{
    public const string Argument = "--apply-update";
    public const string UpdatedFromArgument = "--updated-from";
    public const string LogFileName = "update.log";
    public const string ResultFileName = "last-result.json";
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromMinutes(2);

    public static IEnumerable<string> Arguments(string source, string target, int processId, string ready, string log, string result, string? url, IEnumerable<string> relaunch)
    {
        string[] options = [Argument, "--source", source, "--target", target, "--pid", processId.ToString(), "--ready", ready, "--log", log, "--result", result, "--url", url ?? ""];
        return [.. options, "--", .. relaunch];
    }

    public static int Run(string[] args)
    {
        var split = Array.IndexOf(args, "--");
        var options = (split < 0 ? args : args[..split]).Chunk(2).Where(pair => pair.Length == 2).ToDictionary(pair => pair[0], pair => pair[1]);
        var relaunch = split < 0 ? [] : args[(split + 1)..].ToList();
        string Option(string name) => options.TryGetValue(name, out var value) ? value : throw new ArgumentException("缺少参数 " + name);
        var log = options.GetValueOrDefault("--log") ?? Path.Combine(Path.GetTempPath(), "Aria2Fast.Web-" + LogFileName);
        void Log(string message)
        {
            try { File.AppendAllText(log, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        string? target = null;
        string? error = null;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // launchd ends every process in a login item's group once it exits; leave that group before the old version does.
                try { MacShell.DetachFromLauncher(); }
                catch (Win32Exception ex) { Log("无法脱离原进程组：" + ex.Message); }
            }
            target = Option("--target");
            var source = Option("--source");
            File.WriteAllText(Option("--ready"), Environment.ProcessId.ToString());
            Log($"等待原程序退出（PID {Option("--pid")}），准备从 {source} 更新 {target}");
            WaitForExit(int.Parse(Option("--pid")));
            if (OperatingSystem.IsMacOS()) ReplaceBundle(source, target, Log);
            else ReplaceFiles(source, target, Log);
            Log("更新完成");
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log("更新失败：" + ex);
        }

        WriteResult(options.GetValueOrDefault("--result"), error, Log);
        if (target is null) return 1;
        var url = options.GetValueOrDefault("--url");
        if (!string.IsNullOrEmpty(url)) relaunch.AddRange([UpdatedFromArgument, url]);
        try { Relaunch(target, relaunch); }
        catch (Exception ex)
        {
            Log("重新启动失败：" + ex);
            return 1;
        }
        return error is null ? 0 : 1;
    }

    private static void WaitForExit(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.WaitForExit(ExitTimeout)) throw new TimeoutException("原程序未在两分钟内退出，已取消更新");
        }
        catch (ArgumentException) { } // already exited
    }

    /// <summary>Replaces the program folder's top-level entries, keeping data and the user's appsettings.json.</summary>
    public static void ReplaceFiles(string source, string target, Action<string> log)
    {
        var backup = Path.Combine(target, ".update-backup");
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
        Directory.CreateDirectory(backup);
        var moved = new List<string>();
        var copied = new List<string>();
        try
        {
            foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                var name = entry.Name;
                var destination = Path.Combine(target, name);
                if (name.Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase) && File.Exists(destination)) continue;
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    // aria2 and antivirus scanners can hold files for a moment after the old version exits.
                    Retry(() => Move(destination, Path.Combine(backup, name)));
                    moved.Add(name);
                }
                copied.Add(name);
                Copy(entry, destination);
            }
        }
        catch (Exception)
        {
            log("复制新文件失败，正在恢复原文件");
            foreach (var name in copied) TryDelete(Path.Combine(target, name));
            foreach (var name in moved) Retry(() => Move(Path.Combine(backup, name), Path.Combine(target, name)));
            TryDelete(backup);
            throw;
        }
        TryDelete(backup);
    }

    /// <summary>Replaces the application bundle, keeping the previous one beside it until the copy succeeds.</summary>
    public static void ReplaceBundle(string source, string target, Action<string> log)
    {
        target = target.TrimEnd('/');
        var backup = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".update-backup");
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
        Retry(() => Directory.Move(target, backup));
        try
        {
            // ditto keeps symbolic links, extended attributes and the code signature intact.
            var start = new ProcessStartInfo("/usr/bin/ditto") { UseShellExecute = false, RedirectStandardError = true };
            start.ArgumentList.Add(source);
            start.ArgumentList.Add(target);
            using var ditto = Process.Start(start) ?? throw new InvalidOperationException("无法运行 ditto");
            var errors = ditto.StandardError.ReadToEnd();
            ditto.WaitForExit();
            if (ditto.ExitCode != 0) throw new IOException("复制应用失败：" + errors.Trim());
        }
        catch (Exception)
        {
            log("复制新应用失败，正在恢复原应用");
            TryDelete(target);
            Directory.Move(backup, target);
            throw;
        }
        TryDelete(backup);
    }

    private static void Relaunch(string target, List<string> args)
    {
        ProcessStartInfo start;
        if (OperatingSystem.IsMacOS())
        {
            start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(target);
            if (args.Count > 0) start.ArgumentList.Add("--args");
        }
        else start = new ProcessStartInfo(Path.Combine(target, OperatingSystem.IsWindows() ? "Aria2Fast.Web.exe" : "Aria2Fast.Web")) { UseShellExecute = false, WorkingDirectory = target };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var _ = Process.Start(start);
    }

    private static void WriteResult(string? path, string? error, Action<string> log)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.WriteAllText(path, JsonSerializer.Serialize(new { ok = error is null, error })); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log("无法记录更新结果：" + ex.Message); }
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static void Copy(FileSystemInfo entry, string destination)
    {
        if (entry is FileInfo file)
        {
            file.CopyTo(destination, overwrite: true);
            return;
        }
        Directory.CreateDirectory(destination);
        foreach (var child in ((DirectoryInfo)entry).EnumerateFileSystemInfos()) Copy(child, Path.Combine(destination, child.Name));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 60)
            {
                Thread.Sleep(500);
            }
        }
    }
}
