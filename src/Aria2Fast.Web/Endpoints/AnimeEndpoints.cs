using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Aria2Fast.Web.Services;
namespace Aria2Fast.Web.Endpoints;

public static class AnimeEndpoints
{
    public static void MapAnime(this RouteGroupBuilder api)
    {
        api.MapGet("/anime/review-tasks", (AiService ai) => ai.ReviewTasks());
        api.MapGet("/anime", (int? year, string? season, bool? refresh, MikanService mikan, CancellationToken ct) => mikan.List(year, season, refresh ?? false, ct));
        api.MapGet("/anime/{id}", (string id, bool? generateAi, MikanService mikan, CancellationToken ct) => mikan.Detail(id, ct, generateAi ?? true));
        api.MapGet("/anime/{id}/badges", (string id, MikanService mikan, CancellationToken ct) => mikan.Badges(id, ct));
        // Posters come through this server, from the Mikan site in use and through the proxy. Their addresses never change, so browsers may keep them.
        api.MapGet("/anime/image", async (string? path, MikanService mikan, HttpContext context, CancellationToken ct) =>
        {
            var (data, type) = await mikan.Image(path, ct);
            context.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.File(data, type);
        });
        api.MapGet("/anime/{id}/poster", async (string id, int? w, MikanService mikan, HttpContext context, CancellationToken ct) =>
        {
            var (data, type) = await mikan.Poster(id, w, ct);
            context.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.File(data, type);
        });
        // Waits for a check in progress, so the settings page shows its result.
        api.MapGet("/mikan/sites", async (MikanSites sites, CancellationToken ct) => { await sites.Root(ct); return sites.Status(); });
        api.MapPost("/mikan/sites/check", async (MikanSites sites, CancellationToken ct) => { await sites.Recheck().WaitAsync(ct); return sites.Status(); });
        api.MapPost("/anime/{id}/review", async (string id, bool? refresh, MikanService mikan, AiService ai, CancellationToken ct) =>
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d{1,12}$")) throw new ArgumentException("番剧 ID 无效");
            if (refresh != true && ai.CachedReview(id) is { } cached) return cached;
            var detail = await mikan.Detail(id, ct, generateAi: false);
            return await ai.Review(id, detail.Name, detail.OriginalSummary + "\n" + detail.Tmdb?.Overview, ct, refresh ?? false);
        });
        api.MapPost("/anime/translate", async (TranslateRequest input, AiService ai, CancellationToken ct) => new { text = await ai.Translate(input.Text, ct) });

        // Resource search across built-in sites and Torznab indexers.
        api.MapGet("/anime/sources", (AnimeSearchService search) => search.Sources());
        api.MapGet("/anime/mikan/search", (string? q, bool? refresh, MikanService mikan, CancellationToken ct) => mikan.Search(q, refresh ?? false, ct));
        api.MapGet("/anime/search", (string? source, string? q, string? category, string? filter, bool? refresh, AnimeSearchService search, CancellationToken ct) =>
            search.Search(source, q, category, filter, refresh ?? false, ct));
        api.MapPost("/anime/torznab/test", (TorznabEndpoint endpoint, AnimeSearchService search, CancellationToken ct) => search.TestTorznab(endpoint, ct));
        api.MapPost("/anime/torznab", (TorznabEndpoint endpoint, StateStore store) =>
        {
            Validation.Torznab(endpoint);
            store.Update(s =>
            {
                var list = s.Settings.AnimeSources.Torznab;
                var index = list.FindIndex(e => e.Id == endpoint.Id);
                if (index >= 0) list[index] = endpoint;
                else list.Add(endpoint);
            });
            return endpoint;
        });
        api.MapDelete("/anime/torznab/{id}", (string id, StateStore store) =>
        {
            store.Update(s => s.Settings.AnimeSources.Torznab.RemoveAll(e => e.Id == id));
            return Results.Ok();
        });
    }
    public sealed record TranslateRequest(string Text);
}
