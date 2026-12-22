using Aelora.Endpoints;

namespace Aelora.Hosting;

public static class AeloraPipeline
{
    private const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' https: http: data:; media-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'";

    /// <summary>Security headers and API guards, static files, authentication and every endpoint, with the SPA as fallback.</summary>
    public static void UseAelora(this WebApplication app)
    {
        app.Use((context, next) => Guard(context, next, app.Logger));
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
    }

    /// <summary>
    /// Adds the security headers. API calls that change state must carry the X-Aelora header (a form on another site cannot
    /// set it), and failures become JSON errors the page can show.
    /// </summary>
    private static async Task Guard(HttpContext context, RequestDelegate next, ILogger logger)
    {
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "same-origin";
        context.Response.Headers["Content-Security-Policy"] = ContentSecurityPolicy;
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Method is not ("GET" or "HEAD" or "OPTIONS") && context.Request.Headers["X-Aelora"] != "1" && context.Request.Headers["X-Aria2Fast"] != "1")
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "缺少请求验证头" });
                return;
            }
        }
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "请求失败 {Path}", context.Request.Path);
            if (context.Response.HasStarted) throw;
            context.Response.StatusCode = ex is ArgumentException or System.Text.Json.JsonException ? 400 : ex is FileNotFoundException ? 404 : 502;
            await context.Response.WriteAsJsonAsync(new { error = ex.Message });
        }
    }
}
