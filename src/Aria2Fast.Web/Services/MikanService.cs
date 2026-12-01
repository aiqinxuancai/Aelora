using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using HtmlAgilityPack;
using Microsoft.Extensions.Caching.Memory;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;

namespace Aria2Fast.Web.Services;

/// <summary>Selectors adapted from the desktop MikanManager; no WPF dependency.</summary>
public sealed class MikanService(StateStore store, HttpGateway http, IMemoryCache cache, AiService ai)
{
    private string Root => store.Read().Settings.MikanBaseUrl.TrimEnd('/');
    private string Absolute(string value) => Uri.TryCreate(new Uri(Root), value, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : "";
    private static string Text(HtmlNode? node) => HtmlEntity.DeEntitize(node?.InnerText ?? "").Trim();
    private readonly SemaphoreSlim badgeGate = new(4);

    public async Task<AnimeBadges> Badges(string id, CancellationToken ct)
    {
        if (!Regex.IsMatch(id, @"^\d{1,12}$")) throw new ArgumentException("番剧 ID 无效");
        var root = Root;
        var key = $"badges:{root}:{id}";
        if (cache.TryGetValue<AnimeBadges>(key, out var hit)) return hit!;
        await badgeGate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<AnimeBadges>(key, out hit)) return hit!;
            var html = await http.GetTextAsync(root + "/Home/Bangumi/" + id, ct);
            var result = MikanBadges.Parse(html, DateTimeOffset.UtcNow);
            cache.Set(key, result, TimeSpan.FromMinutes(10));
            return result;
        }
        finally { badgeGate.Release(); }
    }

    /// <summary>Bangumi subject linked from the Mikan detail page ("Bangumi番组计划链接"); null when the page has none.</summary>
    public async Task<int?> BangumiTvId(string id, CancellationToken ct)
    {
        if (!Regex.IsMatch(id, @"^\d{1,12}$")) throw new ArgumentException("番剧 ID 无效");
        var key = $"bgm:{Root}:{id}";
        if (cache.TryGetValue<int?>(key, out var hit)) return hit;
        var result = ParseBangumiTvId(await http.GetTextAsync(Root + "/Home/Bangumi/" + id, ct));
        cache.Set(key, result, result == null ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1));
        return result;
    }

    public static int? ParseBangumiTvId(string html) =>
        Regex.Match(html, @"(?:bgm|bangumi)\.tv/subject/(\d{1,9})\b") is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;

    public async Task<List<AnimeCard>> List(int? year, string? season, bool refresh, CancellationToken ct)
    {
        if (year is < 2000 or > 2200 || (season != null && !new[] { "春", "夏", "秋", "冬" }.Contains(season))) throw new ArgumentException("年份或季度无效");
        var key = $"mikan:{Root}:{year}:{season}";
        if (!refresh && cache.TryGetValue<List<AnimeCard>>(key, out var existing)) return existing!;
        var url = Root + (year.HasValue && season != null ? $"/Home/BangumiCoverFlowByDayOfWeek?year={year}&seasonStr={Uri.EscapeDataString(season)}" : "/");
        var result = MikanCalendarParser.Parse(await http.GetTextAsync(url, ct), Root);
        if (result.Count == 0) throw new InvalidDataException("Mikan 未返回番剧。可能是源站不可用或页面结构改变，请检查源站地址/代理。");
        foreach (var card in result) cache.Set($"mikan-card:{Root}:{card.Id}", card, TimeSpan.FromHours(2));
        cache.Set(key, result, TimeSpan.FromHours(2));
        return result;
    }

    /// <summary>Bangumi whose names match the keyword, from the Mikan search page. Opening one uses <see cref="Detail"/> like a calendar card.</summary>
    public async Task<List<AnimeCard>> Search(string? keyword, bool refresh, CancellationToken ct)
    {
        keyword = keyword?.Trim() ?? "";
        if (keyword.Length is < 1 or > 100) throw new ArgumentException("请输入 1 至 100 个字符的关键词");
        var root = Root;
        var key = $"mikan-search:{root}:{keyword}";
        if (!refresh && cache.TryGetValue<List<AnimeCard>>(key, out var hit)) return hit!;
        // The bangumi list comes before a table of up to ~1000 resources (several MB), so reading stops there.
        var html = await http.GetTextUntilAsync(root + "/Home/Search?searchstr=" + Uri.EscapeDataString(keyword), "class=\"episode-table\"", ct);
        var result = MikanCalendarParser.ParseSearch(html, root);
        // Detail takes the name from these cards when a title's page is hidden or redirects to the calendar.
        foreach (var card in result) cache.Set($"mikan-card:{root}:{card.Id}", card, TimeSpan.FromHours(2));
        cache.Set(key, result, TimeSpan.FromMinutes(10));
        return result;
    }

    public async Task<AnimeDetail> Detail(string id, CancellationToken ct, bool generateAi = true)
    {
        if (!Regex.IsMatch(id, @"^\d{1,12}$")) throw new ArgumentException("番剧 ID 无效");
        var key = $"detail:{Root}:{id}";
        if (cache.TryGetValue<AnimeDetail>(key, out var cached)) return await Enrich(cached!, ct, generateAi);
        var doc = new HtmlDocument();
        // Some titles listed by search have no public page (HTTP 404), although their bangumi RSS still works.
        var hidden = false;
        var html = "";
        try { html = await http.GetTextAsync(Root + "/Home/Bangumi/" + id, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { hidden = true; }
        doc.LoadHtml(html);
        var name = Text(doc.DocumentNode.SelectSingleNode("//p[contains(@class,'bangumi-title')] | //div[contains(@class,'bangumi-title')] | //h1"));
        // Unreleased titles redirect to the calendar. Its <title> belongs to Mikan, not the anime.
        var isDetail = name.Length > 0;
        if (!isDetail)
        {
            var card = MikanCalendarParser.Parse(doc.DocumentNode.OuterHtml, Root).FirstOrDefault(c => c.Id == id);
            if (card == null) cache.TryGetValue<AnimeCard>($"mikan-card:{Root}:{id}", out card);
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
            if (title.Length > 0 && href.Length > 0 && Absolute(href) is { Length: > 0 } url) groups.Add(new(title, url));
        }
        if (hidden) groups.Add(new("全部字幕组", Root + "/RSS/Bangumi?bangumiId=" + id));
        TmdbInfo? tmdb = null;
        if (!string.IsNullOrWhiteSpace(store.Read().Settings.TmdbApiKey)) tmdb = await Tmdb(name, ct);
        var detail = new AnimeDetail(id, name, summary, groups, tmdb, null);
        cache.Set(key, detail, TimeSpan.FromMinutes(30));
        return await Enrich(detail, ct, generateAi);
    }

    private async Task<AnimeDetail> Enrich(AnimeDetail detail, CancellationToken ct, bool generateAi)
    {
        var settings = store.Read().Settings;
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
        var key = store.Read().Settings.TmdbApiKey;
        var url = "https://api.themoviedb.org/3/search/tv?language=zh-CN&query=" + Uri.EscapeDataString(title) + "&api_key=" + Uri.EscapeDataString(key);
        var json = JsonNode.Parse(await http.GetTextAsync(url, ct));
        var result = json?["results"]?.AsArray().FirstOrDefault();
        if (result == null) return null;
        return new(result["id"]!.GetValue<int>(), result["name"]?.ToString() ?? title, result["overview"]?.ToString() ?? "", result["vote_average"]?.GetValue<double>() ?? 0,
            result["vote_count"]?.GetValue<int>() ?? 0, result["popularity"]?.GetValue<double>() ?? 0,
            result["poster_path"] is { } poster ? "https://image.tmdb.org/t/p/w500" + poster : "", result["first_air_date"]?.ToString() ?? "");
    }
}
