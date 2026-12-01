using System.IO.Compression;
using System.Runtime.InteropServices;
using Aria2Fast.Web.Services;

static class FfmpegDownloadTests
{
    static void Check(bool condition, string message = "ffmpeg download assertion failed") { if (!condition) throw new Exception(message); }
    static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }

    public static int Run()
    {
        var count = 0;
        void Test(string name, Action action) { action(); count++; Console.WriteLine("PASS " + name); }

        Test("ffmpeg download: builds per system and processor", () =>
        {
            var windows = FfmpegDownloader.For("windows", Architecture.X64)!;
            var package = windows.Packages.Single();
            Check(windows.Site == "gyan.dev" && package.Programs.SequenceEqual(["ffmpeg.exe", "ffprobe.exe"]));
            // gyan's own GitHub releases first (much faster to reach), gyan.dev itself as the fallback.
            Check(package.Mirrors.Select(m => m.Site).SequenceEqual(["GitHub", "gyan.dev"]));
            Check(package.Mirrors[0].Url == "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest" && package.Mirrors[0].Asset != null);
            Check(package.Mirrors[1] == new FfmpegDownloader.Mirror("gyan.dev", "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"));
            Check(FfmpegDownloader.For("windows", Architecture.Arm64)!.Platform == "Windows x64", "Windows on Arm runs the x64 build");
            var mac = FfmpegDownloader.For("macos", Architecture.Arm64)!;
            Check(mac.Platform == "macOS arm64" && mac.Packages.Select(p => p.Mirrors.Single().Url).SequenceEqual([
                "https://ffmpeg.martin-riedl.de/redirect/latest/macos/arm64/release/ffmpeg.zip",
                "https://ffmpeg.martin-riedl.de/redirect/latest/macos/arm64/release/ffprobe.zip"]));
            var linux = FfmpegDownloader.For("linux", Architecture.X64)!;
            Check(linux.Platform == "Linux x64" && linux.Packages.All(p => p.Mirrors.Single().Url.Contains("/linux/amd64/")) && linux.Packages.Select(p => p.Programs.Single()).SequenceEqual(["ffmpeg", "ffprobe"]));
            Check(FfmpegDownloader.For("linux", Architecture.Arm) == null && FfmpegDownloader.For("linux", Architecture.X86) == null && FfmpegDownloader.For("freebsd", Architecture.X64) == null);
            Check(FfmpegDownloader.ForThisSystem() != null, "The test machine has a build");
        });
        Test("ffmpeg download: published checksums in both formats", () =>
        {
            const string hash = "707d4fa675932cc310e39e1506ac9224049786119689e345fed1c453a8a0896e";
            Check(FfmpegDownloader.ParseChecksum(hash) == hash && FfmpegDownloader.ParseChecksum(hash.ToUpperInvariant() + "\n") == hash.ToUpperInvariant());
            Check(FfmpegDownloader.ParseChecksum(hash + "  ffmpeg.zip\n") == hash);
            Check(FfmpegDownloader.ParseChecksum("<html>Not Found</html>") == null && FfmpegDownloader.ParseChecksum(hash[..63]) == null && FfmpegDownloader.ParseChecksum(hash + "0") == null);
        });
        Test("ffmpeg download: the essentials zip and its digest from a GitHub release", () =>
        {
            const string digest = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";
            var pattern = FfmpegDownloader.For("windows", Architecture.X64)!.Packages.Single().Mirrors[0].Asset!;
            string Release(params string[] assets) => "{\"tag_name\":\"9.1\",\"assets\":[" + string.Join(",", assets) + "]}";
            string Asset(string name, string? sha = digest, string host = "https://github.com") =>
                "{\"name\":\"" + name + "\",\"browser_download_url\":\"" + host + "/GyanD/codexffmpeg/releases/download/9.1/" + name + "\"" + (sha == null ? "" : ",\"digest\":\"sha256:" + sha + "\"") + "}";
            var picked = FfmpegDownloader.PickAsset(Release(Asset("ffmpeg-9.1-full_build.zip"), Asset("ffmpeg-9.1-essentials_build.7z"), Asset("ffmpeg-9.1-essentials_build.zip")), pattern);
            Check(picked == ("https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip", digest));
            Check(FfmpegDownloader.PickAsset(Release(Asset("ffmpeg-9.1-essentials_build.zip", sha: null)), pattern) == null, "An asset without a digest cannot be verified");
            Check(FfmpegDownloader.PickAsset(Release(Asset("ffmpeg-9.1-essentials_build.zip", host: "http://github.com")), pattern) == null);
            Check(FfmpegDownloader.PickAsset(Release(Asset("ffmpeg-9.1-essentials_build.zip.sha256")), pattern) == null && FfmpegDownloader.PickAsset("{}", pattern) == null);
        });

        var temporary = Path.Combine(Path.GetTempPath(), "aria2fast-ffmpeg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string Archive(string name, params (string Entry, string Text)[] entries)
            {
                var path = Path.Combine(temporary, name);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var (entry, text) in entries)
                    using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write(text);
                return path;
            }
            Test("ffmpeg download: programs from the top of the archive or a bin folder only", () =>
            {
                var gyan = Archive("gyan.zip", ("ffmpeg-9.1-essentials_build/doc/ffmpeg.exe", "documentation"), ("ffmpeg-9.1-essentials_build/bin/ffmpeg.exe", "ffmpeg"),
                    ("ffmpeg-9.1-essentials_build/bin/ffprobe.exe", "ffprobe"), ("ffmpeg-9.1-essentials_build/bin/ffplay.exe", "ffplay"), ("ffmpeg-9.1-essentials_build/LICENSE", "GPL"));
                var output = Directory.CreateDirectory(Path.Combine(temporary, "gyan")).FullName;
                var files = FfmpegDownloader.Extract(gyan, ["ffmpeg.exe", "ffprobe.exe"], output);
                Check(files.SequenceEqual([Path.Combine(output, "ffmpeg.exe"), Path.Combine(output, "ffprobe.exe")]));
                Check(File.ReadAllText(files[0]) == "ffmpeg" && File.ReadAllText(files[1]) == "ffprobe" && Directory.GetFiles(output).Length == 2);

                var riedl = Archive("ffprobe.zip", ("ffprobe", "probe"));
                var single = Directory.CreateDirectory(Path.Combine(temporary, "riedl")).FullName;
                var probe = FfmpegDownloader.Extract(riedl, ["ffprobe"], single).Single();
                Check(File.ReadAllText(probe) == "probe");
                if (!OperatingSystem.IsWindows()) Check(File.GetUnixFileMode(probe).HasFlag(UnixFileMode.UserExecute), "Extracted programs are executable");

                // Entry paths never decide where files go; a program missing from its expected place is an error.
                var hostile = Archive("hostile.zip", ("../../ffmpeg", "evil"), ("docs/ffmpeg", "evil"));
                var target = Directory.CreateDirectory(Path.Combine(temporary, "hostile")).FullName;
                Throws<InvalidDataException>(() => FfmpegDownloader.Extract(hostile, ["ffmpeg"], target));
                Check(Directory.GetFiles(target).Length == 0 && !File.Exists(Path.Combine(temporary, "..", "ffmpeg")));
            });
            Test("ffmpeg location: configured path, then the downloaded copy, then beside the application and PATH", () =>
            {
                var exe = OperatingSystem.IsWindows() ? ".exe" : "";
                string Tools(string folder) { Directory.CreateDirectory(folder); foreach (var name in new[] { "ffmpeg", "ffprobe" }) File.WriteAllText(Path.Combine(folder, name + exe), ""); return folder; }
                var app = Tools(Path.Combine(temporary, "app", "ffmpeg"));
                var downloaded = Tools(Path.Combine(temporary, "data", "ffmpeg"));
                var onPath = Tools(Path.Combine(temporary, "path"));
                var configured = Tools(Path.Combine(temporary, "configured"));
                Check(FfmpegService.Locate("", Path.Combine(temporary, "app"), onPath, downloaded).Ffmpeg == Path.Combine(downloaded, "ffmpeg" + exe));
                Check(FfmpegService.Locate(configured, Path.Combine(temporary, "app"), onPath, downloaded).Ffmpeg == Path.Combine(configured, "ffmpeg" + exe));
                Check(FfmpegService.Locate("", Path.Combine(temporary, "app"), onPath, Path.Combine(temporary, "missing")).Ffmpeg == Path.Combine(app, "ffmpeg" + exe));
                Check(FfmpegService.Locate("", Path.Combine(temporary, "none"), onPath).Ffmpeg == Path.Combine(onPath, "ffmpeg" + exe));
            });
        }
        finally { Directory.Delete(temporary, true); }
        return count;
    }
}
