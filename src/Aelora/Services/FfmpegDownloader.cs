using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aelora.Infrastructure;

namespace Aelora.Services;

/// <summary>
/// Downloads static ffmpeg and ffprobe builds for this system into the data folder, where <see cref="FfmpegService"/> looks first.
/// Windows: the gyan.dev "release essentials" build linked from ffmpeg.org (x64, which Windows on Arm also runs), taken from gyan's
/// GitHub releases, which are far faster to reach than gyan.dev, with gyan.dev itself as the fallback. Linux and macOS, x64 or arm64:
/// the static builds of ffmpeg.martin-riedl.de. Every archive is checked against the SHA256 published for it (GitHub's asset digest,
/// or the ".sha256" file beside it), and downloads go through the network proxy. The installed programs are only replaced once
/// everything has been verified.
/// </summary>
public sealed partial class FfmpegDownloader(StateStore store, HttpGateway http, FfmpegService ffmpeg, ILogger<FfmpegDownloader> logger)
{
    /// <summary>An archive, the programs taken from it, and the places to get it from, tried in order until one works.</summary>
    public sealed record Package(string[] Programs, List<Mirror> Mirrors);
    /// <summary>
    /// A download address whose SHA256 sits beside it (".sha256"), or, with <see cref="Asset"/>, a GitHub "latest release" API address:
    /// the asset whose name matches is downloaded and checked against GitHub's digest.
    /// </summary>
    public sealed record Mirror(string Site, string Url, string? Asset = null);
    public sealed record Source(string Platform, string Site, long ApproximateBytes, List<Package> Packages);
    /// <summary>State is idle, running, done or failed; Received and Total count the archive being downloaded.</summary>
    public sealed record DownloadStatus(string State, string Message, long Received, long? Total);

    private const long MaxArchiveBytes = 400L * 1024 * 1024;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);
    private readonly object gate = new();
    private volatile DownloadStatus status = new("idle", "", 0, null);
    private Task? running;

    public string Folder => Path.Combine(store.DataDirectory, "ffmpeg");
    public DownloadStatus Status => status;

    /// <summary>The builds offered for an operating system ("windows", "linux" or "macos") and processor; null when there are none.</summary>
    public static Source? For(string os, Architecture architecture)
    {
        if (architecture is not (Architecture.X64 or Architecture.Arm64)) return null;
        if (os == "windows")
            return new("Windows x64", "gyan.dev", 120_000_000, [new(["ffmpeg.exe", "ffprobe.exe"], [
                new("GitHub", "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest", @"^ffmpeg-[0-9.]+-essentials_build\.zip$"),
                new("gyan.dev", "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip")])]);
        if (os is not ("linux" or "macos")) return null;
        var arch = architecture == Architecture.X64 ? "amd64" : "arm64";
        return new((os == "macos" ? "macOS " : "Linux ") + (arch == "amd64" ? "x64" : "arm64"), "ffmpeg.martin-riedl.de", 65_000_000,
            [.. new[] { "ffmpeg", "ffprobe" }.Select(p => new Package([p], [new("ffmpeg.martin-riedl.de", $"https://ffmpeg.martin-riedl.de/redirect/latest/{os}/{arch}/release/{p}.zip")]))]);
    }

    public static Source? ForThisSystem() =>
        For(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "", RuntimeInformation.OSArchitecture);

    public DownloadInfo Info()
    {
        var source = ForThisSystem();
        return new(source != null, source?.Platform, source?.Site, source?.ApproximateBytes, Folder, status);
    }

    public sealed record DownloadInfo(bool Supported, string? Platform, string? Site, long? ApproximateBytes, string Folder, DownloadStatus Status);

    /// <summary>Starts downloading in the background, or returns the download already running.</summary>
    public DownloadStatus Start()
    {
        var source = ForThisSystem() ?? throw new ArgumentException("当前系统没有可自动下载的 ffmpeg，请手动安装");
        lock (gate)
        {
            if (running is { IsCompleted: false }) return status;
            status = new("running", "准备下载…", 0, null);
            running = Task.Run(() => Run(source));
            return status;
        }
    }

    private async Task Run(Source source)
    {
        var staging = Path.Combine(Folder, ".download");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            var programs = new List<string>();
            for (var i = 0; i < source.Packages.Count; i++)
            {
                var package = source.Packages[i];
                var archive = Path.Combine(staging, i + ".zip");
                var counter = source.Packages.Count > 1 ? $"（{i + 1}/{source.Packages.Count}）" : "";
                for (var m = 0; ; m++)
                {
                    var mirror = package.Mirrors[m];
                    try
                    {
                        var (url, expected) = mirror.Asset == null ? (mirror.Url, null) : await GitHubAsset(mirror);
                        var label = "从 " + mirror.Site + " 下载 " + Path.GetFileName(new Uri(url).AbsolutePath) + counter;
                        var (final, hash) = await Download(url, archive, label);
                        status = new("running", "正在校验 " + Path.GetFileName(new Uri(url).AbsolutePath) + "…", status.Received, status.Total);
                        expected ??= ParseChecksum(await http.GetTextAsync(final.AbsoluteUri + ".sha256", useProxy: false))
                            ?? throw new InvalidDataException(mirror.Site + " 没有提供校验值");
                        if (!expected.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("校验失败，下载的文件可能已损坏");
                        programs.AddRange(Extract(archive, package.Programs, staging));
                        File.Delete(archive);
                        break;
                    }
                    // Unreachable, stalled, refused or corrupt: try the next place, if any.
                    catch (Exception ex) when (m + 1 < package.Mirrors.Count && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or JsonException)
                    {
                        logger.LogInformation(ex, "从 {Site} 下载 ffmpeg 失败，改用 {Next}", mirror.Site, package.Mirrors[m + 1].Site);
                        status = new("running", mirror.Site + " 下载失败（" + Describe(ex) + "），改从 " + package.Mirrors[m + 1].Site + " 下载…", 0, null);
                    }
                }
            }
            foreach (var program in programs)
            {
                try { File.Move(program, Path.Combine(Folder, Path.GetFileName(program)), overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { throw new IOException("无法替换正在使用的 ffmpeg，请先停止正在转码的播放后重试", ex); }
            }
            var found = await ffmpeg.Status(CancellationToken.None, refresh: true);
            var message = $"已下载 ffmpeg（{source.Site}，{source.Platform}）到 {Folder}";
            if (!found.Available) message += "，但无法运行：" + found.Error;
            else if (!found.Ffmpeg.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) message += "；当前使用的仍是 " + found.Ffmpeg + "（「ffmpeg 位置」填写了其他位置时，清空后才会使用下载的版本）";
            store.Log(message, found.Available ? "success" : "warning");
            status = new(found.Available ? "done" : "failed", message, 0, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "下载 ffmpeg 失败");
            status = new("failed", "下载 ffmpeg 失败：" + Describe(ex), 0, null);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Describe(Exception ex) => ex is OperationCanceledException ? "长时间没有收到数据，请检查网络连接或系统代理后重试" : ex.Message;

    /// <summary>The download address and SHA256 of the matching asset in a GitHub release.</summary>
    private async Task<(string Url, string Sha256)> GitHubAsset(Mirror mirror)
    {
        using var timeout = new CancellationTokenSource(StallTimeout);
        return PickAsset(await http.GetTextAsync(mirror.Url, timeout.Token, useProxy: false), mirror.Asset!)
            ?? throw new InvalidDataException("GitHub 发布中没有找到带校验值的 " + mirror.Asset);
    }

    /// <summary>From a GitHub release (API JSON): the first asset whose name matches, with its "sha256:" digest; null when none has one.</summary>
    public static (string Url, string Sha256)? PickAsset(string json, string pattern)
    {
        foreach (var asset in JsonNode.Parse(json)?["assets"] as JsonArray ?? [])
        {
            var name = asset?["name"]?.ToString() ?? "";
            var url = asset?["browser_download_url"]?.ToString() ?? "";
            var digest = asset?["digest"]?.ToString() ?? "";
            if (Regex.IsMatch(name, pattern) && url.StartsWith("https://", StringComparison.Ordinal) && digest.StartsWith("sha256:", StringComparison.Ordinal)
                && ParseChecksum(digest[7..]) is { } sha256)
                return (url, sha256);
        }
        return null;
    }

    /// <summary>Downloads to a file, reporting progress; returns the address after redirects (its checksum sits beside it) and the SHA256.</summary>
    private async Task<(Uri Final, string Hash)> Download(string url, string file, string label)
    {
        // Long downloads over a slow connection: the stall timer, not the client timeout, decides when to give up.
        using var client = http.Create(useProxy: false, timeoutSeconds: 3600);
        using var stall = new CancellationTokenSource(StallTimeout);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        if (total > MaxArchiveBytes) throw new InvalidDataException("压缩包大小异常");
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
            if (received > MaxArchiveBytes) throw new InvalidDataException("压缩包大小异常");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), stall.Token);
            status = new("running", "正在" + label, received, total);
        }
        return (response.RequestMessage?.RequestUri ?? new Uri(url), Convert.ToHexString(hash.GetHashAndReset()));
    }

    /// <summary>The SHA256 in a published checksum file: just the hash (gyan.dev) or "hash  file" (sha256sum format).</summary>
    public static string? ParseChecksum(string text) => Sha256().Match(text) is { Success: true } match ? match.Value : null;

    /// <summary>
    /// Takes each program from the top of the archive or from a bin folder (never from elsewhere, such as documentation) into the folder,
    /// executable. Targets are named after the program, not the entry, so entry paths cannot point outside the folder.
    /// </summary>
    public static List<string> Extract(string archive, string[] programs, string folder)
    {
        using var zip = ZipFile.OpenRead(archive);
        var extracted = new List<string>();
        foreach (var program in programs)
        {
            var entry = zip.Entries
                .Where(e => e.Name.Equals(program, StringComparison.OrdinalIgnoreCase)
                    && (e.FullName == e.Name || e.FullName.EndsWith("/bin/" + e.Name, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.FullName.Length).FirstOrDefault()
                ?? throw new InvalidDataException("下载的压缩包里没有 " + program);
            var target = Path.Combine(folder, program);
            entry.ExtractToFile(target, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            extracted.Add(target);
        }
        return extracted;
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256();
}
