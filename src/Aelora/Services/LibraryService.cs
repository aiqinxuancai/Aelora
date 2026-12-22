using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>
/// Keeps the media library in step with the local download directory: scans on start, on a timer and after local downloads
/// finish, then has the scraper fetch metadata for new works. Also corrects episode numbers and builds the library pages.
/// </summary>
public sealed class LibraryService(StateStore store, LibraryStore library, PlaybackStore playback, LibraryScraper scraper, LibraryArtwork artwork,
    AiService ai, NfoWriter nfo, ILogger<LibraryService> logger) : BackgroundService
{
    private const int RecognizeLimit = 200;
    private const string RecognizeInstruction = "你会收到一部动画（某一季）的文件列表，判断每个视频文件是第几集。episode 为本季内的集数（数字，可带小数如 12.5），无法判断时为 null；kind 为 episode（正片）、special（SP、OVA、OAD、特别篇）或 extra（OP、ED、PV、CM、菜单等花絮）。只返回 JSON 数组，不要其他内容：[{\"file\":\"原样的文件名\",\"episode\":5,\"kind\":\"episode\"}]";
    private readonly SemaphoreSlim scanGate = new(1);
    private readonly SemaphoreSlim wake = new(0);
    private readonly ConcurrentDictionary<string, byte> completed = new();

    public bool Scanning { get; private set; }

    public void RequestScan() { if (wake.CurrentCount == 0) wake.Release(); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (store.Query(s => s.Settings.Library.Enabled)) { await Scan(stoppingToken); await scraper.ScrapeDue(stoppingToken); await scraper.AutomaticAiScrape(stoppingToken); await artwork.UpgradePosters(stoppingToken); await nfo.Sync(stoppingToken); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "媒体库更新失败"); }
            try
            {
                var interval = TimeSpan.FromMinutes(Math.Clamp(store.Query(s => s.Settings.Library.ScanIntervalMinutes), 5, 1440));
                // Batch torrents finish many files together; wait briefly so they are indexed in one scan.
                if (await wake.WaitAsync(interval, stoppingToken)) await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                while (wake.Wait(0)) { }
            }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<LibraryStatusView> Scan(CancellationToken ct)
    {
        if (!store.Query(s => s.Settings.Library.Enabled)) throw new ArgumentException("媒体库已关闭，请先在设置中启用");
        LibraryState next;
        await scanGate.WaitAsync(ct);
        Scanning = true;
        try
        {
            var state = store.Read();
            var root = Path.GetFullPath(state.Settings.DownloadDirectory);
            var claims = Claims(state, root);
            var subscriptions = state.Subscriptions.Where(s => s.NodeId == "local").ToDictionary(s => s.Id);
            var folders = LibraryFolders.Resolve(state.Settings.Library, root);
            var (files, truncated, missing) = await Task.Run(() =>
            {
                var all = new List<LibraryScanner.ScannedFile>();
                var cut = false;
                var absent = new List<LibraryFolders.Folder>();
                foreach (var folder in folders)
                {
                    if (!HasEntries(folder.FullPath)) { absent.Add(folder); continue; }
                    all.AddRange(LibraryScanner.Walk(folder.FullPath, folder.Prefix, folder.Id, LibraryFolders.Nested(folder, folders), LibraryScanner.FileLimit - all.Count, out var stopped));
                    if (cut |= stopped) break;
                }
                return (all, cut, absent);
            }, ct);
            var now = DateTimeOffset.UtcNow;
            // A missing disk or an unmounted NAS share (an empty mount point) would otherwise drop that folder's works and lose
            // manual matches, corrections and playback history; folders that never had videos (e.g. an unused movies folder) are quiet.
            var rootFolder = folders.FirstOrDefault(f => f.Prefix.Length == 0)?.Id;
            var keep = library.Query(l => missing.Where(f => l.Series.Any(s => (s.FolderId.Length > 0 ? s.FolderId : rootFolder) == f.Id)).ToList());
            var ids = folders.ToDictionary(f => f.Id);
            // Merge under the store lock so metadata fetched during the walk is not overwritten.
            next = library.Replace(current =>
            {
                var built = LibraryScanner.Build(files, claims, subscriptions, current, now, truncated, ids, keep.Select(f => f.Id).ToHashSet());
                if (keep.Count > 0) built.LastScanWarning = "媒体目录不存在、无法访问或为空，保留了上次扫描的结果：" + string.Join("、", keep.Select(f => f.FullPath));
                return built;
            });
            artwork.RemoveStale(next);
            RemoveStaleMedia(next);
            PruneProgress(next);
        }
        finally { Scanning = false; scanGate.Release(); }
        return Status(next);
    }

    private static bool HasEntries(string root)
    {
        try { return Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Forgets positions of videos that are gone, once a month old: a missing disk may come back.</summary>
    private void PruneProgress(LibraryState state)
    {
        var ids = state.Episodes.Select(e => e.Id).ToHashSet();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        bool Stale(KeyValuePair<string, PlaybackProgress> x) => !ids.Contains(x.Key) && x.Value.UpdatedAt < cutoff;
        if (playback.Query(p => p.Episodes.Any(Stale)))
            playback.Update(p => { foreach (var key in p.Episodes.Where(Stale).Select(x => x.Key).ToList()) p.Episodes.Remove(key); });
    }

    /// <summary>
    /// Work folders of local subscriptions, relative to the root. A folder shared by several subscriptions
    /// without a work name (e.g. a manual "Anime" folder) holds many works, so it is not claimed.
    /// </summary>
    public static List<LibraryScanner.Claim> Claims(AppState state, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var claims = new List<LibraryScanner.Claim>();
        foreach (var subscription in state.Subscriptions.Where(s => s.NodeId == "local"))
        {
            try
            {
                var parent = string.IsNullOrWhiteSpace(subscription.Directory) ? root : subscription.Directory;
                var relative = Path.GetRelativePath(root, Path.GetFullPath(DownloadPaths.Compose(parent, subscription.NamePath, 0))).Replace('\\', '/').TrimEnd('/');
                if (relative is "." or "" or ".." || relative.StartsWith("../") || Path.IsPathRooted(relative)) continue;
                claims.Add(new(relative, subscription));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { }
        }
        return claims.Where(c => !string.IsNullOrWhiteSpace(c.Subscription.NamePath) || claims.Count(o => string.Equals(o.Directory, c.Directory, comparison)) == 1).ToList();
    }

    /// <summary>A local download finished: remember which subscription produced its videos, then rescan.</summary>
    public void Completed(string gid, JsonNode task)
    {
        if (!completed.TryAdd(gid, 0)) return;
        if (completed.Count > 10000) completed.Clear();
        try
        {
            var state = store.Read();
            if (!state.Settings.Library.Enabled) return;
            RecordOrigins(state, gid, task);
            RequestScan();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogDebug(ex, "媒体库来源记录失败 {Gid}", gid); }
    }

    private void RecordOrigins(AppState state, string gid, JsonNode task)
    {
        // Magnets and .torrent links finish as a follow-up task; the subscription history holds the parent GID.
        var parent = task["following"]?.ToString();
        var subscription = state.Subscriptions.FirstOrDefault(s => s.NodeId == "local" && s.History.Any(h => h.Gid != null && (h.Gid == gid || h.Gid == parent)));
        if (subscription == null) return;
        var paths = VideoPaths(state, task);
        if (paths.Count == 0) return;
        var now = DateTimeOffset.UtcNow;
        library.Update(l => { foreach (var path in paths) l.Origins[path] = new(subscription.Id, gid, now); });
    }

    /// <summary>Selected video files of an aria2 task, relative to the download root.</summary>
    private static List<string> VideoPaths(AppState state, JsonNode task)
    {
        var root = Path.GetFullPath(state.Settings.DownloadDirectory);
        return (task["files"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(f => f["selected"]?.ToString() != "false").Select(f => f["path"]?.ToString() ?? "")
            .Where(p => p.Length > 0 && ReleaseNames.IsVideo(p))
            .Select(p => Path.GetRelativePath(root, Path.GetFullPath(p)).Replace('\\', '/'))
            .Where(p => p != ".." && !p.StartsWith("../") && !Path.IsPathRooted(p)).ToList();
    }

    /// <summary>
    /// Player address of a finished local download's first video, for notifications. Episode IDs come from the path,
    /// so the link is known before the scan that indexes the file. Null without a public address.
    /// </summary>
    public string? PlayLink(JsonNode task)
    {
        var state = store.Read();
        var site = state.Settings.PublicUrl.Trim().TrimEnd('/');
        if (site.Length == 0 || !state.Settings.Library.Enabled) return null;
        var path = VideoPaths(state, task).Order(StringComparer.Ordinal).FirstOrDefault();
        return path == null ? null : site + "/#play/" + LibraryScanner.Hash(path);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await scraper.Stop();
        await base.StopAsync(cancellationToken);
    }

    /// <summary>Sets a Bangumi subject (or, without one, a TMDB TV ID) by hand; both null returns to automatic matching.</summary>
    public async Task<LibraryDetailView> Match(string id, int? bgmId, int? tmdbId, CancellationToken ct)
    {
        await scraper.Match(id, bgmId, tmdbId, ct);
        return Detail(id);
    }

    public async Task<LibraryDetailView> Refresh(string id, CancellationToken ct)
    {
        await scraper.Scrape(id, ct);
        return Detail(id);
    }

    /// <summary>Corrects one video's episode number and kind; kept across scans until reset.</summary>
    public LibraryDetailView SetNumber(string episodeId, double? number, LibraryEpisodeKind kind)
    {
        if (number is { } n && (!double.IsFinite(n) || n < 0 || n > 9999)) throw new ArgumentException("集数应在 0 至 9999 之间");
        if (!Enum.IsDefined(kind)) throw new ArgumentException("视频类型无效");
        string? seriesId = null;
        library.Update(l =>
        {
            var episode = l.Episodes.FirstOrDefault(e => e.Id == episodeId) ?? throw new FileNotFoundException("视频不存在或已被移除");
            l.Overrides[episode.Path] = new(number, kind, "manual");
            episode.Number = number; episode.Kind = kind; episode.NumberSource = "manual";
            seriesId = episode.SeriesId;
        });
        return Detail(seriesId!);
    }

    /// <summary>Drops manual and AI corrections for one video (or a whole work) and reads the numbers from the file names again.</summary>
    public async Task<LibraryDetailView> ResetNumbers(string? seriesId, string? episodeId, CancellationToken ct)
    {
        library.Update(l =>
        {
            var episodes = l.Episodes.Where(e => e.Id == episodeId || (episodeId == null && e.SeriesId == seriesId)).ToList();
            if (episodes.Count == 0) throw new FileNotFoundException("视频不存在或已被移除");
            seriesId = episodes[0].SeriesId;
            foreach (var episode in episodes) l.Overrides.Remove(episode.Path);
        });
        await Scan(ct);
        return Detail(seriesId!);
    }

    /// <summary>
    /// Asks the selected AI model for the episode numbers the file names did not reveal. Run by hand per work:
    /// a first scan of a large collection would otherwise send a flood of requests.
    /// </summary>
    public async Task<RecognizeResultView> Recognize(string seriesId, CancellationToken ct)
    {
        var state = library.Read();
        var series = state.Series.FirstOrDefault(s => s.Id == seriesId) ?? throw new FileNotFoundException("作品不存在或已被移除");
        var targets = state.Episodes.Where(e => e.SeriesId == seriesId && e.Number == null && e.Kind == LibraryEpisodeKind.Episode && e.NumberSource != "manual")
            .Take(RecognizeLimit).ToDictionary(e => series.Directory.Length > 0 ? e.Path[(series.Directory.Length + 1)..] : e.Path);
        if (targets.Count == 0) throw new ArgumentException("这部作品的视频都已识别出集数");
        var prompt = JsonSerializer.Serialize(new { work = LibraryViews.DisplayTitle(series), season = series.Season, totalEpisodes = series.Metadata?.TotalEpisodes, files = targets.Keys }, StateStore.Json);
        var answer = await ai.Send(prompt, RecognizeInstruction, ct);
        List<RecognizedEpisode> results;
        try { results = JsonSerializer.Deserialize<List<RecognizedEpisode>>(AiService.CleanJson(answer), StateStore.Json) ?? []; }
        catch (JsonException) { throw new InvalidDataException("AI 返回的内容无法解析，请重试，或手动修改集数"); }
        var found = new Dictionary<string, LibraryEpisodeOverride>();
        foreach (var result in results)
        {
            if (result.File == null || !targets.TryGetValue(result.File, out var episode)) continue;
            var kind = result.Kind?.ToLowerInvariant() switch { "special" => LibraryEpisodeKind.Special, "extra" => LibraryEpisodeKind.Extra, _ => LibraryEpisodeKind.Episode };
            var number = result.Episode is { } n && double.IsFinite(n) && n is >= 0 and <= 9999 ? n : (double?)null;
            if (number != null || kind != LibraryEpisodeKind.Episode) found[episode.Path] = new(number, kind, "ai");
        }
        library.Update(l =>
        {
            foreach (var episode in l.Episodes.Where(e => found.ContainsKey(e.Path) && e.NumberSource != "manual"))
            {
                var value = found[episode.Path];
                l.Overrides[episode.Path] = value;
                episode.Number = value.Number; episode.Kind = value.Kind; episode.NumberSource = "ai";
            }
        });
        return new(found.Count, targets.Count, Detail(seriesId));
    }

    private sealed record RecognizedEpisode(string? File, double? Episode, string? Kind);

    public LibraryStatusView Status() => Status(library.Read());

    private LibraryStatusView Status(LibraryState state)
    {
        var settings = store.Query(s => s.Settings.Library);
        int Count(LibraryMetadataStatus status) => state.Series.Count(s => s.Status == status);
        return new(settings.Enabled, settings.FetchMetadata, Scanning, state.LastScan, state.LastScanWarning, state.Series.Count, state.Episodes.Count,
            Count(LibraryMetadataStatus.Matched), Count(LibraryMetadataStatus.Pending), Count(LibraryMetadataStatus.Unmatched), Count(LibraryMetadataStatus.Failed));
    }

    /// <summary>The poster wall: every work, plus the "continue watching" row ordered by when each work was last played.</summary>
    public LibraryOverviewView Overview()
    {
        var state = library.Read();
        var progress = playback.Read().Episodes;
        var episodes = state.Episodes.ToLookup(e => e.SeriesId);
        var works = state.Series.Select(s => (Series: s, Episodes: LibraryViews.Ordered(episodes[s.Id]).ToList())).ToList();
        var continuing = works
            .Select(x => (x.Series, x.Episodes, Played: x.Episodes.Select(e => progress.GetValueOrDefault(e.Id)?.UpdatedAt).Max()))
            .Where(x => x.Played != null).OrderByDescending(x => x.Played)
            .Select(x => (x.Series, x.Played, Next: LibraryViews.Resume(x.Episodes, progress))).Where(x => x.Next != null).Take(12)
            .Select(x => new ContinueWatchingView(x.Series.Id, LibraryViews.DisplayTitle(x.Series), LibraryViews.PosterUrl(x.Series), x.Played,
                LibraryViews.EpisodeItem(x.Next!, x.Series.Metadata, progress)));
        return new(Status(state), continuing, works.Select(x => LibraryViews.Summary(x.Series, x.Episodes, progress)), scraper.RunningAiScrapes());
    }

    public LibraryDetailView Detail(string id)
    {
        var state = library.Read();
        var series = state.Series.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("作品不存在或已被移除");
        var episodes = LibraryViews.Ordered(state.Episodes.Where(e => e.SeriesId == id)).ToList();
        var progress = playback.Query(p => episodes.Where(e => p.Episodes.ContainsKey(e.Id)).ToDictionary(e => e.Id, e => p.Episodes[e.Id]));
        var meta = series.Metadata;
        var next = LibraryViews.Resume(episodes, progress);
        return new(LibraryViews.Summary(series, episodes, progress), meta == null ? null : LibraryViews.Metadata(meta),
            next == null ? null : LibraryViews.EpisodeItem(next, meta, progress), scraper.AiConfigured(), scraper.AiStatus(id),
            episodes.Select(e => LibraryViews.EpisodeItem(e, meta, progress)));
    }

    /// <summary>ffprobe results, keyframes and extracted subtitles of videos that are gone.</summary>
    private void RemoveStaleMedia(LibraryState state)
    {
        if (!Directory.Exists(library.MediaDirectory)) return;
        var ids = state.Episodes.Select(e => e.Id).ToHashSet();
        foreach (var folder in Directory.EnumerateDirectories(library.MediaDirectory))
            if (!ids.Contains(Path.GetFileName(folder))) try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
