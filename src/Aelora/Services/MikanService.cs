using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using HtmlAgilityPack;
using Microsoft.Extensions.Caching.Memory;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>Selectors adapted from the desktop MikanManager; no WPF dependency. Every request goes to the site chosen by <see cref="MikanSites"/>.</summary>
public sealed class MikanService(StateStore store, HttpGateway http, IMemoryCache cache, AiService ai, MikanSites sites)
{
    private static string Absolute(string root, string value) => Uri.TryCreate(new Uri(root), value, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : "";
    private static string Text(HtmlNode? node) => HtmlEntity.DeEntitize(node?.InnerText ?? "").Trim();
    private readonly SemaphoreSlim badgeGate = new(4);
    private readonly SemaphoreSlim imageGate = new(6);

    /// <summary>A page from the site in use, and that site, for resolving its links. <paramref name="until"/> stops reading at a marker.</summary>
    private async Task<(string Root, string Html)> Page(string path, CancellationToken ct, string? until = null)
    {
        var root = await sites.Root(ct);
        return (root, until == null ? await http.GetTextAsync(root + path, ct) : await http.GetTextUntilAsync(root + path, until, ct));
    }

    private static void ValidateId(string id)
    {
        if (!Regex.IsMatch(id, @"^\d{1,12}$")) throw new ArgumentException("番剧 ID 无效");
    }

    public async Task<AnimeBadges> Badges(string id, CancellationToken ct)
    {
        ValidateId(id);
        var key = $"badges:{id}";
        if (cache.TryGetValue<AnimeBadges>(key, out var hit)) return hit!;
        await badgeGate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<AnimeBadges>(key, out hit)) return hit!;
            var (_, html) = await Page("/Home/Bangumi/" + id, ct);
            var result = MikanBadges.Parse(html, DateTimeOffset.UtcNow);
            cache.Set(key, result, TimeSpan.FromMinutes(10));
            return result;
        }
        finally { badgeGate.Release(); }
    }

    /// <summary>Bangumi subject linked from the Mikan detail page ("Bangumi番组计划链接"); null when the page has none.</summary>
    public async Task<int?> BangumiTvId(string id, CancellationToken ct)
    {
        ValidateId(id);
        var key = $"bgm:{id}";
        if (cache.TryGetValue<int?>(key, out var hit)) return hit;
        var result = ParseBangumiTvId((await Page("/Home/Bangumi/" + id, ct)).Html);
        cache.Set(key, result, result == null ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1));
        return result;
    }

    public static int? ParseBangumiTvId(string html) =>
        Regex.Match(html, @"(?:bgm|bangumi)\.tv/subject/(\d{1,9})\b") is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;

    public async Task<List<AnimeCard>> List(int? year, string? season, bool refresh, CancellationToken ct)
    {
        if (year is < 2000 or > 2200 || (season != null && !new[] { "春", "夏", "秋", "冬" }.Contains(season))) throw new ArgumentException("年份或季度无效");
        var key = $"mikan:{year}:{season}";
        if (!refresh && cache.TryGetValue<List<AnimeCard>>(key, out var existing)) return existing!;
        var (root, html) = await Page(year.HasValue && season != null ? $"/Home/BangumiCoverFlowByDayOfWeek?year={year}&seasonStr={Uri.EscapeDataString(season)}" : "/", ct);
        var result = MikanCalendarParser.Parse(html, root);
        if (result.Count == 0) throw new InvalidDataException("Mikan 未返回番剧。可能是站点不可用或页面结构改变，请检查 Mikan 站点与网络代理。");
        Remember(result);
        cache.Set(key, result, TimeSpan.FromHours(2));
        return result;
    }

    /// <summary>Detail takes the name from these cards when a title's page is hidden or redirects to the calendar; posters are then found without loading the page.</summary>
    private void Remember(IEnumerable<AnimeCard> cards)
    {
        foreach (var card in cards)
        {
            cache.Set($"mikan-card:{card.Id}", card, TimeSpan.FromHours(2));
            if (MikanCalendarParser.PosterPathOf(card.Image) is { } poster) cache.Set($"mikan-poster:{card.Id}", (string?)poster, TimeSpan.FromDays(1));
        }
    }

    /// <summary>Bangumi whose names match the keyword, from the Mikan search page. Opening one uses <see cref="Detail"/> like a calendar card.</summary>
    public async Task<List<AnimeCard>> Search(string? keyword, bool refresh, CancellationToken ct)
    {
        keyword = keyword?.Trim() ?? "";
        if (keyword.Length is < 1 or > 100) throw new ArgumentException("请输入 1 至 100 个字符的关键词");
        var key = $"mikan-search:{keyword}";
        if (!refresh && cache.TryGetValue<List<AnimeCard>>(key, out var hit)) return hit!;
        // The bangumi list comes before a table of up to ~1000 resources (several MB), so reading stops there.
        var (root, html) = await Page("/Home/Search?searchstr=" + Uri.EscapeDataString(keyword), ct, "class=\"episode-table\"");
        var result = MikanCalendarParser.ParseSearch(html, root);
        Remember(result);
        cache.Set(key, result, TimeSpan.FromMinutes(10));
        return result;
    }

    public async Task<AnimeDetail> Detail(string id, CancellationToken ct, bool generateAi = true)
    {
        ValidateId(id);
        var key = $"detail:{id}";
        if (cache.TryGetValue<AnimeDetail>(key, out var cached)) return await Enrich(cached!, ct, generateAi);
        var doc = new HtmlDocument();
        // Some titles listed by search have no public page (HTTP 404), although their bangumi RSS still works.
        var hidden = false;
        string root, html;
        try { (root, html) = await Page("/Home/Bangumi/" + id, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { (root, html, hidden) = (await sites.Root(ct), "", true); }
        doc.LoadHtml(html);
        var name = Text(doc.DocumentNode.SelectSingleNode("//p[contains(@class,'bangumi-title')] | //div[contains(@class,'bangumi-title')] | //h1"));
        // Unreleased titles redirect to the calendar. Its <title> belongs to Mikan, not the anime.
        var isDetail = name.Length > 0;
        if (!isDetail)
        {
            var card = MikanCalendarParser.Parse(doc.DocumentNode.OuterHtml, root).FirstOrDefault(c => c.Id == id);
            if (card == null) cache.TryGetValue<AnimeCard>($"mikan-card:{id}", out card);
            if (card == null) throw new InvalidDataException("Mikan 暂未提供此番剧的详情，请刷新番剧日历或重新搜索后重试。");
            name = card.Name;
        }
        var summary = isDetail ? Text(doc.DocumentNode.SelectSingleNode("//*[contains(concat(' ',normalize-space(@class),' '),' header2-desc ')]")) : "";
        var groups = new List<AnimeGroup>();
        foreach (var group in (isDetail ? doc.DocumentNode.SelectNodes("//div[contains(@class,'subgroup-text')]") : null) ?? Enumerable.Empty<HtmlNode>())
        {
            var link = group.SelectSingleNode(".//a[contains(@class,'mikan-rss')]");
            var title = Text(group.SelectSingleNode(".//a[not(contains(@class,'mikan-rss'))]"));
            var href = HtmlEntity.DeEntitize(link?.GetAttributeValue("href", "") ?? "");
            if (title.Length > 0 && href.Length > 0 && Absolute(root, href) is { Length: > 0 } url) groups.Add(new(title, url));
        }
        if (hidden) groups.Add(new("全部字幕组", root + "/RSS/Bangumi?bangumiId=" + id));
        if (isDetail && ParsePoster(doc) is { } poster) cache.Set($"mikan-poster:{id}", (string?)poster, TimeSpan.FromDays(1));
        TmdbInfo? tmdb = null;
        if (!string.IsNullOrWhiteSpace(store.Query(s => s.Settings.TmdbApiKey))) tmdb = await Tmdb(name, ct);
        var detail = new AnimeDetail(id, name, summary, groups, tmdb, null);
        cache.Set(key, detail, TimeSpan.FromMinutes(30));
        return await Enrich(detail, ct, generateAi);
    }

    /// <summary>
    /// Thumbnail widths for subscription cards, whose poster box is 46 CSS px wide: 2x and 3x. Browsers shrink a 400 px poster
    /// to that size with jagged edges, while halving the 2x image keeps 1x screens crisp.
    /// </summary>
    public static readonly int[] PosterWidths = [96, 144];

    /// <summary>
    /// Poster of a bangumi for subscription cards, at one of <see cref="PosterWidths"/> (the largest by default), cropped to 2:3.
    /// Found on a calendar or search card seen earlier, otherwise at the top of its page.
    /// </summary>
    public async Task<(byte[] Data, string Type)> Poster(string id, int? width, CancellationToken ct)
    {
        ValidateId(id);
        var size = width ?? PosterWidths[^1];
        if (!PosterWidths.Contains(size)) throw new ArgumentException("海报尺寸无效");
        var key = $"mikan-poster:{id}";
        if (!cache.TryGetValue<string?>(key, out var path))
        {
            try
            {
                var doc = new HtmlDocument();
                doc.LoadHtml((await Page("/Home/Bangumi/" + id, ct, "class=\"bangumi-title\"")).Html);
                path = ParsePoster(doc);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { path = null; }
            cache.Set(key, path, path == null ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1));
        }
        return path == null ? throw new FileNotFoundException("Mikan 没有这部番剧的海报") : await Image(MikanCalendarParser.PosterAt(path, size), ct);
    }

    /// <summary>div.bangumi-poster with style="background-image: url('/images/Bangumi/...')".</summary>
    private static string? ParsePoster(HtmlDocument doc) =>
        Regex.Match(doc.DocumentNode.SelectSingleNode("//div[contains(@class,'bangumi-poster')]")?.GetAttributeValue("style", "") ?? "", @"url\(\s*['""]?([^'"")]+)") is { Success: true } match
            ? MikanCalendarParser.PosterPath(match.Groups[1].Value) : null;

    /// <summary>A Mikan image, fetched from the site in use through the proxy, so browsers never contact Mikan directly. SVG and other non-raster content is refused.</summary>
    public async Task<(byte[] Data, string Type)> Image(string? path, CancellationToken ct)
    {
        if (path == null || MikanCalendarParser.PosterPath(path) != path) throw new ArgumentException("图片地址无效");
        var key = "mikan-image:" + path;
        if (cache.TryGetValue<(byte[], string)>(key, out var hit)) return hit;
        await imageGate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(key, out hit)) return hit;
            var data = await http.GetBytesAsync(await sites.Root(ct) + path, 4 * 1024 * 1024, ct);
            hit = (data, LibraryArtwork.ImageExtension(data) is { } extension ? LibraryArtwork.ContentType(extension) : throw new InvalidDataException("Mikan 返回的不是图片"));
            cache.Set(key, hit, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(30), AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6) });
            return hit;
        }
        finally { imageGate.Release(); }
    }

    private async Task<AnimeDetail> Enrich(AnimeDetail detail, CancellationToken ct, bool generateAi)
    {
        var settings = store.Query(s => s.Settings);
        var original = string.IsNullOrWhiteSpace(detail.Summary) ? detail.Tmdb?.Overview ?? "" : detail.Summary;
        var summary = ai.CachedTranslation(original) ?? original;
        if (generateAi && settings.TranslateSummary && summary == original && !string.IsNullOrWhiteSpace(original))
            summary = await ai.Translate(original, ct);
        var review = ai.CachedReview(detail.Id);
        if (generateAi && settings.AutoReview && review is null) review = await ai.Review(detail.Id, detail.Name, original, ct);
        return detail with { Summary = summary, Review = review, OriginalSummary = original };
    }

    private async Task<TmdbInfo?> Tmdb(string title, CancellationToken ct)
    {
        var key = store.Query(s => s.Settings.TmdbApiKey);
        var url = "https://api.themoviedb.org/3/search/tv?language=zh-CN&query=" + Uri.EscapeDataString(title) + "&api_key=" + Uri.EscapeDataString(key);
        var json = JsonNode.Parse(await http.GetTextAsync(url, ct, useProxy: false));
        var result = json?["results"]?.AsArray().FirstOrDefault();
        if (result == null) return null;
        return new(result["id"]!.GetValue<int>(), result["name"]?.ToString() ?? title, result["overview"]?.ToString() ?? "", result["vote_average"]?.GetValue<double>() ?? 0,
            result["vote_count"]?.GetValue<int>() ?? 0, result["popularity"]?.GetValue<double>() ?? 0,
            result["poster_path"] is { } poster ? "https://image.tmdb.org/t/p/w500" + poster : "", result["first_air_date"]?.ToString() ?? "");
    }
}
