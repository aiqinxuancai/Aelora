using System.Text.Json;
using System.Text.Json.Nodes;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Aria2Fast.Web.Services;

namespace Aria2Fast.Web.Endpoints;

public static class SubscriptionEndpoints
{
    public static void MapSubscriptions(this RouteGroupBuilder api)
    {
        api.MapGet("/subscriptions", (StateStore store, LibraryStore library) =>
        {
            // Posters to try in order: the Mikan bangumi's, then the media library's for works it matched from this subscription.
            var libraryPosters = library.Read().Series.Where(s => s.SubscriptionId != null && s.Metadata is { PosterFile.Length: > 0 })
                .GroupBy(s => s.SubscriptionId!).ToDictionary(g => g.Key, g => LibraryService.PosterUrl(g.First()));
            return store.Read().Subscriptions.Select(s =>
            {
                var item = JsonSerializer.SerializeToNode(s, StateStore.Json)!.AsObject();
                item["posters"] = new JsonArray(new[] { s.MikanId == null ? null : $"/api/anime/{s.MikanId}/poster", libraryPosters.GetValueOrDefault(s.Id) }
                    .OfType<string>().Select(x => (JsonNode)x).ToArray());
                return item;
            });
        });
        api.MapPost("/subscriptions", async (Subscription input, StateStore store, FeedService feeds, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Name))
            {
                Validation.HttpUrl(input.Url);
                FeedPreview? feed = null;
                try { feed = await feeds.Fetch(input.Url, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
                input.Name = SubscriptionService.SuggestName(input.Url, feed);
            }
            Validation.Subscription(input, store.Read());
            store.Update(s =>
            {
                var previous = s.Subscriptions.FirstOrDefault(x => x.Id == input.Id);
                if (previous != null)
                {
                    input.History = previous.History; input.Initialized = previous.Initialized; input.LastChecked = previous.LastChecked;
                    // The media library fills these in; a form opened earlier must not erase them, and they no longer apply once the Mikan work changes.
                    var sameWork = previous.MikanId == input.MikanId;
                    input.BgmId = sameWork ? input.BgmId ?? previous.BgmId : input.BgmId == previous.BgmId ? null : input.BgmId;
                    input.TmdbId = sameWork ? input.TmdbId ?? previous.TmdbId : input.TmdbId == previous.TmdbId ? null : input.TmdbId;
                }
                if (s.Subscriptions.Any(x => x.Id != input.Id && x.Url == input.Url && x.NodeId == input.NodeId)) throw new ArgumentException("此节点已订阅该地址");
                s.Subscriptions.RemoveAll(x => x.Id == input.Id); s.Subscriptions.Add(input);
            });
            return input;
        });
        api.MapGet("/subscriptions/{id}/files", (string id, SubscriptionFiles files, CancellationToken ct) => files.List(id, ct));
        api.MapGet("/subscriptions/{id}/files/browse", (string id, string? directory, SubscriptionFileBrowser files, CancellationToken ct) => files.Browse(id, directory, ct));
        api.MapDelete("/subscriptions/{id}", (string id, bool? deleteFiles, SubscriptionFiles files, CancellationToken ct) =>
            files.Delete(id, deleteFiles ?? false, null, [], ct));
        api.MapPost("/subscriptions/{id}/delete", (string id, SelectedFiles input, SubscriptionFiles files, CancellationToken ct) =>
        {
            if (input.Files is not { Length: > 0 }) throw new ArgumentException("请选择要删除的文件");
            return files.Delete(id, input.DeleteFiles, input.Root, input.Files, ct);
        });
        api.MapPost("/subscriptions/check", (CheckRequest input, SubscriptionService service, CancellationToken ct) => service.Check(input.Id, ct));
        api.MapPost("/subscriptions/{id}/redownload", (string id, SubscriptionService service, CancellationToken ct) => service.Check(id, ct, redownload: true));
        api.MapPost("/subscriptions/autofill", async (AutofillRequest input, FeedService feeds, AiService ai, CancellationToken ct) =>
        {
            Validation.HttpUrl(input.Url);
            var profile = ai.Profile();
            if (profile is null || string.IsNullOrWhiteSpace(profile.ApiKey) || string.IsNullOrWhiteSpace(profile.ModelName) || string.IsNullOrWhiteSpace(profile.BaseUrl))
                throw new ArgumentException("请先在设置中配置并启用 AI 模型");
            Validation.HttpUrl(profile.BaseUrl);
            var feed = await feeds.Fetch(input.Url, ct);
            return await SubscriptionAutofill.Suggest(feed,
                (prompt, instruction, token) => ai.SendProfile(profile, prompt, instruction, token), ct);
        });
        api.MapPost("/subscriptions/preview", async (PreviewRequest input, FeedService feeds, DownloadPaths paths, CancellationToken ct) =>
        {
            var feed = await feeds.Fetch(input.Url, ct);
            var suggestedName = SubscriptionService.SuggestName(input.Url, feed);
            string? suggestedNamePath = null;
            if (string.IsNullOrWhiteSpace(input.NamePath))
                try { suggestedNamePath = Validation.Segment(suggestedName); }
                catch (ArgumentException) { }
            object? directory = null;
            if (input.NodeId != null)
            {
                if (input.Season is < 0 or > 999) throw new ArgumentException("季度应在 0 到 999 之间");
                var root = string.IsNullOrWhiteSpace(input.Directory) ? await paths.Default(input.NodeId, ct) : input.Directory;
                if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("无法获取节点默认下载目录，请手动填写下载目录");
                var aiName = input.AutoDir ? "{AI 识别的作品名}" : null;
                directory = new
                {
                    current = DownloadPaths.Compose(root, input.NamePath ?? "", input.Season, aiName),
                    suggested = suggestedNamePath == null ? null : DownloadPaths.Compose(root, suggestedNamePath, input.Season, aiName)
                };
            }
            return new { feed.Title, suggestedName, suggestedNamePath, directory, items = feed.Items.Select(x => new { item = x, matches = Validation.Matches(x.Title, input.Filter ?? "", input.IsFilterRegex)
                && (string.IsNullOrWhiteSpace(input.ExcludeFilter) || !Validation.Matches(x.Title, input.ExcludeFilter, input.IsExcludeFilterRegex ?? input.IsFilterRegex)) }) };
        });
    }
    public sealed record CheckRequest(string? Id);
    public sealed record AutofillRequest(string Url);
    public sealed record SelectedFiles(string? Root, LocalSubscriptionFile[]? Files, bool DeleteFiles = false);
    public sealed record PreviewRequest(string Url, string? Filter, bool IsFilterRegex, string? ExcludeFilter = null, bool? IsExcludeFilterRegex = null,
        string? NodeId = null, string? Directory = null, string? NamePath = null, int Season = 0, bool AutoDir = false);
}
