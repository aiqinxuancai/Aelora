using System.Xml;
using Aelora.Shared;
using Aelora.Endpoints;
using Aelora.Infrastructure;
using Aelora.Services;
using Microsoft.Extensions.Configuration;

if (args.Any(arg => arg.StartsWith("--conf-path=")))
{
    await LocalAriaStartupTests.RunEngine(args);
    return Environment.ExitCode;
}

TestRunner.Configure(args);
void Test(string name, Action action) => TestRunner.Test(name, action);
void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
T Throws<T>(Action action) where T : Exception { try { action(); } catch (T ex) { return ex; } throw new Exception("Expected " + typeof(T).Name); }

Test("RSS enclosure wins over page link, preserves Unicode", () =>
{
    var rss = FeedService.Parse("<rss><channel><title>测试</title><item><guid>one</guid><title>剧集 01</title><link>https://example.com/page</link><enclosure url='/a.torrent' length='1024'/></item></channel></rss>", "https://example.com/feed");
    Assert(rss.Title == "测试" && rss.Items.Single().Url == "https://example.com/a.torrent");
});
Test("Atom enclosure parsing", () => Assert(FeedService.Parse("<feed xmlns='http://www.w3.org/2005/Atom'><title>Atom</title><entry><id>x</id><title>E01</title><link rel='enclosure' href='magnet:?xt=urn:btih:abc'/></entry></feed>", "https://example.com").Items.Single().Url.StartsWith("magnet:")));
Test("Feed directory names use channel and feed titles rather than release titles", () =>
{
    foreach (var xml in new[] { "<rss><channel><item><title>Episode 01</title><link>https://example.com/1</link></item><title>Work: Name</title></channel></rss>",
        "<feed xmlns='http://www.w3.org/2005/Atom'><entry><title>Episode 01</title><link href='https://example.com/1'/></entry><title>Work: Name</title></feed>" })
    {
        var feed = FeedService.Parse(xml, "https://example.com/rss");
        Assert(feed.Title == "Work: Name");
        var name = Validation.Segment(SubscriptionService.SuggestName("https://example.com/rss", feed));
        Assert(name == "Work_ Name" && DownloadPaths.Compose("/downloads", name, 2, "{AI 识别的作品名}") == "/downloads/Work_ Name/{AI 识别的作品名}/Season 2");
    }
    Assert(FeedService.Parse("<rss><channel><item><title>Episode 01</title><link>https://example.com/1</link></item></channel></rss>", "https://example.com/rss").Title == "RSS");
});
Test("Feed repeated IDs are deduplicated", () => Assert(FeedService.Parse("<rss><channel><item><guid>x</guid><link>https://example.com/1</link></item><item><guid>x</guid><link>https://example.com/2</link></item></channel></rss>", "https://example.com").Items.Count == 1));
Test("XML external entities prohibited", () => Throws<XmlException>(() => FeedService.Parse("<!DOCTYPE rss [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><rss><channel><title>&x;</title></channel></rss>", "https://example.com")));
Test("Keyword OR matches desktop behavior", () => { Assert(Validation.Matches("[1080p] 中文", "720p|1080P", false)); Assert(!Validation.Matches("480p", "720p|1080p", false)); });
Test("Invalid regex rejected", () => Throws<ArgumentException>(() => Validation.Matches("test", "[", true)));
Test("Launch arguments: desktop switches are taken out, the rest reaches the host", () =>
{
    var mac = Aelora.Hosting.LaunchArguments.Parse(["--AutoStart", "--urls", "http://+:9000", UpdateInstaller.UpdatedFromArgument, "v1.0.0",
        "--server", "--desktop-child", "-psn_0_123"], mac: true);
    Assert(mac is { AutoStart: true, Server: true, Detached: true, ExplicitLauncher: false, UpdatedFrom: "v1.0.0" } && mac.HostArgs.SequenceEqual(["--urls", "http://+:9000"]));
    // The macOS roles mean nothing elsewhere and are left to the host.
    var windows = Aelora.Hosting.LaunchArguments.Parse(["--server", "--desktop-launcher", "--urls", "x"], mac: false);
    Assert(windows is { Server: false, ExplicitLauncher: false, AutoStart: false, UpdatedFrom: null } && windows.HostArgs.Length == 4);
});
Test("Safe directory segment preserves Chinese", () => { Assert(Validation.Segment("魔法/少女:01") == "魔法_少女_01"); Throws<ArgumentException>(() => Validation.Segment("..")); });
Test("HTTP URL excludes userinfo and file scheme", () => { Throws<ArgumentException>(() => Validation.HttpUrl("file:///a")); Throws<ArgumentException>(() => Validation.HttpUrl("http://user:pass@example.com")); });
Test("AI JSON strips fences", () => Assert(AiService.CleanJson("before\n" + '{' + "\"score\":8}" + "\nafter") == "{\"score\":8}"));
Test("AI push titles read work, season and episode from the answer", () =>
{
    Assert(PushTitles.Parse("```json\n{\"title\":\"葬送的芙莉莲\",\"season\":2,\"episode\":\"05\"}\n```") == "葬送的芙莉莲 第2季 第05集");
    Assert(PushTitles.Parse("{\"title\":\"Work\",\"season\":1,\"episode\":\"01-12\"}") == "Work 第01-12集");
    Assert(PushTitles.Parse("{\"title\":\"Work\",\"season\":0,\"episode\":\"12.5\"}") == "Work 第12.5集");
    Assert(PushTitles.Parse("{\"title\":\"Work\",\"episode\":\"OVA\"}") == "Work OVA");
    Assert(PushTitles.Parse("{\"title\":\"  Movie\\n Title \",\"season\":0,\"episode\":\"\"}") == "Movie Title");
    // Malformed decorations are dropped rather than losing the title.
    Assert(PushTitles.Parse("{\"title\":\"Work\",\"season\":\"2\",\"episode\":5}") == "Work");
    Assert(PushTitles.Parse("{\"title\":\"Work\",\"season\":200,\"episode\":\"" + new string('1', 30) + "\"}") == "Work");
    foreach (var answer in new[] { "{\"title\":\"\",\"season\":0,\"episode\":\"05\"}", "{\"season\":2}", "[]", "not json", "{\"title\":\"" + new string('x', 81) + "\"}" })
        Throws<InvalidDataException>(() => PushTitles.Parse(answer));
});
Test("AI push title prompt keeps CJK readable, lists the other video files and the folder, and asks for a Chinese name", () =>
{
    string? prompt = null, instruction = null;
    var title = PushTitles.Suggest("[G] 作品 [01-02]", ["[G] 作品 [01-02]", "[G] 作品 - 01.mkv", "[G] 作品 - 02.mkv"], "订阅/作品中文名/Season 1", (p, i, _) =>
    {
        prompt = p; instruction = i;
        return Task.FromResult("{\"title\":\"作品\",\"season\":0,\"episode\":\"01-02\"}");
    }).GetAwaiter().GetResult();
    Assert(title == "作品 第01-02集");
    var sent = System.Text.Json.Nodes.JsonNode.Parse(prompt!)!;
    Assert(prompt!.Contains("作品") && sent["name"]!.ToString() == "[G] 作品 [01-02]");
    Assert(sent["files"]!.AsArray().Select(x => x!.ToString()).SequenceEqual(["[G] 作品 - 01.mkv", "[G] 作品 - 02.mkv"]));
    Assert(sent["folder"]!.ToString() == "订阅/作品中文名/Season 1");
    Assert(instruction!.Contains("不可信") && instruction.Contains("\"title\"") && instruction.Contains("必须是简体中文作品名"));
});
Test("AI protocol custom version", () => Assert(AiProtocol.BuildRequestUrl(AiProtocolType.OpenAIChatCompletions, "https://example.com/v1", "test") == "https://example.com/v1/chat/completions"));
Test("AppConfig prefers canonical keys and falls back when they are missing or blank", () =>
{
    IConfiguration Config(string? current) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["AELORA_VALUE"] = current, ["ARIA2FAST_VALUE"] = "legacy"
    }).Build();
    Assert(AppConfig.Get(Config("canonical"), "AELORA_VALUE", "ARIA2FAST_VALUE") == "canonical");
    Assert(AppConfig.Get(Config(" "), "AELORA_VALUE", "ARIA2FAST_VALUE") == "legacy");
    Assert(AppConfig.GetWithSource(Config(""), "AELORA_VALUE", "ARIA2FAST_VALUE") == ("legacy", "ARIA2FAST_VALUE"));

    const string currentKey = "AELORA_TEST_COMPAT_VALUE";
    const string legacyKey = "ARIA2FAST_TEST_COMPAT_VALUE";
    var oldCurrent = Environment.GetEnvironmentVariable(currentKey);
    var oldLegacy = Environment.GetEnvironmentVariable(legacyKey);
    try
    {
        Environment.SetEnvironmentVariable(currentKey, "canonical");
        Environment.SetEnvironmentVariable(legacyKey, "legacy");
        Assert(AppConfig.GetEnvironmentVariable(currentKey, legacyKey) == "canonical");
        Environment.SetEnvironmentVariable(currentKey, " ");
        Assert(AppConfig.GetEnvironmentVariable(currentKey, legacyKey) == "legacy");
        Environment.SetEnvironmentVariable(currentKey, null);
        Assert(AppConfig.GetEnvironmentVariable(currentKey, legacyKey) == "legacy");
    }
    finally
    {
        Environment.SetEnvironmentVariable(currentKey, oldCurrent);
        Environment.SetEnvironmentVariable(legacyKey, oldLegacy);
    }
});
Test("macOS bundle data directory prefers Aelora and falls back only to an existing legacy directory", () =>
{
    var root = Directory.CreateTempSubdirectory("aelora-paths-");
    try
    {
        var preferred = Path.Combine(root.FullName, "Aelora");
        var legacy = Path.Combine(root.FullName, "Aria2Fast.Web");
        Assert(AppPaths.ResolveMacBundleDataDirectory(preferred, legacy) == preferred);
        Directory.CreateDirectory(legacy);
        Assert(AppPaths.ResolveMacBundleDataDirectory(preferred, legacy) == legacy);
        Directory.CreateDirectory(preferred);
        Assert(AppPaths.ResolveMacBundleDataDirectory(preferred, legacy) == preferred);
    }
    finally { root.Delete(recursive: true); }
});

Test("Tracker parser rejects unsupported and malformed entries and deduplicates", () =>
{
    var urls = TrackerService.Parse("udp://tracker.example:6969/announce\nhttps://tracker.example/a\nudp://tracker.example:6969/announce\nfile:///tmp/test\nwss://tracker.example\nhttps://user:password@example.com/a\n<html>error</html>\nhttps://example.com/a,b");
    Assert(urls.SequenceEqual(new[] { "udp://tracker.example:6969/announce", "https://tracker.example/a" }));
    Assert(TrackerService.Parse(string.Join('\n', Enumerable.Range(0, 200).Select(i => $"https://tracker{i}.example/announce"))).Count == 100);
});
Test("Local tuning preserves overrides and gates automatic trackers", () =>
{
    var state = new Aelora.Models.AppState();
    state.Settings.LocalOptions["split"] = "16";
    state.Settings.LocalOptions["bt-tracker"] = "https://manual.example/announce";
    state.Trackers.Urls = ["https://auto.example/announce"];
    Assert(LocalAriaOptions.Effective(state)["split"] == "16");
    Assert(!LocalAriaOptions.Trackers(state).Contains("auto.example"));
    state.Settings.TrackerAutoUpdate = true;
    Assert(LocalAriaOptions.Trackers(state).Contains("auto.example"));
    LocalAriaOptions.Validate(state.Settings);
    state.Settings.LocalOptions["split"] = "999";
    Throws<ArgumentException>(() => LocalAriaOptions.Validate(state.Settings));
});

var temporary = Path.Combine(Path.GetTempPath(), "aelora-tests-" + Guid.NewGuid().ToString("N"));
Test("Docker image defaults are overridden by legacy or canonical data and download directories", () =>
{
    var root = Path.Combine(temporary, "image-defaults");
    Directory.CreateDirectory(root);
    StateStore CreateStore(string name, string? dataDirectory = null, string? legacyDataDirectory = null,
        string? downloadDirectory = null, string? legacyDownloadDirectory = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["AELORA_DEFAULT_DATA_DIR"] = Path.Combine(root, name, "default-data"),
            ["AELORA_DEFAULT_DOWNLOAD_DIR"] = Path.Combine(root, name, "default-downloads"),
            ["AELORA_DATA_DIR"] = dataDirectory,
            ["ARIA2FAST_DATA_DIR"] = legacyDataDirectory,
            ["AELORA_DOWNLOAD_DIR"] = downloadDirectory,
            ["ARIA2FAST_DOWNLOAD_DIR"] = legacyDownloadDirectory
        };
        return new StateStore(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    var defaults = CreateStore("defaults");
    Assert(defaults.DataDirectory == Path.Combine(root, "defaults", "default-data"));
    Assert(defaults.Read().Settings.DownloadDirectory == Path.Combine(root, "defaults", "default-downloads"));

    var legacy = CreateStore("legacy", legacyDataDirectory: Path.Combine(root, "legacy", "old-data"),
        legacyDownloadDirectory: Path.Combine(root, "legacy", "old-downloads"));
    Assert(legacy.DataDirectory == Path.Combine(root, "legacy", "old-data"));
    Assert(legacy.Read().Settings.DownloadDirectory == Path.Combine(root, "legacy", "old-downloads"));

    var canonical = CreateStore("canonical", dataDirectory: Path.Combine(root, "canonical", "new-data"),
        legacyDataDirectory: Path.Combine(root, "canonical", "old-data"), downloadDirectory: Path.Combine(root, "canonical", "new-downloads"),
        legacyDownloadDirectory: Path.Combine(root, "canonical", "old-downloads"));
    Assert(canonical.DataDirectory == Path.Combine(root, "canonical", "new-data"));
    Assert(canonical.Read().Settings.DownloadDirectory == Path.Combine(root, "canonical", "new-downloads"));
});
Test("Retry restores BT trackers and selected files without treating web seeds as HTTP downloads", () =>
{
    var task = System.Text.Json.Nodes.JsonNode.Parse("""
        {"infoHash":"0123456789012345678901234567890123456789","dir":"/downloads","bittorrent":{"announceList":[["https://tracker.example/announce"]]},"files":[{"index":"2","selected":"true","uris":[{"uri":"https://example.com/webseed"}]}]}
        """)!;
    var (urls, options) = DownloadRetry.Source(task);
    Assert(urls.Single().StartsWith("magnet:?xt=urn:btih:") && urls[0].Contains("&tr="));
    Assert(options["select-file"] == "2" && options["dir"] == "/downloads" && options["continue"] == "true");
});
Test("Retry preserves mirrors and Windows filenames on any host OS", () =>
{
    var task = System.Text.Json.Nodes.JsonNode.Parse("""
        {"files":[{"path":"D:\\Downloads\\original.bin","uris":[{"uri":"https://example.com/a"},{"uri":"https://mirror.example/a"}]}]}
        """)!;
    var (urls, options) = DownloadRetry.Source(task);
    Assert(urls.Length == 2 && options["dir"] == "D:/Downloads/" && options["out"] == "original.bin");
});
Test("Desktop features reject Docker, headless override and unsupported platforms", () =>
{
    Assert(DesktopService.IsDesktop(true, null, null, null, false));
    Assert(!DesktopService.IsDesktop(true, "true", null, "true", false));
    Assert(!DesktopService.IsDesktop(true, null, "TRUE", null, false));
    Assert(!DesktopService.IsDesktop(true, null, null, "false", false));
    Assert(!DesktopService.IsDesktop(true, null, null, null, true));
    Assert(!DesktopService.IsDesktop(false, null, null, null, false));
});
Test("Desktop LAN only publishes private IPv4 addresses and distinguishes loopback from LAN", () =>
{
    foreach (var address in new[] { "10.0.0.1", "172.16.0.1", "172.31.255.254", "192.168.1.1" })
    {
        Assert(DesktopLan.IsPrivateIPv4(System.Net.IPAddress.Parse(address)));
        Assert(!DesktopLan.IsLocal(System.Net.IPAddress.Parse(address)));
    }
    foreach (var address in new[] { "0.0.0.0", "127.0.0.1", "10::1", "::1", "fc00::1", "169.254.1.1", "100.64.1.1", "172.15.255.255", "172.32.0.1", "192.169.1.1", "203.0.113.1" })
        Assert(!DesktopLan.IsPrivateIPv4(System.Net.IPAddress.Parse(address)));
    Assert(DesktopLan.IsLocal(System.Net.IPAddress.Loopback));
    Assert(DesktopLan.IsLocal(System.Net.IPAddress.IPv6Loopback));
    Assert(DesktopLan.IsLocal(System.Net.IPAddress.Loopback.MapToIPv6()));
    Assert(!DesktopLan.IsLocal(null));
});
Test("Desktop browser URL follows final binding, wildcard and IPv6", () =>
{
    Assert(DesktopService.LocalUrl(["http://0.0.0.0:8082"]) == "http://localhost:8082/");
    Assert(DesktopService.LocalUrl(["http://[::]:8081"]) == "http://localhost:8081/");
    Assert(DesktopService.LocalUrl(["http://*:9000"]) == "http://localhost:9000/");
});
Test("Port increments preserve hosts and reject exhaustion", () =>
{
    Assert(ListenPorts.Next("http://127.0.0.1:8080;https://[::]:8443") == "http://127.0.0.1:8081;https://[::]:8444");
    Assert(ListenPorts.Next("http://*:8080") == "http://*:8081");
    Throws<InvalidOperationException>(() => ListenPorts.Next("http://localhost:65535"));
    Assert(!ListenPorts.InUse(new IOException("unrelated failure")));
    Assert(ListenPorts.InUse(new IOException("wrapped", new Microsoft.AspNetCore.Connections.AddressInUseException("busy"))));
});
Test("Ports taken on loopback are skipped before binding, for wildcard, localhost and loopback hosts only", () =>
{
    Assert(ListenPorts.LoopbackPorts("http://0.0.0.0:8080;http://*:81;http://+:82;http://[::]:83;http://localhost:84;http://127.0.0.2:85;http://[::1]:86;http://192.168.1.2:87")
        .SequenceEqual([8080, 81, 82, 83, 84, 85, 86]));
    var taken = new HashSet<int> { 8080, 8081 };
    Assert(ListenPorts.SkipOccupied("http://0.0.0.0:8080", 99, taken.Contains) == ("http://0.0.0.0:8082", 2));
    Assert(ListenPorts.SkipOccupied("http://0.0.0.0:8080", 1, taken.Contains) == ("http://0.0.0.0:8081", 1));
    Assert(ListenPorts.SkipOccupied("http://192.168.1.2:8080", 99, taken.Contains) == ("http://192.168.1.2:8080", 0));
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    try { Assert(ListenPorts.LoopbackInUse(port)); }
    finally { listener.Stop(); }
    Assert(!ListenPorts.LoopbackInUse(port));
});
Test("Release versions parse tags, ignore build metadata and order prereleases before releases", () =>
{
    Assert(AppVersion.Parse("v1.2.3+abc123")! is { Text: "1.2.3", IsPrerelease: false, Display: "v1.2.3" });
    Assert(AppVersion.Parse("1.2")!.Text == "1.2.0" && AppVersion.Parse("v2")!.Text == "2.0.0");
    Assert(AppVersion.Parse("v1.3.0-beta.1")! is { Label: "beta.1", IsPrerelease: true });
    Assert(AppVersion.Parse("0.0.0-dev+abc")!.IsDevelopment && AppVersion.Parse("0.0.0-dev")!.Display == "开发版");
    Assert(AppVersion.Parse("nightly") is null && AppVersion.Parse("") is null && AppVersion.Parse("v1.2.3.4") is null);
    Assert(AppVersion.Parse("v1.2.3")!.IsOlderThan(AppVersion.Parse("v1.10.0")!));
    Assert(!AppVersion.Parse("v1.10.0")!.IsOlderThan(AppVersion.Parse("v1.9.9")!));
    Assert(AppVersion.Parse("v1.3.0-beta.1")!.IsOlderThan(AppVersion.Parse("v1.3.0")!));
    Assert(!AppVersion.Parse("v1.3.0")!.IsOlderThan(AppVersion.Parse("v1.3.0")!));
    Assert(AppVersion.Current is not null);
});
Test("Update checks read the GitHub release, its digests and the package for each system", () =>
{
    var digest = new string('a', 64);
    var json = """{"tag_name":"v1.4.0","html_url":"https://github.com/x/y/releases/tag/v1.4.0","published_at":"2026-12-01T08:00:00Z","body":"notes","draft":false,"prerelease":false,"assets":[""" +
        """{"name":"Aelora-win-x64.zip","browser_download_url":"https://github.com/x/y/releases/download/v1.4.0/Aelora-win-x64.zip","size":10,"digest":"sha256:""" + digest + "\"}," +
        """{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/x/y/releases/download/v1.4.0/SHA256SUMS.txt","size":1},""" +
        """{"name":"bad","browser_download_url":"file:///etc/passwd","size":1}]}""";
    var release = UpdateService.ParseRelease(json)!;
    Assert(release.Version.Text == "1.4.0" && release.Notes == "notes" && release.Published!.Value.Year == 2026);
    Assert(release.Assets.Count == 2 && release.Assets[0].Sha256 == digest.ToUpperInvariant() && release.Assets[1].Sha256 is null);
    Assert(UpdateService.ParseRelease(json.Replace("\"prerelease\":false", "\"prerelease\":true")) is null);
    Assert(UpdateService.ParseRelease(json.Replace("v1.4.0\",\"html", "nightly\",\"html")) is null);
    var sums = digest + "  Aelora-win-x64.zip\n" + new string('b', 64) + " *Aelora-osx-arm64.dmg\n";
    Assert(UpdateService.ChecksumFor(sums, "Aelora-osx-arm64.dmg") == new string('B', 64));
    Assert(UpdateService.ChecksumFor(sums, "Aelora-osx-x64.dmg") is null);
    var arch = System.Runtime.InteropServices.Architecture.Arm64;
    Assert(UpdateService.PackageName(arch, windows: true, mac: false) == "Aelora-win-x64.zip");
    Assert(UpdateService.PackageName(arch, windows: false, mac: true) == "Aelora-osx-arm64.dmg");
    Assert(UpdateService.PackageName(System.Runtime.InteropServices.Architecture.X64, windows: false, mac: true) == "Aelora-osx-x64.dmg");
    Assert(UpdateService.PackageName(arch, windows: false, mac: false) is null);
});
Test("Installing an update replaces program files, keeps data and settings, and restores everything on failure", () =>
{
    var root = Directory.CreateTempSubdirectory("aelora-update-");
    try
    {
        string Path(params string[] parts) => System.IO.Path.Combine([root.FullName, .. parts]);
        void Write(string file, string text) { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        Write(Path("app", "Aelora.exe"), "old");
        Write(Path("app", "wwwroot", "index.html"), "old");
        Write(Path("app", "wwwroot", "stale.js"), "old");
        Write(Path("app", "appsettings.json"), "user");
        Write(Path("app", "data", "state.json"), "keep");
        Write(Path("new", "Aelora.exe"), "new");
        Write(Path("new", "wwwroot", "index.html"), "new");
        Write(Path("new", "appsettings.json"), "default");
        Write(Path("new", "aria2", "aria2c.exe"), "new");
        Write(Path("new", "data", "unexpected.txt"), "no");
        var log = new List<string>();
        UpdateInstaller.ReplaceFiles(Path("new"), Path("app"), log.Add);
        Assert(File.ReadAllText(Path("app", "Aelora.exe")) == "new" && File.ReadAllText(Path("app", "wwwroot", "index.html")) == "new");
        Assert(!File.Exists(Path("app", "wwwroot", "stale.js")) && File.ReadAllText(Path("app", "aria2", "aria2c.exe")) == "new");
        Assert(File.ReadAllText(Path("app", "appsettings.json")) == "user" && File.ReadAllText(Path("app", "data", "state.json")) == "keep");
        Assert(!File.Exists(Path("app", "data", "unexpected.txt")) && !Directory.Exists(Path("app", ".update-backup")) && log.Count == 0);

        // A file that cannot be read stops the copy part-way; every replaced entry must come back.
        Write(Path("newer", "Aelora.exe"), "newer");
        Write(Path("newer", "wwwroot", "index.html"), "newer");
        Write(Path("newer", "zz-locked.txt"), "locked");
        using (new FileStream(Path("newer", "zz-locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Throws<IOException>(() => UpdateInstaller.ReplaceFiles(Path("newer"), Path("app"), log.Add));
        Assert(File.ReadAllText(Path("app", "Aelora.exe")) == "new" && File.ReadAllText(Path("app", "wwwroot", "index.html")) == "new");
        Assert(!File.Exists(Path("app", "zz-locked.txt")) && !Directory.Exists(Path("app", ".update-backup")) && log.Count == 1);
    }
    finally { root.Delete(recursive: true); }
});
Test("macOS startup preserves arguments as XML data and runs without Terminal", () =>
{
    var xml = System.Xml.Linq.XDocument.Parse(DesktopService.LaunchAgent(["/Apps/A & B/Aelora", "--urls", "http://localhost:8080"], "/Apps/A & B", "/data"));
    Assert(xml.Descendants("array").Single().Elements("string").First().Value == "/Apps/A & B/Aelora");
    Assert(xml.Descendants("true").Any());
    Assert(!xml.ToString().Contains("Terminal"));
});
Test("macOS autostart reads its target and refuses disk image or translocated paths", () =>
{
    var agent = DesktopService.LaunchAgent(["/Applications/Aelora.app/Contents/MacOS/Aelora", "--server", "--autostart"], "/", "/data");
    Assert(DesktopService.LaunchAgentProgram(agent) == "/Applications/Aelora.app/Contents/MacOS/Aelora");
    Assert(DesktopService.LaunchAgentProgram("") is null && DesktopService.LaunchAgentProgram("<plist><dict/></plist>") is null);
    var installed = "/Applications/Aelora.app/Contents/MacOS/Aelora";
    Assert(!DesktopService.IsTransientMacLocation(installed, _ => false));
    Assert(DesktopService.IsTransientMacLocation("/Volumes/Aelora/Aelora.app/Contents/MacOS/Aelora",
        directory => directory == "/Volumes/Aelora/Aelora.app/Contents/MacOS"));
    Assert(DesktopService.IsTransientMacLocation("/private/var/folders/x/AppTranslocation/1234/d/Aelora.app/Contents/MacOS/Aelora", _ => false));
});
Test("Legacy macOS LaunchAgents require a readable plist and an existing target", () =>
{
    Assert(DesktopService.HasLegacyWindowsAutoStart("Aelora.exe --autostart"));
    Assert(!DesktopService.HasLegacyWindowsAutoStart(" "));
    var xml = DesktopService.LaunchAgent(["/Applications/Aria2Fast Web.app/Contents/MacOS/Aelora"], "/", "/data");
    Assert(DesktopService.LegacyLaunchAgentActive(xml, path => path == "/Applications/Aria2Fast Web.app/Contents/MacOS/Aelora"));
    Assert(!DesktopService.LegacyLaunchAgentActive(xml, _ => false));
    Assert(!DesktopService.LegacyLaunchAgentActive("", _ => true));
    Assert(!DesktopService.LegacyLaunchAgentActive(null, _ => true));
    Assert(!DesktopService.LegacyLaunchAgentActive("<plist><dict/></plist>", _ => true));
});
Test("Desktop log rotates once it outgrows the limit and keeps one previous copy", () =>
{
    var folder = Directory.CreateTempSubdirectory("aelora-log-");
    try
    {
        var log = DesktopLog.PathIn(folder.FullName);
        Assert(!DesktopLog.Rotate(log, maxBytes: 4));
        File.WriteAllText(log, "1234");
        Assert(!DesktopLog.Rotate(log, maxBytes: 4) && File.Exists(log));
        File.WriteAllText(log + ".1", "old");
        File.WriteAllText(log, "12345");
        Assert(DesktopLog.Rotate(log, maxBytes: 4) && !File.Exists(log) && File.ReadAllText(log + ".1") == "12345");
    }
    finally { folder.Delete(recursive: true); }
});
Test("Windows launcher runs executable directly without VBS or cmd and quotes drive roots", () =>
{
    Assert(WindowsShell.QuoteArgument(@"D:\") == @"D:\");
    Assert(WindowsShell.QuoteArgument(@"D:\My Data\") == "\"D:\\My Data\\\\\"");
    Assert(WindowsShell.QuoteArgument(@"a ""b"" c") == "\"a \\\"b\\\" c\"");
    Assert(WindowsShell.QuoteArgument(@"C:\Apps & Tools\Aelora.exe") == "\"C:\\Apps & Tools\\Aelora.exe\"");
    var run = DesktopService.WindowsRunCommand(@"C:\Apps & Tools\Aelora.exe", @"C:\Apps & Tools", null, null);
    Assert(run == "\"C:\\Apps & Tools\\Aelora.exe\" --autostart");
    Assert(!run.Contains("wscript", StringComparison.OrdinalIgnoreCase) && !run.Contains(".vbs", StringComparison.OrdinalIgnoreCase) && !run.Contains("cmd.exe", StringComparison.OrdinalIgnoreCase));
    var (target, args) = DesktopService.WindowsLaunchTarget(@"C:\Apps & Tools\Aelora.exe", @"C:\Apps & Tools", "http://0.0.0.0:9090", @"D:\My Data\", autoStart: false);
    Assert(target == @"C:\Apps & Tools\Aelora.exe" && args == "--urls http://0.0.0.0:9090 --AELORA_DATA_DIR \"D:\\My Data\\\\\"");
    var (devTarget, devArgs) = DesktopService.WindowsLaunchTarget(@"C:\Program Files\dotnet\dotnet.exe", @"C:\Dev\App", null, null, autoStart: true);
    Assert(devTarget.EndsWith("dotnet.exe") && devArgs == @"C:\Dev\App\Aelora.dll --autostart");
});
Test("Embedded application icon contains multi-size entries and selects crisp frame", () =>
{
    using var stream = typeof(WindowsShell).Assembly.GetManifestResourceStream("Aelora.wwwroot.favicon.ico");
    Assert(stream is not null);
    using var ms = new MemoryStream();
    stream!.CopyTo(ms);
    var ico = ms.ToArray();
    Assert(WindowsShell.SelectIcoEntry(ico, 16, 16) is { Length: > 0 });
    Assert(WindowsShell.SelectIcoEntry(ico, 32, 32) is { Length: > 0 });
    Assert(WindowsShell.SelectIcoEntry(ico, 256, 256) is { Length: > 0 });
});
Test("Subscription paths match default, sanitized name, AI and season order", () =>
{
    Assert(DownloadPaths.Compose("D:\\Downloads\\", "作品:名称", 2, "识别名") == "D:\\Downloads/作品_名称/识别名/Season 2");
    Assert(DownloadPaths.Compose("/downloads/", "", 0) == "/downloads/");
});
Test("Desktop Hot thresholds and latest first release per group", () =>
{
    var now = new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.FromHours(8));
    string Group(int episode, string date) => $"<div class='subgroup-text'><a class='mikan-rss'>RSS</a></div><div class='episode-table'><table><tbody><tr><td></td><td><a class='magnet-link-wrap'>作品 - {episode:00}</a></td><td>1 GB</td><td>{date}</td></tr><tr><td></td><td><a class='magnet-link-wrap'>作品 - 99</a></td></tr></tbody></table></div>";
    var html = string.Concat(Enumerable.Range(1, 5).Select(i => Group(i, "2026/10/05 08:00")));
    var badges = MikanBadges.Parse(html, now);
    Assert(badges.Hot == "pink" && badges.LatestEpisode == 5 && badges.UpdatedGroups == 5);
    badges = MikanBadges.Parse(html + Group(6, "2026/10/04 08:00") + Group(12, "2026/10/06 08:00"), now);
    Assert(badges.Hot == "purple" && badges.LatestEpisode == 12 && badges.UpdatedGroups == 5);
    Assert(new AnimeBadges(4, 0, 0).Hot == "" && new AnimeBadges(6, 0, 0).Hot == "pink");
});
Directory.CreateDirectory(temporary);
try
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AELORA_DATA_DIR"] = temporary }).Build();
    var store = new StateStore(config);
    Test("Local subscription ownership survives a store reload between magnet metadata and payload completion", () =>
    {
        var data = Path.Combine(temporary, "subscription-downloads");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AELORA_DATA_DIR"] = data }).Build();
        var state = new StateStore(configuration);
        state.Update(s =>
        {
            s.Settings.Library.Enabled = false;
            s.Subscriptions.Add(new() { Id = "sub", History = [new("key", "Episode", "magnet:?xt=urn:btih:test", "metadata", DateTimeOffset.UtcNow)] });
        });
        var downloads = new SubscriptionDownloads(state, new AriaRpc(state, new HttpGateway(state)));
        var metadata = System.Text.Json.Nodes.JsonNode.Parse("""[{"gid":"metadata","status":"complete","followedBy":["payload"]}]""")!.AsArray();
        downloads.Capture(state.Read(), metadata);

        var restarted = new StateStore(configuration);
        Assert(restarted.Read().LocalSubscriptionDownloads["payload"] is { SubscriptionId: "sub", Files: null });
        var video = Path.Combine(data, "downloads", "episode.mkv");
        File.WriteAllText(video, "video");
        File.WriteAllText(Path.Combine(data, "downloads", "unselected.mkv"), "other file");
        var payload = System.Text.Json.Nodes.JsonNode.Parse("""
            [{"gid":"payload","status":"complete","files":[{"path":"downloads/episode.mkv","selected":"true"},{"path":"downloads/unselected.mkv","selected":"false"}]}]
            """)!.AsArray();
        new SubscriptionDownloads(restarted, new AriaRpc(restarted, new HttpGateway(restarted))).Capture(restarted.Read(), payload);
        var saved = new StateStore(configuration).Read().LocalSubscriptionDownloads["payload"];
        Assert(saved.SubscriptionId == "sub" && saved.Files?.Single().Path == video);
    });
    Test("AI results kept in state.json by older versions move to ai-cache.json, survive restart and enrich a cached anime detail", () =>
    {
        const string original = "Original summary";
        const string translated = "Cached translation";
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(original)));
        var review = new Aelora.Models.AiReview(8, "Cached review", DateTimeOffset.UtcNow, "Source link");
        store.Update(s => { s.LegacyTranslations = new() { [key] = translated }; s.LegacyReviews = new() { ["123:"] = review }; });
        var restarted = new StateStore(config);
        var ai = new AiService(restarted, new HttpGateway(restarted), new AiCacheStore(restarted));
        Assert(!File.ReadAllText(Path.Combine(temporary, "state.json")).Contains("Cached review") && new StateStore(config).Query(s => s.LegacyReviews == null && s.LegacyTranslations == null));
        Assert(new AiCacheStore(new StateStore(config)).Query(c => c.Reviews.ContainsKey("123:") && c.Translations[key] == translated));
        Assert(ai.Translate(original, CancellationToken.None).GetAwaiter().GetResult() == translated);
        Assert(ai.CachedTranslation("Changed summary") is null);
        using var memory = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        using (var entry = memory.CreateEntry("detail:123"))
            entry.Value = new Aelora.Models.AnimeDetail("123", "Title", original, [], null, null);
        var mikan = new MikanService(restarted, new HttpGateway(restarted), memory, ai, new MikanSites(restarted, new HttpGateway(restarted)));
        var detail = mikan.Detail("123", CancellationToken.None).GetAwaiter().GetResult();
        Assert(detail.Summary == translated && System.Text.Json.JsonSerializer.Serialize(detail.Review) == System.Text.Json.JsonSerializer.Serialize(review));
    });
    Test("Mikan requests never start a site check: before the background one they use the first configured site", () =>
    {
        var sites = new MikanSites(store, new HttpGateway(store));
        Assert(sites.Root().GetAwaiter().GetResult() == store.Read().Settings.MikanSites[0]);
        Assert(sites.Ordered().GetAwaiter().GetResult().SequenceEqual(store.Read().Settings.MikanSites));
        Assert(System.Text.Json.JsonSerializer.Serialize(sites.Status(), System.Text.Json.JsonSerializerOptions.Web) == "{\"active\":null,\"checking\":false,\"checkedAt\":null,\"sites\":[]}");
    });
    Test("Atomic persistence and snapshot isolation", () => { store.Update(s => s.Settings.ProxyUrl = "https://example.com"); var copy = store.Read(); copy.Settings.ProxyUrl = "changed"; Assert(new StateStore(config).Read().Settings.ProxyUrl == "https://example.com"); store.Update(s => s.Settings.ProxyUrl = ""); });
    Test("Shared reads keep their snapshot; what Update returns does not reach the saved state", () =>
    {
        var before = store.Query(s => s);
        var settings = store.Update(s => { s.Settings.ProxyUrl = "https://example.com"; return s.Settings; });
        Assert(before.Settings.ProxyUrl == "" && store.Query(s => s.Settings.ProxyUrl) == "https://example.com");
        settings.ProxyUrl = "changed by caller";
        Assert(store.Query(s => s.Settings.ProxyUrl) == "https://example.com" && store.Read().Settings.ProxyUrl == "https://example.com");
        store.Update(s => s.Settings.ProxyUrl = "");
    });
    Test("Data files keep Chinese text readable, and files with escaped text still load", () =>
    {
        store.Log("中文活动记录");
        Assert(File.ReadAllText(Path.Combine(temporary, "state.json")).Contains("中文活动记录"));
        File.WriteAllText(Path.Combine(temporary, "state.json"), File.ReadAllText(Path.Combine(temporary, "state.json")).Replace("中文活动记录", @"\u4E2D\u6587"));
        Assert(new StateStore(config).Query(s => s.Notices[0].Message) == "中文");
    });
    Test("Failed state update does not change persisted data", () => { Throws<InvalidOperationException>(() => store.Update(s => { s.SelectedNodeId = "bad"; throw new InvalidOperationException(); })); Assert(store.Read().SelectedNodeId == "local"); });
    Test("Desktop backup imports and deduplicates", () => { var backup = new BackupService(store); const string json = "[{\"Url\":\"https://example.com/rss\",\"Name\":\"测试\",\"Path\":\"/downloads\",\"AlreadyAddedDownloadModel\":[{\"Url\":\"https://example.com/old\",\"Name\":\"旧集\"}]}]"; Assert(backup.Import(json) == 1); Assert(backup.Import(json) == 0); var item = store.Read().Subscriptions.Single(); Assert(item.Initialized && item.Directory == "/downloads" && item.History.Count == 1); });
    Test("Backup merge retains local rules and merges remote history", () =>
    {
        var backup = new BackupService(store);
        var imported = backup.Import("[{\"url\":\"https://example.com/rss\",\"name\":\"remote-name\",\"history\":[{\"key\":\"new-key\",\"title\":\"new\",\"url\":\"https://example.com/new\",\"time\":\"2026-01-01T00:00:00Z\"}]}]");
        var merged = store.Read().Subscriptions.Single();
        Assert(imported == 0 && merged.Name == "测试" && merged.History.Count == 2);
    });
    Test("Traversal outside download root rejected", () => Throws<ArgumentException>(() => Validation.LocalFile(temporary, Path.Combine(temporary, "..", "outside"))));
    Test("Local existing file allowed", () => { var path = Path.Combine(temporary, "电影.mkv"); File.WriteAllText(path, "test"); Assert(Validation.LocalFile(temporary, path) == path); });
    Test("Corrupt state fails rather than resets", () => { File.WriteAllText(Path.Combine(temporary, "state.json"), "invalid-json"); Throws<System.Text.Json.JsonException>(() => new StateStore(config)); });
    Test("Single-instance lock prevents duplicates, publishes active URL, and releases cleanly", () =>
    {
        var lockDir = Path.Combine(temporary, "instance-lock");
        using (var first = InstanceLock.TryAcquire(lockDir))
        {
            Assert(first is not null);
            Assert(InstanceLock.TryAcquire(lockDir) is null);
            first!.Publish("http://localhost:8080/", openedBrowser: true);
            var running = InstanceLock.ReadRunning(lockDir);
            Assert(running is not null && running.ProcessId == Environment.ProcessId && running.Url == "http://localhost:8080/");
            Assert(!InstanceLock.ShouldOpenRunningBrowser(running!, running!.StartedAtUtc.AddMilliseconds(500), autoStart: false));
            Assert(InstanceLock.ShouldOpenRunningBrowser(running, running.StartedAtUtc.AddSeconds(3), autoStart: false));
            Assert(!InstanceLock.ShouldOpenRunningBrowser(running, running.StartedAtUtc.AddSeconds(10), autoStart: true));
            first.Publish("http://localhost:8080/", openedBrowser: false);
            var silent = InstanceLock.ReadRunning(lockDir)!;
            Assert(InstanceLock.ShouldOpenRunningBrowser(silent, silent.StartedAtUtc.AddMilliseconds(100), autoStart: false));
        }
        Assert(!File.Exists(Path.Combine(lockDir, InstanceLock.InfoFileName)));
        using var reacquired = InstanceLock.TryAcquire(lockDir);
        Assert(reacquired is not null);
    });
    if (OperatingSystem.IsWindows())
    {
        Test("Native Windows COM shortcut creates and reads .lnk without PowerShell or WSH", () =>
        {
            var lnk = Path.Combine(temporary, "Aelora Test.lnk");
            var exe = Environment.ProcessPath!;
            var workDir = Path.GetDirectoryName(exe)!;
            WindowsShell.CreateShortcut(lnk, exe, "--AELORA_DATA_DIR \"D:\\\\\"", workDir, exe, 0, "Aelora 测试快捷方式");
            Assert(File.Exists(lnk));
            var parsed = WindowsShell.ReadShortcut(lnk);
            Assert(string.Equals(parsed.TargetPath, exe, StringComparison.OrdinalIgnoreCase));
            Assert(parsed.Arguments == "--AELORA_DATA_DIR \"D:\\\\\"");
            Assert(string.Equals(parsed.WorkingDirectory, workDir, StringComparison.OrdinalIgnoreCase));
            Assert(parsed.Description == "Aelora 测试快捷方式");
            var (hIcon, owns) = WindowsShell.LoadAppIcon(16, 16);
            try { Assert(hIcon != IntPtr.Zero && owns); }
            finally { if (owns) WindowsShell.DestroyIconHandle(hIcon); }
        });
    }
Test("Auth defaults to passwordless without initial-password.txt and honors AELORA_PASSWORD and its legacy fallback", () =>
    {
        var authDir = Path.Combine(temporary, "auth-init");
        var emptyConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AELORA_DATA_DIR"] = authDir }).Build();
        var authStore = new StateStore(emptyConfig);
        AuthEndpoints.Initialize(authStore, emptyConfig);
        Assert(!AuthEndpoints.HasPassword(authStore) && !File.Exists(Path.Combine(authDir, "initial-password.txt")));
        var shortConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AELORA_DATA_DIR"] = authDir, ["ARIA2FAST_PASSWORD"] = "short" }).Build();
    var legacyError = Throws<ArgumentException>(() => AuthEndpoints.Initialize(authStore, shortConfig));
    Assert(legacyError.Message.Contains("ARIA2FAST_PASSWORD", StringComparison.Ordinal));
        var envConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AELORA_DATA_DIR"] = authDir, ["ARIA2FAST_PASSWORD"] = "env-password-2026" }).Build();
        AuthEndpoints.Initialize(authStore, envConfig);
        var hash = authStore.Read().PasswordHash;
        Assert(AuthEndpoints.HasPassword(authStore) && !File.Exists(Path.Combine(authDir, "initial-password.txt")));
    var canonicalConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["AELORA_DATA_DIR"] = authDir, ["AELORA_PASSWORD"] = "new-password-2026", ["ARIA2FAST_PASSWORD"] = "legacy-password-2026"
    }).Build();
    var (password, source) = AuthEndpoints.GetPassword(canonicalConfig);
    Assert(password == "new-password-2026" && source == "AELORA_PASSWORD" && AuthEndpoints.ManagedByEnvironment(canonicalConfig));
    AuthEndpoints.Initialize(authStore, canonicalConfig);
    Assert(authStore.Read().PasswordHash != hash);
    var canonicalErrorConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["AELORA_DATA_DIR"] = authDir, ["AELORA_PASSWORD"] = "short"
    }).Build();
    var canonicalError = Throws<ArgumentException>(() => AuthEndpoints.Initialize(authStore, canonicalErrorConfig));
    Assert(canonicalError.Message.Contains("AELORA_PASSWORD", StringComparison.Ordinal));
        AuthEndpoints.Initialize(authStore, emptyConfig);
    Assert(authStore.Read().PasswordHash != hash);
    });
}
finally { Directory.Delete(temporary, true); }
AnimeSourcesTests.Run();
LibraryTests.Run();
PlaybackTests.Run();
MediaTests.Run();
FfmpegDownloadTests.Run();
await CategoryTests.Run();
await EnrichTests.Run();
await AiResearchTests.Run();
await SubscriptionAutofillTests.Run();
await LocalAriaStartupTests.Run();
return TestRunner.Summary();
