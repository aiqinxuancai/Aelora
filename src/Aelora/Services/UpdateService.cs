using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aelora.Infrastructure;

namespace Aelora.Services;

/// <summary>
/// Checks the latest GitHub release and, on desktop builds, downloads the package for this system and processor, verifies it
/// against the SHA256 GitHub publishes for the asset (or the release's SHA256SUMS.txt) and unpacks it beside the data. Installing
/// hands the files to <see cref="UpdateInstaller"/> running from the new version, which replaces the program once this process
/// has saved the aria2 session and exited, then starts it again. Docker and other deployments only report the new version.
/// </summary>
public sealed partial class UpdateService(StateStore store, HttpGateway http, DesktopService desktop, IConfiguration config,
    IHostApplicationLifetime lifetime, ILogger<UpdateService> logger) : BackgroundService
{
    public const string Repository = "aiqinxuancai/Aelora";
    public const string DefaultReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
    public const string DockerImage = "ghcr.io/aiqinxuancai/aelora";
    public const string ChecksumsAsset = "SHA256SUMS.txt";
    public const string MacAppName = "Aelora.app";
    private const long MaxPackageBytes = 1024L * 1024 * 1024;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    private static readonly TimeSpan CheckSpacing = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    public sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256);
    public sealed record ReleaseInfo(AppVersion Version, string Tag, string Page, DateTimeOffset? Published, string Notes, IReadOnlyList<ReleaseAsset> Assets);
    /// <summary>State is idle, downloading, ready, installing or failed.</summary>
    public sealed record DownloadState(string State, string Message, long Received = 0, long? Total = null);
    /// <summary>What the version panel shows. Instance changes on every start, so a page can tell that an update restarted the server.</summary>
    public sealed record UpdateStatus(string Current, bool Development, string Instance, string Mode, bool Checking, DateTimeOffset? CheckedAt, string? Error,
        LatestRelease? Latest, bool HasUpdate, bool CanInstall, string? InstallBlocker, PackageInfo? Package, bool AutoDownload, DownloadState Download,
        string ReleasesUrl, DockerUpdate? Docker);
    public sealed record LatestRelease(string Version, string Page, DateTimeOffset? Published, string Notes);
    public sealed record PackageInfo(string Name, long Size);
    public sealed record DockerUpdate(string Image, string Command);
    private sealed record StagedUpdate(string Tag, string Helper, string Payload);

    private readonly object gate = new();
    private readonly SemaphoreSlim checking = new(1, 1);
    private sealed record CheckResult(ReleaseInfo? Latest = null, DateTimeOffset? CheckedAt = null, string? Error = null)
    {
        public bool HasUpdate => Latest is { } release && !AppVersion.Current.IsDevelopment && AppVersion.Current.IsOlderThan(release.Version);
    }
    private volatile CheckResult result = new();
    private volatile DownloadState download = new("idle", "");
    private StagedUpdate? staged;

    /// <summary>Changes with every process, so a page can tell the restarted version apart from the one that installed it.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public string UpdateFolder => Path.Combine(store.DataDirectory, "update");
    private string ReleaseApi
    {
        get
        {
            var value = AppConfig.Get(config, "AELORA_UPDATE_URL", "ARIA2FAST_UPDATE_URL");
            return string.IsNullOrWhiteSpace(value) ? DefaultReleaseApi : value;
        }
    }
    private bool AutomaticChecks => !string.Equals(AppConfig.Get(config, "AELORA_UPDATE_CHECK", "ARIA2FAST_UPDATE_CHECK"), "false", StringComparison.OrdinalIgnoreCase);

    public string Mode => InContainer ? "docker" : desktop.Available ? "desktop" : "manual";
    private bool InContainer => File.Exists("/.dockerenv")
        || string.Equals(config["DOTNET_RUNNING_IN_CONTAINER"], "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(config["DOTNET_RUNNING_IN_CONTAINERS"], "true", StringComparison.OrdinalIgnoreCase);

    public UpdateStatus Status()
    {
        var check = result;
        var release = check.Latest;
        var current = AppVersion.Current;
        var blocker = InstallBlocker();
        var package = release is null ? null : PickPackage(release);
        var state = download;
        return new(
            current.Display,
            current.IsDevelopment,
            InstanceId,
            Mode,
            checking.CurrentCount == 0 || (check.CheckedAt is null && AutomaticChecks),
            check.CheckedAt,
            check.Error,
            release is null ? null : new("v" + release.Version.Text, release.Page, release.Published, release.Notes),
            check.HasUpdate,
            blocker is null,
            blocker,
            package is null ? null : new(package.Name, package.Size),
            store.Query(s => s.Settings.AutoDownloadUpdates),
            state,
            release?.Page ?? ReleasesPage,
            Mode == "docker" ? new(DockerImage, "docker compose pull && docker compose up -d") : null);
    }

    /// <summary>Why this installation cannot replace itself, or null when it can.</summary>
    public string? InstallBlocker()
    {
        if (Mode != "desktop") return Mode == "docker" ? "Docker 部署请更新镜像" : "当前部署方式不支持自动更新";
        if (AppVersion.Current.IsDevelopment) return "开发版不支持自动更新";
        if (PackageName(RuntimeInformation.OSArchitecture) is null) return "当前系统没有可用的安装包";
        var process = Environment.ProcessPath ?? "";
        if (OperatingSystem.IsWindows())
        {
            if (!Path.GetFileName(process).Equals("Aelora.exe", StringComparison.OrdinalIgnoreCase)) return "从源码运行时不支持自动更新";
            return CanWriteDirectory(AppContext.BaseDirectory) ? null : "程序目录不可写入，请手动下载新版";
        }
        if (OperatingSystem.IsMacOS())
        {
            if (!store.Paths.IsMacBundle) return "旧版平铺包不支持自动更新，请下载 DMG 安装";
            if (DesktopService.IsTransientMacLocation(process, MacShell.IsOnReadOnlyVolume)) return "请先将应用拖到「应用程序」文件夹，再从那里打开";
            var parent = Path.GetDirectoryName(MacBundlePath())!;
            return MacShell.CanWrite(parent) ? null : $"没有写入「{parent}」的权限，请手动下载新版";
        }
        return "当前系统不支持自动更新";
    }

    /// <summary>The release package for this system: Windows runs the x64 build on any processor; macOS picks by processor.</summary>
    public static string? PackageName(Architecture architecture, bool? windows = null, bool? mac = null)
    {
        if (windows ?? OperatingSystem.IsWindows()) return "Aelora-win-x64.zip";
        if (mac ?? OperatingSystem.IsMacOS())
            return architecture switch { Architecture.Arm64 => "Aelora-osx-arm64.dmg", Architecture.X64 => "Aelora-osx-x64.dmg", _ => null };
        return null;
    }

    private static ReleaseAsset? PickPackage(ReleaseInfo release) =>
        PackageName(RuntimeInformation.OSArchitecture) is { } name ? release.Assets.FirstOrDefault(a => a.Name == name) : null;

    public static ReleaseInfo? ParseRelease(string json)
    {
        var root = JsonNode.Parse(json);
        if (root?["draft"]?.GetValue<bool>() == true || root?["prerelease"]?.GetValue<bool>() == true) return null;
        var tag = root?["tag_name"]?.ToString();
        if (AppVersion.Parse(tag) is not { } version) return null;
        var assets = new List<ReleaseAsset>();
        foreach (var asset in root?["assets"] as JsonArray ?? [])
        {
            var name = asset?["name"]?.ToString();
            var url = asset?["browser_download_url"]?.ToString();
            if (string.IsNullOrEmpty(name) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) continue;
            var digest = asset?["digest"]?.ToString();
            var sha = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? ParseSha256(digest[7..]) : null;
            assets.Add(new(name, url!, asset?["size"]?.GetValue<long>() ?? 0, sha));
        }
        DateTimeOffset? published = DateTimeOffset.TryParse(root?["published_at"]?.ToString(), out var time) ? time : null;
        return new(version, tag!, root?["html_url"]?.ToString() ?? ReleasesPage, published, root?["body"]?.ToString() ?? "", assets);
    }

    /// <summary>The SHA256 listed for a file in sha256sum output ("hash  name" or "hash *name").</summary>
    public static string? ChecksumFor(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var match = ChecksumLine().Match(line.Trim());
            if (match.Success && match.Groups[2].Value == fileName) return match.Groups[1].Value.ToUpperInvariant();
        }
        return null;
    }

    private static string? ParseSha256(string value) => Sha256().Match(value) is { Success: true } match ? match.Value.ToUpperInvariant() : null;

    public async Task<UpdateStatus> Check(CancellationToken ct)
    {
        await checking.WaitAsync(ct);
        try
        {
            // A manual check during startup can reuse the result of the check it just waited for.
            if (result.CheckedAt is not { } last || DateTimeOffset.UtcNow - last >= CheckSpacing)
                await CheckLatest(ct);
        }
        finally { checking.Release(); }
        return Status();
    }

    private async Task CheckLatest(CancellationToken ct)
    {
        try
        {
            using var client = http.Create(useProxy: false, timeoutSeconds: 20);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var json = await client.GetStringAsync(ReleaseApi, ct);
            var latest = ParseRelease(json) ?? throw new InvalidDataException("无法识别最新版本信息");
            result = new(latest, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result = new(result.Latest, DateTimeOffset.UtcNow, "检查更新失败：" + Describe(ex));
            logger.LogInformation("{Error}", result.Error);
            return;
        }
        if (result.HasUpdate && store.Query(s => s.Settings.AutoDownloadUpdates) && InstallBlocker() is null && download.State is "idle" or "failed")
        {
            try { StartDownload(); }
            catch (ArgumentException) { }
        }
    }

    public UpdateStatus StartDownload()
    {
        lock (gate)
        {
            if (InstallBlocker() is { } reason) throw new ArgumentException(reason);
            if (result is not { HasUpdate: true, Latest: { } release }) throw new ArgumentException("已是最新版本");
            if (download.State is "downloading" or "installing" || download.State == "ready" && staged?.Tag == release.Tag) return Status();
            var package = PickPackage(release) ?? throw new ArgumentException("新版本没有适合当前系统的安装包，请手动下载");
            download = new("downloading", "准备下载…");
            staged = null;
            _ = Task.Run(() => Download(release, package));
        }
        return Status();
    }

    private async Task Download(ReleaseInfo release, ReleaseAsset package)
    {
        try
        {
            var folder = Path.Combine(UpdateFolder, SafeName(release.Tag));
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            var archive = Path.Combine(folder, package.Name);
            var expected = package.Sha256 ?? await PublishedChecksum(release, package.Name);
            var actual = await Fetch(package, archive, "下载 v" + release.Version.Text);
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("安装包校验失败，文件可能已损坏");
            download = new("downloading", "正在解压安装包…", download.Received, download.Total);
            var prepared = await Prepare(archive, folder);
            File.Delete(archive);
            lock (gate) staged = prepared with { Tag = release.Tag };
            download = new("ready", $"v{release.Version.Text} 已下载，重启后完成更新");
            logger.LogInformation("新版本 {Version} 已下载并校验", release.Tag);
        }
        catch (Exception ex)
        {
            download = new("failed", "下载更新失败：" + Describe(ex));
            logger.LogWarning(ex, "下载更新失败");
        }
    }

    private async Task<string> PublishedChecksum(ReleaseInfo release, string fileName)
    {
        var sums = release.Assets.FirstOrDefault(a => a.Name == ChecksumsAsset) ?? throw new InvalidDataException("发行版缺少校验文件");
        return ChecksumFor(await http.GetTextAsync(sums.Url, useProxy: false), fileName) ?? throw new InvalidDataException("校验文件中没有 " + fileName);
    }

    private async Task<string> Fetch(ReleaseAsset package, string file, string label)
    {
        // Large packages over a slow connection: the stall timer, not the client timeout, decides when to give up.
        using var client = http.Create(useProxy: false, timeoutSeconds: 3600);
        using var stall = new CancellationTokenSource(StallTimeout);
        using var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? (package.Size > 0 ? package.Size : null);
        if (total > MaxPackageBytes) throw new InvalidDataException("安装包大小异常");
        await using var input = await response.Content.ReadAsStreamAsync(stall.Token);
        await using var output = File.Create(file);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long received = 0;
        int count;
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            if ((count = await input.ReadAsync(buffer, stall.Token)) == 0) break;
            received += count;
            if (received > MaxPackageBytes) throw new InvalidDataException("安装包大小异常");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), stall.Token);
            download = new("downloading", "正在" + label, received, total);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Unpacks the verified package; the helper is the new version's own executable.</summary>
    private static async Task<StagedUpdate> Prepare(string archive, string folder)
    {
        var target = Path.Combine(folder, "staged");
        if (OperatingSystem.IsWindows())
        {
            // ExtractToDirectory refuses entries that would land outside the folder.
            ZipFile.ExtractToDirectory(archive, target);
            var helper = Path.Combine(target, "Aelora.exe");
            if (!File.Exists(helper)) throw new InvalidDataException("安装包中没有 Aelora.exe");
            return new("", helper, target);
        }

        var mount = Path.Combine(folder, "mount");
        Directory.CreateDirectory(mount);
        Directory.CreateDirectory(target);
        await RunTool("/usr/bin/hdiutil", "attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount, archive);
        var app = Path.Combine(target, MacAppName);
        try { await RunTool("/usr/bin/ditto", Path.Combine(mount, MacAppName), app); }
        finally
        {
            try { await RunTool("/usr/bin/hdiutil", "detach", mount, "-force"); }
            catch (Exception) { }
        }
        await RunTool("/usr/bin/codesign", "--verify", "--deep", "--strict", app);
        var executable = Path.Combine(app, "Contents", "MacOS", "Aelora");
        if (!File.Exists(executable)) throw new InvalidDataException("安装包中没有可执行程序");
        return new("", executable, app);
    }

    private static async Task RunTool(string tool, params string[] args)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法运行 " + tool);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5));
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(tool)} 失败：{(await error).Trim()} {(await output).Trim()}".Trim());
    }

    /// <summary>Starts the new version's installer, then stops this process so it can replace the program files.</summary>
    public async Task<UpdateStatus> Install()
    {
        StagedUpdate update;
        lock (gate)
        {
            if (InstallBlocker() is { } reason) throw new ArgumentException(reason);
            if (download.State != "ready" || staged is null) throw new ArgumentException("更新尚未下载完成");
            update = staged;
            download = new("installing", "正在安装更新，程序将自动重启…");
        }
        try
        {
            var ready = Path.Combine(UpdateFolder, "installer.ready");
            File.Delete(ready);
            var target = OperatingSystem.IsMacOS() ? MacBundlePath() : AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var start = new ProcessStartInfo(update.Helper) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = UpdateFolder };
            foreach (var arg in UpdateInstaller.Arguments(update.Payload, target, Environment.ProcessId, ready,
                Path.Combine(UpdateFolder, UpdateInstaller.LogFileName), Path.Combine(UpdateFolder, UpdateInstaller.ResultFileName), desktop.BrowserUrl, RelaunchArguments()))
                start.ArgumentList.Add(arg);
            using var installer = Process.Start(start) ?? throw new InvalidOperationException("无法启动安装程序");
            // On macOS the installer leaves this process group first; launchd ends a login item's whole group when it exits.
            var wait = Stopwatch.StartNew();
            while (!File.Exists(ready))
            {
                if (installer.HasExited) throw new InvalidOperationException($"安装程序提前退出（退出码 {installer.ExitCode}），详见 {Path.Combine(UpdateFolder, UpdateInstaller.LogFileName)}");
                if (wait.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("安装程序未能启动");
                await Task.Delay(100);
            }
        }
        catch (Exception ex)
        {
            download = new("failed", "启动更新失败：" + Describe(ex));
            throw new InvalidOperationException(download.Message, ex);
        }
        logger.LogInformation("开始安装新版本，程序即将退出");
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            lifetime.StopApplication();
        });
        return Status();
    }

    /// <summary>Arguments the program was started with, for starting the new version the same way minus one-off launch flags.</summary>
    private static List<string> RelaunchArguments()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        if (Environment.ProcessPath is { } process && Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && args.Count > 0)
            args.RemoveAt(0); // the managed entry assembly
        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Equals(UpdateInstaller.UpdatedFromArgument, StringComparison.OrdinalIgnoreCase)) { i++; continue; }
            if (arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("-psn_", StringComparison.Ordinal)
                || arg.Equals(MacDesktopLauncher.ServerArgument, StringComparison.OrdinalIgnoreCase)
                || arg.Equals(MacDesktopLauncher.ChildArgument, StringComparison.OrdinalIgnoreCase)
                || arg.Equals(MacDesktopLauncher.LauncherArgument, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(arg);
        }
        return result;
    }

    private static string MacBundlePath() => new DirectoryInfo(AppContext.BaseDirectory).Parent!.Parent!.FullName;

    private static bool CanWriteDirectory(string directory)
    {
        var probe = Path.Combine(directory, ".aelora-write-test");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Only a host that successfully bound its port should contact the release service.
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
            await started.Task.WaitAsync(stoppingToken);
            ReportPreviousInstall();
            Cleanup();
            if (!AutomaticChecks) return;
            using var timer = new PeriodicTimer(CheckInterval);
            do await Check(stoppingToken);
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>The installer records whether it replaced the program; a failed install is shown once after the restart.</summary>
    private void ReportPreviousInstall()
    {
        var file = Path.Combine(UpdateFolder, UpdateInstaller.ResultFileName);
        try
        {
            if (!File.Exists(file)) return;
            var result = JsonNode.Parse(File.ReadAllText(file));
            File.Delete(file);
            if (result?["ok"]?.GetValue<bool>() == false)
                download = new("failed", "上次更新未完成：" + (result["error"]?.ToString() ?? "未知错误") + "，已恢复原版本");
            else store.Log("已更新到 " + AppVersion.Current.Display, "success");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
    }

    /// <summary>Removes unpacked versions once this one runs; the installer may still be exiting, so failures are retried next start.</summary>
    private void Cleanup()
    {
        if (!Directory.Exists(UpdateFolder)) return;
        foreach (var folder in Directory.EnumerateDirectories(UpdateFolder))
        {
            lock (gate) if (staged is not null && folder.StartsWith(Path.Combine(UpdateFolder, SafeName(staged.Tag)), StringComparison.Ordinal)) continue;
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var log = Path.Combine(UpdateFolder, UpdateInstaller.LogFileName);
        try { if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024) File.Delete(log); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string SafeName(string tag) => InvalidName().Replace(tag, "_");

    private static string Describe(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "GitHub 接口访问受限，请稍后再试",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "暂无发行版本",
        HttpRequestException http => "无法连接 GitHub（" + http.Message + "），请检查网络连接或系统代理",
        TaskCanceledException or OperationCanceledException => "连接超时，请检查网络连接或系统代理",
        _ => error.Message
    };

    [GeneratedRegex("^([0-9A-Fa-f]{64})\\s+\\*?(.+)$")]
    private static partial Regex ChecksumLine();

    [GeneratedRegex("[0-9A-Fa-f]{64}")]
    private static partial Regex Sha256();

    [GeneratedRegex("[^0-9A-Za-z._-]")]
    private static partial Regex InvalidName();
}
