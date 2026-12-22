using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Aelora.Infrastructure;

namespace Aelora.Services;

/// <summary>
/// Optional ffmpeg / ffprobe for remuxing and transcoding. Not bundled: found from the configured path, the copy downloaded
/// from the settings page (<see cref="FfmpegDownloader"/>), the application folder or PATH. Without them the media library
/// plays files directly, as before.
/// </summary>
public sealed class FfmpegService(StateStore store)
{
    public static readonly string[] Encoders = ["libx264", "h264_nvenc", "h264_qsv", "h264_vaapi", "h264_videotoolbox", "h264_amf"];
    private static readonly (string Method, string PixelFormat)[] HardwareDecodeBackends =
        OperatingSystem.IsWindows() ? [("d3d11va", "d3d11"), ("cuda", "cuda")] :
        OperatingSystem.IsLinux() ? [("vaapi", "vaapi"), ("cuda", "cuda")] :
        OperatingSystem.IsMacOS() ? [("videotoolbox", "videotoolbox_vld")] : [];
    private readonly SemaphoreSlim gate = new(1);
    private (string Path, FfmpegStatus Status, DateTimeOffset Time)? cached;

    public sealed record EncoderTest(string Encoder, double Seconds, string Version);
    public sealed record FfmpegStatus(bool Available, string Ffmpeg, string Ffprobe, string Version, List<string> Encoders, string? Error);
    public sealed record ProcessResult(int ExitCode, string Output, string Error);
    public sealed record HardwareDecodeResult(string Method, string Codec, double? Seconds, string? Error);

    /// <summary>Detection result, cached for five minutes or until the configured path changes.</summary>
    public async Task<FfmpegStatus> Status(CancellationToken ct, bool refresh = false)
    {
        var configured = store.Query(s => s.Settings.Library.FfmpegPath).Trim();
        if (!refresh && cached is { } hit && hit.Path == configured && DateTimeOffset.UtcNow - hit.Time < TimeSpan.FromMinutes(5)) return hit.Status;
        await gate.WaitAsync(ct);
        try
        {
            var status = await Detect(configured, ct);
            cached = (configured, status, DateTimeOffset.UtcNow);
            return status;
        }
        finally { gate.Release(); }
    }

    /// <summary>The tools when transcoding is switched on and both were found; otherwise null.</summary>
    public async Task<FfmpegStatus?> Ready(CancellationToken ct)
    {
        if (!store.Query(s => s.Settings.Library.Transcoding)) return null;
        var status = await Status(ct);
        return status.Available ? status : null;
    }

    private (string? Ffmpeg, string? Ffprobe) Locate(string configured) =>
        Locate(configured, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"), Path.Combine(store.DataDirectory, "ffmpeg"));

    private static string MissingTools(string configured) => configured.Length > 0
        ? "设置的位置没有同时找到 ffmpeg 和 ffprobe"
        : "没有找到 ffmpeg 和 ffprobe：可点「下载 ffmpeg」自动下载，或安装后加入 PATH、在设置中填写所在位置";

    private async Task<FfmpegStatus> Detect(string configured, CancellationToken ct)
    {
        var (ffmpeg, ffprobe) = Locate(configured);
        if (ffmpeg == null || ffprobe == null)
            return new(false, "", "", "", [], MissingTools(configured));
        try
        {
            var version = await Run(ffmpeg, ["-hide_banner", "-version"], ct, TimeSpan.FromSeconds(15));
            var encoders = await Run(ffmpeg, ["-hide_banner", "-encoders"], ct, TimeSpan.FromSeconds(15));
            await Run(ffprobe, ["-version"], ct, TimeSpan.FromSeconds(15));
            return new(true, ffmpeg, ffprobe, version.Output.Split('\n')[0].Trim(), AvailableEncoders(encoders.Output), null);
        }
        catch (Exception ex) when (ex is Win32Exception or TimeoutException or InvalidOperationException or IOException)
        {
            return new(false, ffmpeg, ffprobe, "", [], "ffmpeg 无法运行：" + ex.Message);
        }
    }

    /// <summary>H.264 encoders this build offers, from the output of <c>ffmpeg -encoders</c>.</summary>
    public static List<string> AvailableEncoders(string listing) =>
        Encoders.Where(e => Regex.IsMatch(listing, @"^\s*V\S*\s+" + Regex.Escape(e) + @"\s", RegexOptions.Multiline)).ToList();

    /// <summary>
    /// The configured file or folder; else the downloaded copy (the user asked for it explicitly), beside the application,
    /// then PATH (plus the usual Homebrew and /usr/local folders).
    /// </summary>
    public static (string? Ffmpeg, string? Ffprobe) Locate(string configured, string applicationDirectory, string? pathVariable, string? downloaded = null)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        IEnumerable<string> folders;
        if (configured.Length > 0)
            folders = [File.Exists(configured) ? Path.GetDirectoryName(Path.GetFullPath(configured))! : configured];
        else
        {
            folders = new[] { downloaded, Path.Combine(applicationDirectory, "ffmpeg"), Path.Combine(applicationDirectory, "ffmpeg", "bin"), applicationDirectory }.OfType<string>()
                .Concat((pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Trim('"')));
            if (!OperatingSystem.IsWindows()) folders = folders.Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"]);
        }
        foreach (var folder in folders)
        {
            var ffmpeg = Path.Combine(folder, "ffmpeg" + exe);
            var ffprobe = Path.Combine(folder, "ffprobe" + exe);
            if (File.Exists(ffmpeg) && File.Exists(ffprobe)) return (ffmpeg, ffprobe);
        }
        return (null, null);
    }

    /// <summary>Encodes two seconds of a test pattern with the chosen encoder, which tells whether the hardware and drivers work.</summary>
    public async Task<EncoderTest> Test(string encoder, CancellationToken ct)
    {
        var status = await Status(ct, refresh: true);
        if (!status.Available) throw new ArgumentException(status.Error ?? "没有找到 ffmpeg");
        if (!Encoders.Contains(encoder)) throw new ArgumentException("不支持的编码器");
        if (!status.Encoders.Contains(encoder)) throw new ArgumentException("当前 ffmpeg 没有编译 " + encoder);
        var settings = store.Query(s => s.Settings.Library);
        var arguments = new List<string> { "-hide_banner", "-nostdin", "-v", "error" };
        arguments.AddRange(HlsService.EncoderInput(encoder, settings.VaapiDevice));
        arguments.AddRange(["-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=24:duration=2"]);
        arguments.AddRange(["-vf", string.Join(',', HlsService.EncoderFormat(encoder))]);
        arguments.AddRange(HlsService.VideoEncoding(encoder, 720));
        arguments.AddRange(["-f", "null", "-"]);
        var watch = Stopwatch.StartNew();
        var result = await Run(status.Ffmpeg, arguments, ct, TimeSpan.FromSeconds(90));
        if (result.ExitCode != 0) throw new InvalidOperationException(encoder + " 无法使用：" + Tail(result.Error));
        return new(encoder, Math.Round(watch.Elapsed.TotalSeconds, 2), status.Version);
    }

    public async Task<List<HardwareDecodeResult>> TestHardwareDecode(string? ffmpegPath, string? vaapiDevice, CancellationToken ct)
    {
        var settings = store.Query(s => s.Settings.Library);
        var configured = Validation.FfmpegPath(ffmpegPath ?? settings.FfmpegPath);
        var device = Validation.VaapiDevice(vaapiDevice ?? settings.VaapiDevice);
        var (ffmpeg, _) = Locate(configured);
        if (ffmpeg == null) throw new ArgumentException(MissingTools(configured));

        var timeout = TimeSpan.FromSeconds(8);
        var listing = await Run(ffmpeg, ["-hide_banner", "-hwaccels"], ct, timeout);
        if (listing.ExitCode != 0) throw new InvalidOperationException("无法读取 ffmpeg 的硬解方式：" + Tail(listing.Error));
        var methods = listing.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var backends = HardwareDecodeBackends.Where(backend => methods.Contains(backend.Method)).ToList();
        if (backends.Count == 0) throw new ArgumentException("当前 ffmpeg 未启用本系统可测试的硬解方式");

        // FFmpeg's VideoToolbox HEVC session can use Apple's software decoder. H.264 requires hardware on macOS.
        (string Format, string Codec)[] samples = OperatingSystem.IsMacOS()
            ? [("h264", "H.264")]
            : [("h264", "H.264"), ("hevc", "HEVC 10-bit")];
        var results = new List<HardwareDecodeResult>();
        foreach (var (format, codec) in samples)
        {
            using var sample = typeof(FfmpegService).Assembly.GetManifestResourceStream($"Aelora.Services.MediaSamples.decode.{format}")
                ?? throw new InvalidOperationException("缺少 " + codec + " 硬解测试样片");
            var bytes = new byte[sample.Length];
            sample.ReadExactly(bytes);
            var source = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes);
            foreach (var (method, pixelFormat) in backends)
            {
                var arguments = new List<string>
                {
                    "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output",
                    "-hwaccel", method, "-hwaccel_output_format", pixelFormat
                };
                if (method == "vaapi") arguments.AddRange(["-hwaccel_device", device]);
                // Requiring hardware frames without format conversion prevents a software fallback from passing.
                arguments.AddRange(["-f", format, "-i", source, "-map", "0:v:0", "-c:v", "wrapped_avframe", "-pix_fmt", "+" + pixelFormat, "-f", "null", "-"]);
                var watch = Stopwatch.StartNew();
                try
                {
                    var result = await Run(ffmpeg, arguments, ct, timeout);
                    results.Add(result.ExitCode == 0
                        ? new(method, codec, Math.Round(watch.Elapsed.TotalSeconds, 2), null)
                        : new(method, codec, null, Tail(result.Error.Replace(source, "测试样片"), 6)));
                }
                catch (TimeoutException ex) { results.Add(new(method, codec, null, ex.Message)); }
            }
        }
        return results;
    }

    public static async Task<ProcessResult> Run(string file, IEnumerable<string> arguments, CancellationToken ct, TimeSpan timeout, string? workingDirectory = null)
    {
        using var process = new Process { StartInfo = StartInfo(file, arguments, workingDirectory, captureOutput: true) };
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException(Path.GetFileNameWithoutExtension(file) + " 处理超时");
        }
        return new(process.ExitCode, await output, await error);
    }

    public static ProcessStartInfo StartInfo(string file, IEnumerable<string> arguments, string? workingDirectory, bool captureOutput)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = captureOutput,
            StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = captureOutput ? Encoding.UTF8 : null
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (workingDirectory != null) info.WorkingDirectory = workingDirectory;
        return info;
    }

    /// <summary>Keeps the web server responsive while ffmpeg works.</summary>
    public static void LowerPriority(Process process)
    {
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException) { }
    }

    public static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    /// <summary>The last lines of ffmpeg's error output, for messages.</summary>
    public static string Tail(string text, int lines = 3) =>
        string.Join(" / ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(lines)) is { Length: > 0 } tail ? tail : "未知错误";
}
