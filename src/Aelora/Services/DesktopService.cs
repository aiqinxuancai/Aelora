using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Aelora.Infrastructure;

namespace Aelora.Services;

/// <param name="UpdatedFrom">The address of the version that installed this one, whose open page reloads itself.</param>
public sealed record DesktopLaunchContext(string? ConfiguredUrls, bool AutoStart, bool CustomDataDirectory, string? UpdatedFrom = null);

public sealed class DesktopService(IConfiguration config, StateStore store, DesktopLaunchContext launch, IHostApplicationLifetime lifetime,
    InstanceLock instanceLock, MacTrayService? macTray = null, DesktopLan? lan = null)
{
    private const string Label = "com.aelora.app";
    private const string LegacyLabel = "com.aria2fast.web";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyVbsFileName = "desktop-launch.vbs";

    public bool Available => IsDesktop(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(),
        config["DOTNET_RUNNING_IN_CONTAINER"], config["DOTNET_RUNNING_IN_CONTAINERS"], AppConfig.Get(config, "AELORA_DESKTOP", "ARIA2FAST_DESKTOP"), File.Exists("/.dockerenv"));

    public static bool IsDesktop(bool supported, string? container, string? containers, string? desktop, bool dockerFile) =>
        supported && !dockerFile && !string.Equals(container, "true", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(containers, "true", StringComparison.OrdinalIgnoreCase) && !string.Equals(desktop, "false", StringComparison.OrdinalIgnoreCase);

    public string? BrowserUrl { get; private set; }
    public event Action<string>? UrlReady;
    private string Agent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");
    private string LegacyAgent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", LegacyLabel + ".plist");

    public DesktopStatus Status(bool local = true)
    {
        var available = Available && (lan is null || local);
        var autoStart = available && IsAutoStartEnabled();
        var legacyAutoStart = available && HasLegacyAutoStart();
        var url = lan is null || local ? BrowserUrl : null;
        var tray = available && (OperatingSystem.IsWindows() || macTray?.Available == true);
        var dataDirectory = available ? store.DataDirectory : null;
        var downloadDirectory = available ? store.Query(s => s.Settings.DownloadDirectory) : null;
        var status = new DesktopStatus(available, autoStart, legacyAutoStart, url, tray, dataDirectory, downloadDirectory) { Lan = available ? lan?.Status() : null };
        return OperatingSystem.IsMacOS() ? status with { Platform = "macos", Bundle = store.Paths.IsMacBundle } : status;
    }

    public void Started(IEnumerable<string> addresses)
    {
        BrowserUrl = LocalUrl(addresses);
        if (BrowserUrl is null) return;
        lan?.Start(addresses);
        var shouldOpen = Available && !launch.AutoStart && !SameAddress(launch.UpdatedFrom, BrowserUrl);
        instanceLock.Publish(BrowserUrl, openedBrowser: shouldOpen);
        UrlReady?.Invoke(BrowserUrl);
        if (!shouldOpen) return;
        try { OpenBrowser(BrowserUrl); }
        catch (Exception ex) { store.Log("自动打开浏览器失败：" + ex.Message, "warning"); }
    }

    private static bool SameAddress(string? previous, string current) =>
        Uri.TryCreate(previous, UriKind.Absolute, out var before) && Uri.TryCreate(current, UriKind.Absolute, out var now)
        && Uri.Compare(before, now, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    public static void OpenBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("无效的访问地址：" + url);
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        else
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start)?.Dispose();
        }
    }

    public static string? LocalUrl(IEnumerable<string> addresses)
    {
        foreach (var address in addresses.OrderBy(x => x.StartsWith("https:") ? 1 : 0))
        {
            var normalized = address.Replace("://*:", "://localhost:").Replace("://+:", "://localhost:");
            if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            var builder = new UriBuilder(uri);
            if (uri.Host is "0.0.0.0" or "[::]" or "::") builder.Host = "localhost";
            return builder.Uri.AbsoluteUri;
        }
        return null;
    }

    private void RequireDesktop()
    {
        if (!Available) throw new ArgumentException("此运行环境不支持桌面集成");
        if (BrowserUrl is null) throw new InvalidOperationException("服务尚未就绪");
    }

    public DesktopLan RequireLan()
    {
        RequireDesktop();
        return lan ?? throw new ArgumentException("监听地址已由启动参数或服务配置指定，无法通过桌面设置更改");
    }

    public bool IsAutoStartEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Aelora") is string value && !string.IsNullOrWhiteSpace(value);
        }
        if (!File.Exists(Agent)) return false;
        // A login item whose program was moved, deleted or ejected with its disk image no longer starts anything.
        try { return LaunchAgentProgram(File.ReadAllText(Agent)) is not { } program || File.Exists(program); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public bool HasLegacyAutoStart()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return HasLegacyWindowsAutoStart(key?.GetValue("Aria2Fast.Web") as string);
        }
        if (!OperatingSystem.IsMacOS()) return false;
        try { return File.Exists(LegacyAgent) && LegacyLaunchAgentActive(File.ReadAllText(LegacyAgent), File.Exists); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool HasLegacyWindowsAutoStart(string? value) => !string.IsNullOrWhiteSpace(value);

    public static bool LegacyLaunchAgentActive(string? xml, Func<string, bool> fileExists)
    {
        if (xml is null) return false;
        var program = LaunchAgentProgram(xml);
        return program is not null && fileExists(program);
    }

    /// <summary>The program a LaunchAgent starts, or null when the file is not a plist this app can read.</summary>
    public static string? LaunchAgentProgram(string xml)
    {
        try { return XDocument.Parse(xml).Descendants("array").FirstOrDefault()?.Elements("string").FirstOrDefault()?.Value; }
        catch (XmlException) { return null; }
    }

    /// <summary>
    /// An app opened straight from a mounted disk image, or translocated by Gatekeeper because it was never moved,
    /// runs from a read-only path that is gone after ejecting or restarting.
    /// </summary>
    public static bool IsTransientMacLocation(string executable, Func<string, bool> isReadOnlyVolume)
    {
        if (executable.Contains("/AppTranslocation/", StringComparison.Ordinal)) return true;
        var slash = executable.LastIndexOf('/');
        return isReadOnlyVolume(slash > 0 ? executable[..slash] : executable);
    }

    public static (string TargetPath, string Arguments) WindowsLaunchTarget(string processPath, string baseDirectory, string? configuredUrls, string? customDataDirectory, bool autoStart)
    {
        var args = new List<string>();
        var lastSep = processPath.LastIndexOfAny(['\\', '/']);
        var fileName = lastSep >= 0 ? processPath[(lastSep + 1)..] : processPath;
        if (Path.GetFileNameWithoutExtension(fileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Add(baseDirectory.TrimEnd('\\', '/') + "\\Aelora.dll");
        if (autoStart) args.Add("--autostart");
        if (!string.IsNullOrWhiteSpace(configuredUrls)) { args.Add("--urls"); args.Add(configuredUrls); }
        if (!string.IsNullOrWhiteSpace(customDataDirectory)) { args.Add("--AELORA_DATA_DIR"); args.Add(customDataDirectory); }
        return (processPath, WindowsShell.FormatCommandLine(args));
    }

    public static string WindowsRunCommand(string processPath, string baseDirectory, string? configuredUrls, string? customDataDirectory)
    {
        var (target, args) = WindowsLaunchTarget(processPath, baseDirectory, configuredUrls, customDataDirectory, autoStart: true);
        var quoted = WindowsShell.QuoteArgument(target);
        return string.IsNullOrEmpty(args) ? quoted : quoted + " " + args;
    }

    private string[] MacLaunchArguments(bool autoStart)
    {
        var process = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径");
        var args = new List<string> { process };
        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Add(Path.Combine(AppContext.BaseDirectory, "Aelora.dll"));
        if (autoStart) args.AddRange([MacDesktopLauncher.ServerArgument, "--autostart"]);
        else args.Add(MacDesktopLauncher.LauncherArgument);
        if (!string.IsNullOrWhiteSpace(launch.ConfiguredUrls)) args.AddRange(["--urls", launch.ConfiguredUrls]);
        if (launch.CustomDataDirectory) args.AddRange(["--AELORA_DATA_DIR", store.DataDirectory]);
        return args.ToArray();
    }

    private void CleanupLegacyVbs()
    {
        var legacy = Path.Combine(store.DataDirectory, LegacyVbsFileName);
        try { if (File.Exists(legacy)) File.Delete(legacy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void SetAutoStart(bool enabled)
    {
        RequireDesktop();
        if (OperatingSystem.IsWindows())
        {
            CleanupLegacyVbs();
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                var process = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径");
                var command = WindowsRunCommand(process, AppContext.BaseDirectory, launch.ConfiguredUrls, launch.CustomDataDirectory ? store.DataDirectory : null);
                key.SetValue("Aelora", command);
            }
            else key.DeleteValue("Aelora", false);
            key.DeleteValue("Aria2Fast.Web", false);
        }
        else if (enabled)
        {
            var arguments = MacLaunchArguments(autoStart: true);
            if (IsTransientMacLocation(arguments[0], MacShell.IsOnReadOnlyVolume))
                throw new ArgumentException("Aelora 正从磁盘映像或临时位置运行，下次登录时将找不到它。请先将应用拖到「应用程序」文件夹，从那里打开后再开启自启。");
            Directory.CreateDirectory(Path.GetDirectoryName(Agent)!);
            var temporary = Agent + ".tmp";
            var previousLegacy = File.Exists(LegacyAgent) ? File.ReadAllText(LegacyAgent) : null;
            File.WriteAllText(temporary, LaunchAgent(arguments, AppContext.BaseDirectory, store.DataDirectory));
            try
            {
                if (previousLegacy is not null) File.Delete(LegacyAgent);
                File.Move(temporary, Agent, true);
            }
            catch
            {
                if (previousLegacy is not null && !File.Exists(LegacyAgent)) File.WriteAllText(LegacyAgent, previousLegacy);
                throw;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        else
        {
            if (File.Exists(Agent)) File.Delete(Agent);
            if (File.Exists(LegacyAgent)) File.Delete(LegacyAgent);
        }
    }

    public static string LaunchAgent(IEnumerable<string> arguments, string directory, string data) =>
        new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
            new XElement("key", "Label"), new XElement("string", Label),
            new XElement("key", "ProgramArguments"), new XElement("array", arguments.Select(x => new XElement("string", x))),
            new XElement("key", "WorkingDirectory"), new XElement("string", directory),
            new XElement("key", "RunAtLoad"), new XElement("true"),
            new XElement("key", "StandardOutPath"), new XElement("string", DesktopLog.PathIn(data)),
            new XElement("key", "StandardErrorPath"), new XElement("string", Path.Combine(data, "desktop-error.log")))).ToString();

    public Task<string> CreateShortcut(CancellationToken ct)
    {
        RequireDesktop();
        if (store.Paths.IsMacBundle) throw new ArgumentException("可将 Aelora 添加到 Dock");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop)) throw new InvalidOperationException("找不到当前用户的桌面目录");
        if (OperatingSystem.IsWindows())
        {
            CleanupLegacyVbs();
            var process = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径");
            var (target, arguments) = WindowsLaunchTarget(process, AppContext.BaseDirectory, launch.ConfiguredUrls, launch.CustomDataDirectory ? store.DataDirectory : null, autoStart: false);
            var devIcon = Path.Combine(AppContext.BaseDirectory, "wwwroot", "favicon.ico");
            var iconPath = Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && File.Exists(devIcon)
                ? devIcon
                : target;
            var path = Path.Combine(desktop, "Aelora.lnk");
            WindowsShell.CreateShortcut(path, target, arguments, AppContext.BaseDirectory, iconPath, 0, "Aelora - 下载、追番与个人媒体库");
            return Task.FromResult(path);
        }
        else
        {
            var path = Path.Combine(desktop, "Aelora.app");
            var contents = Path.Combine(path, "Contents");
            Directory.CreateDirectory(Path.Combine(contents, "MacOS"));
            var plist = new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
                new XElement("key", "CFBundleExecutable"), new XElement("string", "launch"),
                new XElement("key", "CFBundleIdentifier"), new XElement("string", Label + ".launcher"),
                new XElement("key", "CFBundlePackageType"), new XElement("string", "APPL"),
                new XElement("key", "LSUIElement"), new XElement("true")));
            File.WriteAllText(Path.Combine(contents, "Info.plist"), plist.ToString());
            var launcher = Path.Combine(contents, "MacOS", "launch");
            static string Sh(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";
            var command = string.Join(" ", MacLaunchArguments(autoStart: false).Select(Sh));
            File.WriteAllText(launcher, "#!/bin/sh\ncd " + Sh(AppContext.BaseDirectory) + " || exit 1\nexec " + command + "\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return Task.FromResult(path);
        }
    }

    public string OpenFolder(string target)
    {
        RequireDesktop();
        var path = target switch
        {
            "downloads" => store.Query(s => s.Settings.DownloadDirectory),
            "data" => store.DataDirectory,
            _ => throw new ArgumentException("不支持的目录类型")
        };
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(full);
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("explorer.exe") { UseShellExecute = false }
            : new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add(full);
        Process.Start(start)?.Dispose();
        return full;
    }

    public void RequestQuit()
    {
        RequireDesktop();
        _ = Task.Run(async () =>
        {
            await Task.Delay(150);
            lifetime.StopApplication();
        });
    }
}

public sealed record DesktopStatus(bool Available, bool AutoStart, bool LegacyAutoStart, string? Url, bool Tray, string? DataDirectory, string? DownloadDirectory)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DesktopLanStatus? Lan { get; init; }
    /// <summary>Only on macOS, which the settings page words differently.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Platform { get; init; }
    /// <summary>Only on macOS: whether this is the .app from the DMG rather than an older flat package.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Bundle { get; init; }
}
