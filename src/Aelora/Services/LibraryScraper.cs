using System.Collections.Concurrent;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>
/// Finds metadata for the works in the library: from a subscription or manual ID, the Mikan page, a Bangumi search or TMDB,
/// and, for works those cannot place, by asking the AI agent.
/// </summary>
public sealed class LibraryScraper(StateStore store, LibraryStore library, HttpGateway http, MikanService mikan, BangumiClient bangumi, TmdbClient tmdb,
    AiService ai, NfoWriter nfo, LibraryArtwork artwork, ILogger<LibraryScraper> logger)
{
    private const int AutomaticAiPerRound = 3;
    private readonly SemaphoreSlim scrapeGate = new(1);
    // AI scraping runs one work at a time, in the background; the latest status per work is kept for the detail page.
    private readonly SemaphoreSlim aiGate = new(1);
    private readonly ConcurrentDictionary<string, AiScrapeStatus> aiScrapes = new();
    private readonly CancellationTokenSource stopping = new();

    public sealed record AiScrapeStatus(string State, string Message, DateTimeOffset UpdatedAt);

    public AiScrapeStatus? AiStatus(string id) => aiScrapes.GetValueOrDefault(id);
    public IEnumerable<string> RunningAiScrapes() => aiScrapes.Where(x => x.Value.State == "running").Select(x => x.Key);
    public bool AiConfigured() => store.Query(s => s.Settings.AiProfiles).Any(p => !string.IsNullOrWhiteSpace(p.ApiKey));

    /// <summary>Stops AI scraping started by hand, which runs beyond the request that started it.</summary>
    public Task Stop() => stopping.CancelAsync();

    /// <summary>Works never looked up, and failed or unmatched ones whose retry time has come.</summary>
    public async Task ScrapeDue(CancellationToken ct)
    {
        if (!store.Query(s => s.Settings.Library.FetchMetadata)) return;
        var now = DateTimeOffset.UtcNow;
        var due = library.Read().Series
            .Where(s => s.Status == LibraryMetadataStatus.Pending || (s.Status is LibraryMetadataStatus.Failed or LibraryMetadataStatus.Unmatched && s.NextAttempt <= now))
            .Select(s => s.Id).ToList();
        foreach (var id in due)
        {
            if (!store.Query(s => s.Settings.Library.FetchMetadata)) return;
            try { await Scrape(id, ct); }
            catch (FileNotFoundException) { } // Removed by a rescan meanwhile.
            await Task.Delay(TimeSpan.FromSeconds(1), ct); // Keep request rates to the public APIs modest.
        }
    }

    /// <summary>Identity order: manual or subscription ID, then the bgm.tv link on the Mikan page, then a Bangumi search, then TMDB.</summary>
    public async Task Scrape(string id, CancellationToken ct, LibraryMatchSource? identity = null)
    {
        await scrapeGate.WaitAsync(ct);
        try
        {
            var series = library.Read().Series.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("作品不存在或已被移除");
            LibraryMatchSource? source = identity ?? (series.ManualMatch ? LibraryMatchSource.Manual : series.BgmId != null || series.TmdbId != null ? LibraryMatchSource.Subscription : null);
            LibraryMetadata? metadata = null;
            string? error = null;
            try
            {
                var bgmId = series.BgmId;
                var known = bgmId != null || series.TmdbId != null;
                var terms = ReleaseNames.SearchTerms(series.Title);
                var types = BangumiClient.Types(series.Category);
                if (bgmId is int fixedSubject) metadata = await bangumi.Subject(fixedSubject, ct);
                else if (series.TmdbId is int fixedTmdb) metadata = series.Category == LibraryCategory.Movie ? await tmdb.Movie(fixedTmdb, ct) : await tmdb.Tv(fixedTmdb, ct, series.Season);
                else if (series.Category == LibraryCategory.Anime)
                {
                    // Anime: Mikan's link to bgm.tv, then a Bangumi search, then TMDB.
                    if (series.MikanId != null && (bgmId = await mikan.BangumiTvId(series.MikanId, ct)) != null) source = LibraryMatchSource.Mikan;
                    else if ((bgmId = await bangumi.Find(terms, series.Season, ct, types)) != null) source = LibraryMatchSource.Search;
                    if (bgmId is int subject) metadata = await bangumi.Subject(subject, ct);
                    else if (tmdb.Configured && (metadata = await tmdb.Search(terms, ct, series.Season)) != null) source = LibraryMatchSource.Search;
                }
                else
                {
                    // TV series and movies: TMDB covers them far better than Bangumi, which still knows anime films and Asian dramas.
                    if (tmdb.Configured) metadata = series.Category == LibraryCategory.Movie ? await tmdb.SearchMovie(terms, series.Year, ct) : await tmdb.Search(terms, ct, series.Season);
                    if (metadata == null && (bgmId = await bangumi.Find(terms, series.Season, ct, types)) is int subject) metadata = await bangumi.Subject(subject, ct);
                    if (metadata != null) source = LibraryMatchSource.Search;
                }
                if (!known && metadata == null) source = null;
                if (metadata != null) metadata = await artwork.Fetch(series.Id, metadata, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { error = ex.Message; }
            Save(series, metadata, source, error);
        }
        finally { scrapeGate.Release(); }
    }

    private void Save(LibrarySeries series, LibraryMetadata? metadata, LibraryMatchSource? source, string? error)
    {
        var now = DateTimeOffset.UtcNow;
        var written = false;
        library.Update(l =>
        {
            var current = l.Series.FirstOrDefault(s => s.Id == series.Id);
            // A rescan or manual match may have changed the identity while the request was in flight.
            if (current == null || current.BgmId != series.BgmId || current.TmdbId != series.TmdbId || current.MikanId != series.MikanId || current.ManualMatch != series.ManualMatch) return;
            if (metadata != null)
            {
                current.Metadata = metadata; current.MatchedBy = source; current.Status = LibraryMetadataStatus.Matched;
                current.Error = null; current.Attempts = 0; current.NextAttempt = null;
                if (metadata.Source == "bangumi") current.BgmId = metadata.SourceId;
                else if (metadata.Source.StartsWith("tmdb", StringComparison.Ordinal)) current.TmdbId = metadata.SourceId;
                written = true;
                return;
            }
            current.Attempts++;
            current.Status = error == null ? LibraryMetadataStatus.Unmatched : LibraryMetadataStatus.Failed;
            current.Error = error ?? "Bangumi" + (tmdb.Configured ? " 和 TMDB" : "") + " 中未找到匹配的条目";
            current.NextAttempt = now + (current.Attempts switch { 1 => TimeSpan.FromHours(1), 2 => TimeSpan.FromHours(6), _ => TimeSpan.FromDays(1) });
        });
        if (written) nfo.Request(series.Id);
        // Mikan links and manual choices are reliable; keep them on the subscription for later folders and views.
        if (metadata?.Source == "bangumi" && source is LibraryMatchSource.Mikan or LibraryMatchSource.Manual && series.SubscriptionId is { } subscriptionId
            && store.Query(s => s.Subscriptions.FirstOrDefault(x => x.Id == subscriptionId)) is { } owner && owner.BgmId != metadata.SourceId)
            store.Update(s => { if (s.Subscriptions.FirstOrDefault(x => x.Id == subscriptionId) is { } sub) sub.BgmId = metadata.SourceId; });
    }

    /// <summary>Sets a Bangumi subject (or, without one, a TMDB TV ID) by hand and looks it up; both null returns to automatic matching.</summary>
    public async Task Match(string id, int? bgmId, int? tmdbId, CancellationToken ct)
    {
        if (bgmId is <= 0 || tmdbId is <= 0) throw new ArgumentException("Bangumi / TMDB 条目 ID 无效");
        if (bgmId == null && tmdbId != null && !tmdb.Configured) throw new ArgumentException("请先在设置中填写 TMDB API Key");
        var manual = bgmId != null || tmdbId != null;
        int? previous = null;
        string? subscriptionId = null;
        library.Update(l =>
        {
            var series = l.Series.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("作品不存在或已被移除");
            previous = series.ManualMatch ? series.BgmId : null;
            subscriptionId = series.SubscriptionId;
            series.ManualMatch = manual;
            series.BgmId = bgmId;
            series.TmdbId = bgmId == null ? tmdbId : null;
            series.Metadata = null; series.MatchedBy = null; series.Status = LibraryMetadataStatus.Pending;
            series.Error = null; series.Attempts = 0; series.NextAttempt = null;
        });
        // Clearing a manual match also clears the copy kept on the subscription, so Mikan decides again.
        if (!manual && previous != null && subscriptionId != null)
            store.Update(s => { if (s.Subscriptions.FirstOrDefault(x => x.Id == subscriptionId) is { BgmId: var kept } sub && kept == previous) sub.BgmId = null; });
        await Scrape(id, ct);
    }

    /// <summary>Bangumi search for choosing a match by hand.</summary>
    public async Task<IEnumerable<LibrarySearchResultView>> Search(string? keyword, LibraryCategory category, CancellationToken ct)
    {
        keyword = keyword?.Trim() ?? "";
        if (keyword.Length is 0 or > 100) throw new ArgumentException("请输入 1 至 100 个字符的作品名");
        return (await bangumi.Search(keyword, ct, 20, BangumiClient.Types(category)))
            .Select(c => new LibrarySearchResultView(c.Id, c.Name, c.NameCn, c.Date, c.Image, c.Episodes, $"https://bgm.tv/subject/{c.Id}"));
    }

    /// <summary>Starts AI scraping of one work in the background (if not already running) and returns its status.</summary>
    public AiScrapeStatus StartAiScrape(string id)
    {
        if (!library.Query(l => l.Series.Any(s => s.Id == id))) throw new FileNotFoundException("作品不存在或已被移除");
        if (!AiConfigured()) throw new ArgumentException("请先在「设置中心 → AI 与智能功能」中配置 AI 接口");
        if (aiScrapes.TryGetValue(id, out var current) && current.State == "running") return current;
        var status = aiScrapes[id] = new("running", "等待开始", DateTimeOffset.UtcNow);
        _ = Task.Run(() => AiScrape(id, automatic: false, stopping.Token));
        return status;
    }

    /// <summary>After normal matching found nothing: each unmatched work is tried by the AI once (a few per round).</summary>
    public async Task AutomaticAiScrape(CancellationToken ct)
    {
        var settings = store.Query(s => s.Settings.Library);
        if (!settings.AiScrape || !settings.FetchMetadata || !AiConfigured()) return;
        var due = library.Read().Series.Where(s => s.Status == LibraryMetadataStatus.Unmatched && s.AiTriedAt == null && !s.ManualMatch)
            .OrderByDescending(s => s.UpdatedAt).Take(AutomaticAiPerRound).Select(s => s.Id).ToList();
        foreach (var id in due)
        {
            var now = DateTimeOffset.UtcNow;
            library.Update(l => { if (l.Series.FirstOrDefault(s => s.Id == id) is { } s) s.AiTriedAt = now; });
            await AiScrape(id, automatic: true, ct);
        }
    }

    private async Task AiScrape(string id, bool automatic, CancellationToken ct)
    {
        void Report(string state, string message) => aiScrapes[id] = new(state, message, DateTimeOffset.UtcNow);
        await aiGate.WaitAsync(ct);
        try
        {
            Report("running", "AI 正在识别作品");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(6));
            var state = library.Read();
            var series = state.Series.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("作品不存在或已被移除");
            var subscription = series.SubscriptionId == null ? null : store.Query(s => s.Subscriptions.FirstOrDefault(x => x.Id == series.SubscriptionId));
            var files = state.Episodes.Where(e => e.SeriesId == id).Select(e => Path.GetFileName(e.Path)).Order(StringComparer.Ordinal).Take(20).ToList();
            var target = new ScrapeTarget(series.Category.ToString().ToLowerInvariant(), series.Directory.Length > 0 ? series.Directory : series.Title, series.Season, series.Year, files,
                subscription?.Name ?? "", series.Metadata is { } m ? $"当前匹配：{m.Source} {m.SourceId} {LibraryViews.DisplayTitle(series)}" : series.Error ?? "");
            var answer = await Agent(series).Run(target, deadline.Token, message => Report("running", message));
            if (answer.Confidence == "low" || (answer.Source == "none" && answer.Title.Length == 0))
            {
                var reason = "AI 无法确定是哪部作品" + (answer.Reason.Length > 0 ? "：" + answer.Reason : "");
                if (automatic) library.Update(l => { if (l.Series.FirstOrDefault(s => s.Id == id) is { Status: not LibraryMetadataStatus.Matched } s) s.Error = reason; });
                Report("failed", reason);
                return;
            }
            if (answer.Source is "bangumi" or "tmdb")
            {
                library.Update(l =>
                {
                    var current = l.Series.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("作品不存在或已被移除");
                    current.BgmId = answer.Source == "bangumi" ? answer.Id : null;
                    current.TmdbId = answer.Source == "tmdb" ? answer.Id : null;
                    current.ManualMatch = false; current.Metadata = null; current.MatchedBy = null; current.Status = LibraryMetadataStatus.Pending;
                    current.Error = null; current.Attempts = 0; current.NextAttempt = null;
                });
                await Scrape(id, deadline.Token, LibraryMatchSource.Ai);
                await Supplement(id, answer, deadline.Token);
            }
            else
            {
                // Neither database has the work: keep what the agent assembled from web pages.
                var metadata = new LibraryMetadata("ai", 0, answer.OriginalTitle, answer.Title, answer.Summary, answer.Date, null, answer.TotalEpisodes, series.Category switch
                {
                    LibraryCategory.Movie => "电影", LibraryCategory.Series => "电视剧", _ => ""
                })
                {
                    PosterUrl = answer.Poster, FanartUrl = answer.Fanart, Reference = answer.Reference, Genres = answer.Genres, Studio = answer.Studio,
                    Episodes = answer.Episodes.Select(e => new LibraryEpisodeMeta(e.Number, e.Number, e.Title, e.Title, e.AirDate, 0, e.Summary)).ToList(), UpdatedAt = DateTimeOffset.UtcNow
                };
                metadata = await artwork.Fetch(id, metadata, deadline.Token);
                Save(library.Read().Series.First(s => s.Id == id), metadata, LibraryMatchSource.Ai, null);
            }
            var result = library.Read().Series.FirstOrDefault(s => s.Id == id);
            Report(result?.Status == LibraryMetadataStatus.Matched ? "succeeded" : "failed",
                result?.Status == LibraryMetadataStatus.Matched ? "AI 已匹配：" + LibraryViews.DisplayTitle(result) + (answer.Reason.Length > 0 ? "（" + answer.Reason + "）" : "") : result?.Error ?? "匹配失败");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogInformation(ex, "AI 刮削失败 {Id}", id);
            Report("failed", ex is OperationCanceledException ? "AI 刮削超时" : "AI 刮削失败：" + ex.Message);
        }
        finally { aiGate.Release(); }
    }

    /// <summary>
    /// Fills what the database entry lacks with what the agent found: a summary or Chinese title, genres, studio, episode count and
    /// titles, and artwork (fetched from public addresses only, as the agent found the addresses on the web).
    /// </summary>
    private async Task Supplement(string id, ScrapeAnswer answer, CancellationToken ct)
    {
        if (library.Read().Series.FirstOrDefault(s => s.Id == id) is not { Status: LibraryMetadataStatus.Matched, Metadata: { } meta }) return;
        var known = meta.Episodes.Select(e => e.Number).ToHashSet();
        var added = new LibraryMetadata("", 0, "", "", "", "", null, null, "")
        {
            PosterUrl = meta.PosterFile.Length == 0 ? answer.Poster : "", FanartUrl = meta.FanartFile.Length == 0 ? answer.Fanart : ""
        };
        added = await artwork.Fetch(id, added, ct, untrusted: true);
        var updated = meta with
        {
            NameCn = meta.NameCn.Length > 0 ? meta.NameCn : answer.Title, Summary = meta.Summary.Length > 0 ? meta.Summary : answer.Summary,
            AirDate = meta.AirDate.Length > 0 ? meta.AirDate : answer.Date, TotalEpisodes = meta.TotalEpisodes ?? answer.TotalEpisodes,
            Genres = meta.Genres.Count > 0 ? meta.Genres : answer.Genres, Studio = meta.Studio.Length > 0 ? meta.Studio : answer.Studio,
            Episodes = [.. meta.Episodes, .. answer.Episodes.Where(e => !known.Contains(e.Number)).Select(e => new LibraryEpisodeMeta(e.Number, e.Number, e.Title, e.Title, e.AirDate, 0, e.Summary))],
            PosterUrl = added.PosterFile.Length > 0 ? added.PosterUrl : meta.PosterUrl, PosterFile = added.PosterFile.Length > 0 ? added.PosterFile : meta.PosterFile,
            FanartUrl = added.FanartFile.Length > 0 ? added.FanartUrl : meta.FanartUrl, FanartFile = added.FanartFile.Length > 0 ? added.FanartFile : meta.FanartFile,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        if (updated == meta) return;
        library.Update(l =>
        {
            if (l.Series.FirstOrDefault(s => s.Id == id) is { Metadata: { } current } target && current.Source == meta.Source && current.SourceId == meta.SourceId) target.Metadata = updated;
        });
        nfo.Request(id);
    }

    /// <summary>The agent with the tools for the work's category; TMDB tools exist only with a key, pictures only for models that see.</summary>
    private LibraryScrapeAgent Agent(LibrarySeries series)
    {
        var settings = store.Query(s => s.Settings);
        var search = new ResearchSearchTools(settings, () => http.Create(useProxy: false, timeoutSeconds: 30));
        var profile = ai.Profile();
        var movie = series.Category == LibraryCategory.Movie;
        var types = BangumiClient.Types(series.Category);
        return new LibraryScrapeAgent((prompt, instruction, images, token) => ai.SendProfile(profile, prompt, instruction, token, images),
            search.Providers.Count > 0 ? search.Search : null, search.Providers,
            (url, token) => search.Read(url, 8000, token),
            (keyword, token) => bangumi.Search(keyword, token, 10, types),
            (subject, token) => bangumi.Subject(subject, token),
            tmdb.Configured ? (query, year, token) => tmdb.Candidates(query, movie, year, token) : null,
            tmdb.Configured ? (tmdbId, token) => movie ? tmdb.Movie(tmdbId, token) : tmdb.Tv(tmdbId, token, series.Season) : null,
            profile?.Vision == true ? (url, token) => WebFetchService.Shared.DownloadAsync(url, LibraryScrapeAgent.ImageLimit, token) : null);
    }
}
