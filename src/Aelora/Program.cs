using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Aelora.Endpoints;
using Aelora.Infrastructure;
using Aelora.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

// A downloaded version replacing the installed one runs only the installer, before any host or instance logic.
if (args.Length > 0 && args[0] == UpdateInstaller.Argument) return UpdateInstaller.Run(args[1..]);

if (OperatingSystem.IsWindows() && (Console.IsOutputRedirected || Console.IsErrorRedirected))
{
    try { Console.OutputEncoding = new UTF8Encoding(false); }
    catch (IOException) { }
}

var mac = OperatingSystem.IsMacOS();
var autoStart = args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
var server = mac && args.Contains(MacDesktopLauncher.ServerArgument, StringComparer.OrdinalIgnoreCase);
var explicitLauncher = mac && args.Contains(MacDesktopLauncher.LauncherArgument, StringComparer.OrdinalIgnoreCase);
var detached = server && args.Contains(MacDesktopLauncher.ChildArgument, StringComparer.OrdinalIgnoreCase);
// Set by the installer: the page that started the update reloads itself, so the restarted version need not open another tab.
var updatedFromIndex = Array.FindIndex(args, arg => arg.Equals(UpdateInstaller.UpdatedFromArgument, StringComparison.OrdinalIgnoreCase));
var updatedFrom = updatedFromIndex >= 0 && updatedFromIndex + 1 < args.Length ? args[updatedFromIndex + 1] : null;
var hostArgs = args.Where((arg, index) => !arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase) &&
    (updatedFromIndex < 0 || index != updatedFromIndex && index != updatedFromIndex + 1) &&
    (!mac || !IsMacLaunchArgument(arg))).ToArray();
var desktopMode = DesktopService.IsDesktop(OperatingSystem.IsWindows() || mac,
    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINERS"),
    AppConfig.GetEnvironmentVariable("AELORA_DESKTOP", "ARIA2FAST_DESKTOP"), File.Exists("/.dockerenv"));
string? dataDirectory = null;

try
{
    var paths = new AppPaths();
    dataDirectory = paths.DataDirectory;
    var hostOptions = new WebApplicationOptions { Args = hostArgs, ContentRootPath = paths.ContentRoot };
    var firstBuilder = WebApplication.CreateBuilder(hostOptions);
    var configuration = firstBuilder.Configuration;

    var configuredDataDir = AppConfig.Get(configuration, "AELORA_DATA_DIR", "ARIA2FAST_DATA_DIR");
    var defaultDataDir = string.IsNullOrWhiteSpace(configuredDataDir) ? configuration["AELORA_DEFAULT_DATA_DIR"] : configuredDataDir;
    paths = paths.WithDataDirectory(defaultDataDir);
    dataDirectory = paths.DataDirectory;
    var configuredUrls = string.IsNullOrWhiteSpace(configuration["urls"]) ? null : configuration["urls"];
    desktopMode = DesktopService.IsDesktop(OperatingSystem.IsWindows() || mac,
        configuration["DOTNET_RUNNING_IN_CONTAINER"], configuration["DOTNET_RUNNING_IN_CONTAINERS"], AppConfig.Get(configuration, "AELORA_DESKTOP", "ARIA2FAST_DESKTOP"), File.Exists("/.dockerenv"));
    var launchContext = new DesktopLaunchContext(configuredUrls, autoStart, !string.IsNullOrWhiteSpace(configuredDataDir), updatedFrom);

    if (mac && desktopMode && !autoStart && !server && (paths.IsMacBundle || explicitLauncher))
        return MacDesktopLauncher.Run(paths, updatedFrom is null ? hostArgs : [.. hostArgs, UpdateInstaller.UpdatedFromArgument, updatedFrom]);

    if (detached) MacShell.DetachFromLauncher();

    var (instanceLock, existing) = InstanceLock.AcquireOrWaitAsync(dataDirectory, TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    if (instanceLock is null)
    {
        if (existing is not null)
        {
            if (desktopMode)
            {
                if (InstanceLock.ShouldOpenRunningBrowser(existing, DateTimeOffset.UtcNow, autoStart))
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
        if (detached) MacDesktopLauncher.ReportChildFailure(busyMessage);
        if (ShowStartupDialogs(desktopMode, detached))
            DesktopDialogs.ShowError("Aelora 已在运行", busyMessage);
        return 1;
    }

    using var heldLock = instanceLock;
    // launchd opens a login item's StandardOutPath itself. This process now owns the data directory, so it can rotate
    // that log before anything writes to the console.
    if (mac && desktopMode && autoStart && server && !DesktopDialogs.HasTerminal)
        DesktopLog.RotateInheritedOutput(DesktopLog.PathIn(dataDirectory));
    if (mac && desktopMode)
    {
        return MacTrayService.Run(async (tray, ct) =>
        {
            try { return await RunWebHostAsync(firstBuilder, hostOptions, paths, launchContext, heldLock, tray, ct); }
            finally { heldLock.Dispose(); }
        });
    }
    return RunWebHostAsync(firstBuilder, hostOptions, paths, launchContext, heldLock, null, CancellationToken.None).GetAwaiter().GetResult();
}
catch (Exception ex)
{
    var logPath = WriteStartupErrorLog(dataDirectory, ex);
    Console.Error.WriteLine(ex);
    if (detached) MacDesktopLauncher.ReportChildFailure(ex.Message);
    if (ShowStartupDialogs(desktopMode, detached))
    {
        var details = logPath is null ? "" : $"\n\n详细日志：\n{logPath}";
        DesktopDialogs.ShowError("Aelora 启动失败", $"无法启动 Aelora：\n\n{ex.Message}{details}");
    }
    return 1;
}

static bool IsMacLaunchArgument(string arg) =>
    arg.Equals(MacDesktopLauncher.ServerArgument, StringComparison.OrdinalIgnoreCase) ||
    arg.Equals(MacDesktopLauncher.LauncherArgument, StringComparison.OrdinalIgnoreCase) ||
    arg.Equals(MacDesktopLauncher.ChildArgument, StringComparison.OrdinalIgnoreCase) ||
    arg.StartsWith("-psn_", StringComparison.Ordinal);

// A detached server leaves startup errors to the launcher waiting for it, unless that launcher has stopped waiting.
static bool ShowStartupDialogs(bool desktopMode, bool detached) =>
    desktopMode && (!detached || MacShell.LauncherExited()) && (OperatingSystem.IsWindows() || !DesktopDialogs.HasTerminal);

static async Task<int> RunWebHostAsync(WebApplicationBuilder firstBuilder, WebApplicationOptions hostOptions,
    AppPaths paths, DesktopLaunchContext launchContext, InstanceLock heldLock, MacTrayService? macTray, CancellationToken ct)
{
    string? retryUrls = null;
    for (var portAttempt = 0; ; portAttempt++)
    {
        var builder = portAttempt == 0 ? firstBuilder : WebApplication.CreateBuilder(hostOptions);
        var fixedEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        var urls = retryUrls ?? (string.IsNullOrWhiteSpace(builder.Configuration["urls"]) ? ListenPorts.DefaultUrls : builder.Configuration["urls"]!);
        if (!fixedEndpoints)
        {
            // Skip ports taken on loopback before starting: cheaper than a failed start, which also restarts aria2,
            // and it catches programs bound only to 127.0.0.1 that a wildcard bind would not collide with.
            var (free, skipped) = ListenPorts.SkipOccupied(urls, 99 - portAttempt);
            if (skipped > 0) Console.WriteLine("监听端口已被其他程序占用，改用：" + free);
            urls = free;
            portAttempt += skipped;
        }
        builder.WebHost.UseUrls(urls);
        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton(launchContext);
        builder.Services.AddSingleton(heldLock);
        if (macTray is not null) builder.Services.AddSingleton(macTray);
        builder.Services.AddSingleton<DesktopService>();
        builder.Services.AddSingleton<DesktopMenuService>();
        builder.Services.AddHostedService<WindowsTrayService>();
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 24 * 1024 * 1024);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton<StateStore>();
        builder.Services.AddSingleton<HttpGateway>();
        builder.Services.AddSingleton<MikanSites>();
        // First hosted service: the Mikan site check starts in the background before the other services need it.
        builder.Services.AddHostedService(p => p.GetRequiredService<MikanSites>());
        builder.Services.AddSingleton<AriaRpc>();
        builder.Services.AddSingleton<DownloadPaths>();
        builder.Services.AddSingleton<FeedService>();
        builder.Services.AddSingleton<AiService>();
        builder.Services.AddSingleton<MikanService>();
        builder.Services.AddSingleton<AnimeSearchService>();
        builder.Services.AddSingleton<SubscriptionService>();
        builder.Services.AddSingleton<SubscriptionDownloads>();
        builder.Services.AddSingleton<SubscriptionFileBrowser>();
        builder.Services.AddSingleton<SubscriptionFiles>();
        builder.Services.AddSingleton<BackupService>();
        builder.Services.AddHostedService<OssSyncWorker>();
        builder.Services.AddSingleton<FileService>();
        builder.Services.AddSingleton<LocalAriaService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<LocalAriaService>());
        builder.Services.AddSingleton<LocalDiagnostics>();
        builder.Services.AddSingleton<TrackerService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<TrackerService>());
        builder.Services.AddSingleton<LibraryStore>();
        builder.Services.AddSingleton<PlaybackStore>();
        builder.Services.AddSingleton<MediaLinks>();
        builder.Services.AddSingleton<PlaybackService>();
        builder.Services.AddSingleton<DandanPlayClient>();
        builder.Services.AddSingleton<OnlineDanmaku>();
        builder.Services.AddSingleton<FfmpegService>();
        builder.Services.AddSingleton<FfmpegDownloader>();
        builder.Services.AddSingleton<MediaAnalyzer>();
        builder.Services.AddSingleton<NfoWriter>();
        builder.Services.AddSingleton<HlsService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<HlsService>());
        builder.Services.AddSingleton<BangumiClient>();
        builder.Services.AddSingleton<TmdbClient>();
        builder.Services.AddSingleton<LibraryService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<LibraryService>());
        builder.Services.AddSingleton<BackgroundWorker>();
        builder.Services.AddHostedService(p => p.GetRequiredService<BackgroundWorker>());
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<UpdateService>());
        builder.Services.AddMemoryCache();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(paths.DataDirectory, "keys"))).SetApplicationName("Aelora");
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "aelora.session";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromDays(7);
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = c =>
            {
                var hash = c.HttpContext.RequestServices.GetRequiredService<StateStore>().Read().PasswordHash;
                if (string.IsNullOrEmpty(hash) || c.Principal?.FindFirst("version")?.Value != AuthEndpoints.Version(hash)) c.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
        builder.Services.AddSingleton<IAuthorizationHandler, AuthEndpoints.AccessHandler>();
        builder.Services.AddAuthorization(o => o.DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new AuthEndpoints.AccessRequirement()).Build());
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        await using var app = builder.Build();
        AuthEndpoints.Initialize(app.Services.GetRequiredService<StateStore>(), builder.Configuration);
        app.Use(async (context, next) =>
        {
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "same-origin";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' https: http: data:; media-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'";
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (context.Request.Method is not ("GET" or "HEAD" or "OPTIONS") && context.Request.Headers["X-Aelora"] != "1" && context.Request.Headers["X-Aria2Fast"] != "1")
                { context.Response.StatusCode = 403; await context.Response.WriteAsJsonAsync(new { error = "缺少请求验证头" }); return; }
            }
            try { await next(); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception ex)
            {
                app.Logger.LogWarning(ex, "请求失败 {Path}", context.Request.Path);
                if (context.Response.HasStarted) throw;
                context.Response.StatusCode = ex is ArgumentException or System.Text.Json.JsonException ? 400 : ex is FileNotFoundException ? 404 : 502;
                await context.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
        app.MapAuth();
        app.MapMedia();
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapDownloads();
        api.MapConfiguration();
        api.MapSubscriptions();
        api.MapAnime();
        api.MapFiles();
        api.MapLibrary();
        api.MapUpdates();
        app.Map("/api/{**path}", () => Results.NotFound(new { error = "接口不存在" }));
        app.MapFallbackToFile("index.html");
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
