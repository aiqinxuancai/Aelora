using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Aelora.Endpoints;
using Aelora.Infrastructure;
using Aelora.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

namespace Aelora.Hosting;

public static class AeloraServices
{
    /// <summary>Everything the web host runs: the stores, the services and their background loops, authentication and rate limits.</summary>
    public static IServiceCollection AddAelora(this IServiceCollection services, AppPaths paths, DesktopLaunchContext launchContext,
        InstanceLock heldLock, MacTrayService? macTray)
    {
        services.AddSingleton(paths);
        services.AddSingleton(launchContext);
        services.AddSingleton(heldLock);
        if (macTray is not null) services.AddSingleton(macTray);
        services.AddSingleton<DesktopService>();
        services.AddSingleton<DesktopMenuService>();
        services.AddHostedService<WindowsTrayService>();
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        services.AddSingleton<StateStore>();
        services.AddSingleton<HttpGateway>();
        services.AddSingleton<MikanSites>();
        // First hosted service: the Mikan site check starts in the background before the other services need it.
        services.AddHostedService(p => p.GetRequiredService<MikanSites>());
        services.AddSingleton<AriaRpc>();
        services.AddSingleton<DownloadPaths>();
        services.AddSingleton<FeedService>();
        services.AddSingleton<AiCacheStore>();
        services.AddSingleton<AiService>();
        services.AddSingleton<MikanService>();
        services.AddSingleton<AnimeSearchService>();
        services.AddSingleton<SubscriptionService>();
        services.AddSingleton<SubscriptionDownloads>();
        services.AddSingleton<SubscriptionFileBrowser>();
        services.AddSingleton<SubscriptionFiles>();
        services.AddSingleton<BackupService>();
        services.AddHostedService<OssSyncWorker>();
        services.AddSingleton<FileService>();
        services.AddSingleton<LocalAriaService>();
        services.AddHostedService(p => p.GetRequiredService<LocalAriaService>());
        services.AddSingleton<LocalDiagnostics>();
        services.AddSingleton<TrackerService>();
        services.AddHostedService(p => p.GetRequiredService<TrackerService>());

        services.AddSingleton<LibraryStore>();
        services.AddSingleton<PlaybackStore>();
        services.AddSingleton<MediaLinks>();
        services.AddSingleton<PlaybackService>();
        services.AddSingleton<DandanPlayClient>();
        services.AddSingleton<OnlineDanmaku>();
        services.AddSingleton<FfmpegService>();
        services.AddSingleton<FfmpegDownloader>();
        services.AddSingleton<MediaAnalyzer>();
        services.AddSingleton<NfoWriter>();
        services.AddSingleton<HlsService>();
        services.AddHostedService(p => p.GetRequiredService<HlsService>());
        services.AddSingleton<BangumiClient>();
        services.AddSingleton<TmdbClient>();
        services.AddSingleton<LibraryArtwork>();
        services.AddSingleton<LibraryScraper>();
        services.AddSingleton<LibraryService>();
        services.AddHostedService(p => p.GetRequiredService<LibraryService>());

        services.AddSingleton<BackgroundWorker>();
        services.AddHostedService(p => p.GetRequiredService<BackgroundWorker>());
        services.AddSingleton<UpdateService>();
        services.AddHostedService(p => p.GetRequiredService<UpdateService>());
        services.AddMemoryCache();

        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(paths.DataDirectory, "keys"))).SetApplicationName("Aelora");
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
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
                var hash = c.HttpContext.RequestServices.GetRequiredService<StateStore>().Query(s => s.PasswordHash);
                if (string.IsNullOrEmpty(hash) || c.Principal?.FindFirst("version")?.Value != AuthEndpoints.Version(hash)) c.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
        services.AddSingleton<IAuthorizationHandler, AuthEndpoints.AccessHandler>();
        services.AddAuthorization(o => o.DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new AuthEndpoints.AccessRequirement()).Build());
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }
}
