using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace Aria2Fast.Web.Services;

public sealed class SubscriptionService(StateStore store, FeedService feeds, AriaRpc rpc, AiService ai, DownloadPaths paths)
{
    private readonly SemaphoreSlim gate = new(1);
    public bool Checking { get; private set; }

    public async Task<SubscriptionCheckResult> Check(string? id = null, CancellationToken ct = default, bool redownload = false)
    {
        if (redownload && string.IsNullOrWhiteSpace(id)) throw new ArgumentException("请选择要重新下载的订阅");
        await gate.WaitAsync(ct);
        Checking = true;
        var submitted = 0;
        var skippedCount = 0;
        var duplicates = 0;
        var errors = new List<string>();
        try
        {
            var snapshot = store.Read();
            var existingDownloads = new SubscriptionDuplicates(store, rpc, snapshot);
            if (redownload && !snapshot.Subscriptions.Any(s => s.Id == id)) throw new ArgumentException("订阅不存在");
            foreach (var subscription in snapshot.Subscriptions.Where(s => (s.Enabled || redownload) && (id == null || s.Id == id)))
            {
                try
                {
                    var feed = await feeds.Fetch(subscription.Url, ct);
                    var historyKeys = subscription.History.Select(h => h.Key).ToHashSet();
                    var historyUrls = subscription.History.Select(h => h.Url).ToHashSet();
                    var seenUrls = new HashSet<string>();
                    foreach (var item in feed.Items.AsEnumerable().Reverse())
                    {
                        if (!redownload && (historyKeys.Contains(item.Key) || historyUrls.Contains(item.Url))) continue;
                        if (!store.Read().Subscriptions.Any(x => x.Id == subscription.Id && (x.Enabled || redownload))) break;
                        if (!Validation.Matches(item.Title, subscription.Filter, subscription.IsFilterRegex)) continue;
                        if (!string.IsNullOrWhiteSpace(subscription.ExcludeFilter) && Validation.Matches(item.Title, subscription.ExcludeFilter, subscription.IsExcludeFilterRegex ?? subscription.IsFilterRegex)) continue;
                        if (!seenUrls.Add(item.Url)) { duplicates++; continue; }
                        var skipped = !redownload && !subscription.Initialized && subscription.SkipExisting;
                        string? gid = null;
                        string? directory = null;
                        string? hash = null;
                        if (!skipped)
                        {
                            var root = string.IsNullOrWhiteSpace(subscription.Directory) ? await paths.Default(subscription.NodeId, ct) : subscription.Directory;
                            var aiName = subscription.AutoDir ? await ai.Send(item.Title, "从文件标题中提取作品名称。只输出名称，不含季度、集数、字幕组、说明或标点包裹。", ct) : null;
                            directory = DownloadPaths.Compose(root, subscription.NamePath, subscription.Season, aiName);
                            var torrent = await rpc.Prefetch(item.Url, item.HasTorrentType, ct);
                            hash = torrent?.InfoHash ?? TorrentDownloadService.MagnetInfoHash(item.Url)
                                ?? TorrentDownloadService.NormalizeInfoHash(item.InfoHash);
                            if (!redownload) await existingDownloads.LoadNode(subscription.NodeId, ct);
                            if (existingDownloads.Contains(subscription.NodeId, directory, item.Url, hash)) { duplicates++; continue; }
                            gid = await rpc.SubmitSubscription(item.Url, directory, subscription.NodeId, torrent, ct);
                            existingDownloads.Add(subscription.NodeId, directory, item.Url, hash);
                            submitted++;
                        }
                        else skippedCount++;
                        var record = new SubscriptionEntry(item.Key, item.Title, item.Url, gid, DateTimeOffset.UtcNow, skipped);
                        store.Update(s =>
                        {
                            if (gid != null) AriaRpc.Track(s, subscription.NodeId, gid, item.Url, directory, hash);
                            s.Subscriptions.FirstOrDefault(x => x.Id == subscription.Id)?.History.Add(record);
                        });
                    }
                    store.Update(s =>
                    {
                        var current = s.Subscriptions.FirstOrDefault(x => x.Id == subscription.Id);
                        if (current == null) return;
                        current.Initialized = true;
                        current.LastChecked = DateTimeOffset.UtcNow;
                        current.LastError = null;
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    store.Update(s =>
                    {
                        var current = s.Subscriptions.FirstOrDefault(x => x.Id == subscription.Id);
                        if (current != null) { current.LastError = ex.Message; current.LastChecked = DateTimeOffset.UtcNow; }
                    });
                    store.Log($"订阅 {subscription.Name}：{ex.Message}", "error");
                    errors.Add(subscription.Name + "：" + ex.Message);
                }
            }
            return new(submitted, skippedCount, errors) { Duplicates = duplicates };
        }
        finally { Checking = false; gate.Release(); }
    }

    /// <summary>
    /// A name for a subscription saved without one: the work (and subtitle group) for Mikan feeds, the keyword and site
    /// for search feeds, otherwise the feed title or the site. <paramref name="feed"/> is null when the feed could not be read.
    /// </summary>
    public static string SuggestName(string url, FeedPreview? feed)
    {
        var uri = new Uri(url);
        var site = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        var title = Regex.Replace(feed?.Title ?? "", @"\s+", " ").Trim();
        var query = QueryHelpers.ParseQuery(uri.Query);
        // "Mikan Project - 作品名", or "Mikan Project - 搜索结果:关键词" for a search.
        if (Regex.Match(title, @"^Mikan Project\s*-\s*(?:(?<search>搜索结果)[:：]\s*)?(?<name>.+)$") is { Success: true } mikan)
        {
            var name = mikan.Groups["name"].Value.Trim();
            if (mikan.Groups["search"].Success) return Limit(name + " · Mikan");
            // A subtitle group's feed: its releases start with the group, e.g. "[ANi] ..." or "【喵萌奶茶屋】...".
            if (query.ContainsKey("subgroupid") && feed!.Items.FirstOrDefault() is { } first
                && Regex.Match(first.Title, @"^\s*[\[【](?<group>[^\]】]{1,40})[\]】]") is { Success: true } group)
                name += " · " + group.Groups["group"].Value.Trim();
            return Limit(name);
        }
        foreach (var key in new[] { "searchstr", "term", "keyword", "q", "query", "search", "kw" })
            if (query.TryGetValue(key, out var keyword) && keyword.ToString().Trim() is { Length: > 0 } text) return Limit(text + " · " + site);
        return Limit(title.Length > 0 ? title : site);
        static string Limit(string value) => value.Length <= 80 ? value : value[..80].TrimEnd();
    }
}

public sealed record SubscriptionCheckResult(int Submitted, int Skipped, List<string> Errors)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Duplicates { get; init; }
}
