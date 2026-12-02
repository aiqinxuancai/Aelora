using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Aria2Fast.Web.Endpoints;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

string? retryUrls = null;
for (var portAttempt = 0; ; portAttempt++)
{
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null
});
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://0.0.0.0:8080");
if (retryUrls is not null) builder.WebHost.UseUrls(retryUrls);
builder.Services.AddSingleton<DesktopService>();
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
builder.Services.AddMemoryCache();
var data = Path.GetFullPath(builder.Configuration["ARIA2FAST_DATA_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "data"));
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data, "keys"))).SetApplicationName("Aria2Fast.Web");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "aria2fast.session";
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
        if (context.Request.Method is not ("GET" or "HEAD" or "OPTIONS") && context.Request.Headers["X-Aria2Fast"] != "1")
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
app.Map("/api/{**path}", () => Results.NotFound(new { error = "接口不存在" }));
app.MapFallbackToFile("index.html");
app.Lifetime.ApplicationStarted.Register(() => app.Services.GetRequiredService<DesktopService>().Started(app.Urls));
try
{
    await app.RunAsync();
    break;
}
catch (Exception error) when (ListenPorts.InUse(error) && portAttempt < 99 && !builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
{
    retryUrls = ListenPorts.Next(builder.Configuration["urls"] ?? "http://0.0.0.0:8080");
    Console.WriteLine("监听端口被占用，重试：" + retryUrls);
}
}

public partial class Program;
