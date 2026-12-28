using System.Text;
using Aelora.Endpoints;
using Aelora.Hosting;
using Aelora.Infrastructure;
using Aelora.Services;

// A downloaded version replacing the installed one runs only the installer, before any host or instance logic.
if (args.Length > 0 && args[0] == UpdateInstaller.Argument) return UpdateInstaller.Run(args[1..]);

if (OperatingSystem.IsWindows() && (Console.IsOutputRedirected || Console.IsErrorRedirected))
{
    try { Console.OutputEncoding = new UTF8Encoding(false); }
    catch (IOException) { }
}

var mac = OperatingSystem.IsMacOS();
var launch = LaunchArguments.Parse(args, mac);
var desktopMode = DesktopService.IsDesktop(OperatingSystem.IsWindows() || mac,
    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINERS"),
    AppConfig.GetEnvironmentVariable("AELORA_DESKTOP", "ARIA2FAST_DESKTOP"), File.Exists("/.dockerenv"));
string? dataDirectory = null;

try
{
    var paths = new AppPaths();
    dataDirectory = paths.DataDirectory;
    var hostOptions = new WebApplicationOptions { Args = launch.HostArgs, ContentRootPath = paths.ContentRoot };
    var firstBuilder = WebApplication.CreateBuilder(hostOptions);
    var configuration = firstBuilder.Configuration;

    var configuredDataDir = AppConfig.Get(configuration, "AELORA_DATA_DIR", "ARIA2FAST_DATA_DIR");
    var defaultDataDir = string.IsNullOrWhiteSpace(configuredDataDir) ? configuration["AELORA_DEFAULT_DATA_DIR"] : configuredDataDir;
    paths = paths.WithDataDirectory(defaultDataDir);
    dataDirectory = paths.DataDirectory;
    var configuredUrls = string.IsNullOrWhiteSpace(configuration["urls"]) ? null : configuration["urls"];
    desktopMode = DesktopService.IsDesktop(OperatingSystem.IsWindows() || mac,
        configuration["DOTNET_RUNNING_IN_CONTAINER"], configuration["DOTNET_RUNNING_IN_CONTAINERS"], AppConfig.Get(configuration, "AELORA_DESKTOP", "ARIA2FAST_DESKTOP"), File.Exists("/.dockerenv"));
    var launchContext = new DesktopLaunchContext(configuredUrls, launch.AutoStart, !string.IsNullOrWhiteSpace(configuredDataDir), launch.UpdatedFrom);

    if (mac && desktopMode && !launch.AutoStart && !launch.Server && (paths.IsMacBundle || launch.ExplicitLauncher))
        return MacDesktopLauncher.Run(paths, launch.UpdatedFrom is null ? launch.HostArgs : [.. launch.HostArgs, UpdateInstaller.UpdatedFromArgument, launch.UpdatedFrom]);

    if (launch.Detached) MacShell.DetachFromLauncher();

    var (instanceLock, existing) = InstanceLock.AcquireOrWaitAsync(dataDirectory, TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    if (instanceLock is null)
    {
        if (existing is not null)
        {
            if (desktopMode)
            {
                if (InstanceLock.ShouldOpenRunningBrowser(existing, DateTimeOffset.UtcNow, launch.AutoStart))
                {
                    try { DesktopService.OpenBrowser(existing.Url); }
                    catch (Exception ex) { Console.Error.WriteLine("打开运行中实例失败：" + ex.Message); }
                }
                return 0;
            }
            Console.Error.WriteLine($"Aelora 已在运行（PID {existing.ProcessId}）：{existing.Url}");
            return 1;
        }
        var busyMessage = $"数据目录正在被另一个 Aelora 进程使用：{dataDirectory}";
        Console.Error.WriteLine(busyMessage);
        if (launch.Detached) MacDesktopLauncher.ReportChildFailure(busyMessage);
        if (ShowStartupDialogs(desktopMode, launch.Detached))
            DesktopDialogs.ShowError("Aelora 已在运行", busyMessage);
        return 1;
    }

    using var heldLock = instanceLock;
    // launchd opens a login item's StandardOutPath itself. This process now owns the data directory, so it can rotate
    // that log before anything writes to the console.
    if (mac && desktopMode && launch.AutoStart && launch.Server && !DesktopDialogs.HasTerminal)
        DesktopLog.RotateInheritedOutput(DesktopLog.PathIn(dataDirectory));
    if (mac && desktopMode)
    {
        return MacTrayService.Run(async (tray, ct) =>
        {
            try { return await RunWebHostAsync(firstBuilder, hostOptions, paths, launchContext, desktopMode, heldLock, tray, ct); }
            finally { heldLock.Dispose(); }
        });
    }
    return RunWebHostAsync(firstBuilder, hostOptions, paths, launchContext, desktopMode, heldLock, null, CancellationToken.None).GetAwaiter().GetResult();
}
catch (Exception ex)
{
    var logPath = WriteStartupErrorLog(dataDirectory, ex);
    Console.Error.WriteLine(ex);
    if (launch.Detached) MacDesktopLauncher.ReportChildFailure(ex.Message);
    if (ShowStartupDialogs(desktopMode, launch.Detached))
    {
        var details = logPath is null ? "" : $"\n\n详细日志：\n{logPath}";
        DesktopDialogs.ShowError("Aelora 启动失败", $"无法启动 Aelora：\n\n{ex.Message}{details}");
    }
    return 1;
}

// A detached server leaves startup errors to the launcher waiting for it, unless that launcher has stopped waiting.
static bool ShowStartupDialogs(bool desktopMode, bool detached) =>
    desktopMode && (!detached || MacShell.LauncherExited()) && (OperatingSystem.IsWindows() || !DesktopDialogs.HasTerminal);

// Builds and runs the web host. A port taken while starting is retried on the next one (up to 100), with a fresh host each time.
static async Task<int> RunWebHostAsync(WebApplicationBuilder firstBuilder, WebApplicationOptions hostOptions,
    AppPaths paths, DesktopLaunchContext launchContext, bool desktopMode, InstanceLock heldLock, MacTrayService? macTray, CancellationToken ct)
{
    string? retryUrls = null;
    for (var portAttempt = 0; ; portAttempt++)
    {
        var builder = portAttempt == 0 ? firstBuilder : WebApplication.CreateBuilder(hostOptions);
        var fixedEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        var manageLan = desktopMode && !fixedEndpoints && launchContext.ConfiguredUrls is null;
        var urls = retryUrls ?? launchContext.ConfiguredUrls ?? (manageLan ? ListenPorts.DesktopUrl : ListenPorts.DefaultUrls);
        if (!fixedEndpoints)
        {
            // Skip ports taken on loopback before starting: cheaper than a failed start, which also restarts aria2,
            // and it catches programs bound only to 127.0.0.1 that a wildcard bind would not collide with.
            var (free, skipped) = ListenPorts.SkipOccupied(urls, 99 - portAttempt);
            if (skipped > 0) Console.WriteLine("监听端口已被其他程序占用，改用：" + free);
            urls = free;
            portAttempt += skipped;
        }
        if (manageLan) DesktopLan.Configure(builder, urls);
        else builder.WebHost.UseUrls(urls);
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 24 * 1024 * 1024);
        builder.Services.AddAelora(paths, launchContext, heldLock, macTray);
        await using var app = builder.Build();
        AuthEndpoints.Initialize(app.Services.GetRequiredService<StateStore>(), builder.Configuration);
        app.UseAelora();
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            app.Services.GetRequiredService<DesktopService>().Started(app.Urls);
            if (macTray is not null) macTray.Attach(app.Services.GetRequiredService<DesktopMenuService>());
        });
        try
        {
            await app.RunAsync(ct);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception error) when (ListenPorts.InUse(error) && portAttempt < 99 && !fixedEndpoints)
        {
            retryUrls = ListenPorts.Next(urls);
            Console.WriteLine("监听端口被占用，重试：" + retryUrls);
        }
    }
}

static string? WriteStartupErrorLog(string? dataDirectory, Exception error)
{
    var content = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}]\r\n{error}\r\n\r\n";
    var fallback = Path.Combine(Path.GetTempPath(), "Aelora-error.log");
    var candidates = dataDirectory is null ? new[] { fallback } : new[] { Path.Combine(dataDirectory, "Aelora-error.log"), fallback };
    foreach (var candidate in candidates)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            File.AppendAllText(candidate, content);
            return candidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    return null;
}

public partial class Program;
