using Aelora.Models;

namespace Aelora.Services;

/// <summary>What the library pages show: titles, artwork addresses, ordering, the "continue" choice and the API views.</summary>
public static class LibraryViews
{
    public static string SourceUrl(LibraryMetadata meta) => meta.Source switch
    {
        "bangumi" => $"https://bgm.tv/subject/{meta.SourceId}",
        "tmdb" => $"https://www.themoviedb.org/tv/{meta.SourceId}",
        "tmdb-movie" => $"https://www.themoviedb.org/movie/{meta.SourceId}",
        _ => meta.Reference
    };

    public static string DisplayTitle(LibrarySeries s) =>
        s.Metadata is not { } meta ? s.Title : meta.NameCn.Length > 0 ? meta.NameCn : meta.Name.Length > 0 ? meta.Name : s.Title;

    public static string PosterUrl(LibrarySeries s) => s.Metadata is { PosterFile.Length: > 0 } meta ? $"/api/library/{s.Id}/poster?v={meta.UpdatedAt.ToUnixTimeSeconds()}" : "";

    /// <summary>Main episodes, then specials, then extras; unnumbered videos last within each, by path.</summary>
    public static IEnumerable<LibraryEpisode> Ordered(IEnumerable<LibraryEpisode> episodes) =>
        episodes.OrderBy(e => e.Kind).ThenBy(e => e.Number ?? double.MaxValue).ThenBy(e => e.Path, StringComparer.Ordinal);

    public static bool InProgress(PlaybackProgress p) => p.Position > 10 && (p.Duration <= 0 || p.Position < Math.Min(p.Duration * 0.9, p.Duration - 15));

    /// <summary>What "continue" plays: the video last played if unfinished, else the next unwatched main episode after it.</summary>
    public static LibraryEpisode? Resume(IReadOnlyList<LibraryEpisode> ordered, IReadOnlyDictionary<string, PlaybackProgress> progress)
    {
        var main = ordered.Where(e => e.Kind == LibraryEpisodeKind.Episode).ToList();
        if (main.Count == 0) main = ordered.ToList();
        var last = ordered.Where(e => progress.ContainsKey(e.Id)).MaxBy(e => progress[e.Id].UpdatedAt);
        if (last != null && InProgress(progress[last.Id])) return last;
        bool Unwatched(LibraryEpisode e) => progress.GetValueOrDefault(e.Id)?.Watched != true;
        var after = last == null ? 0 : main.IndexOf(last) + 1;
        return main.Skip(after).FirstOrDefault(Unwatched) ?? main.FirstOrDefault(Unwatched);
    }

    public static LibraryEpisodeMeta? EpisodeInfo(LibraryMetadata? meta, LibraryEpisode episode)
    {
        if (meta == null || episode.Number is not double number || episode.Kind == LibraryEpisodeKind.Extra) return null;
        var type = episode.Kind == LibraryEpisodeKind.Special ? 1 : 0;
        // Fansubs number later seasons either from 1 or continuing the previous season; try both.
        return meta.Episodes.FirstOrDefault(m => m.Type == type && m.Number == number) ?? meta.Episodes.FirstOrDefault(m => m.Type == type && m.Sort == number);
    }

    public static LibraryEpisodeView EpisodeItem(LibraryEpisode e, LibraryMetadata? meta, IReadOnlyDictionary<string, PlaybackProgress> progress)
    {
        var info = EpisodeInfo(meta, e);
        var p = progress.GetValueOrDefault(e.Id);
        return new()
        {
            Id = e.Id, Path = e.Path, Name = System.IO.Path.GetFileName(e.Path), Size = e.Size, Modified = e.Modified, Number = e.Number, Kind = e.Kind,
            NumberSource = e.NumberSource, AddedAt = e.AddedAt,
            Title = info == null ? "" : info.NameCn.Length > 0 ? info.NameCn : info.Name, AirDate = info?.AirDate ?? "",
            Watched = p?.Watched == true, Position = p?.Position ?? 0, Duration = p?.Duration ?? 0, PlayedAt = p?.UpdatedAt
        };
    }

    public static LibrarySeriesView Summary(LibrarySeries s, List<LibraryEpisode> episodes, IReadOnlyDictionary<string, PlaybackProgress> progress)
    {
        var meta = s.Metadata;
        var main = episodes.Where(e => e.Kind == LibraryEpisodeKind.Episode).ToList();
        return new()
        {
            Id = s.Id, Title = DisplayTitle(s), OriginalTitle = meta?.Name ?? "", FolderTitle = s.Title, Directory = s.Directory, Season = s.Season,
            Category = s.Category, FolderId = s.FolderId, Year = s.Year, SubscriptionId = s.SubscriptionId, MikanId = s.MikanId, BgmId = s.BgmId, TmdbId = s.TmdbId,
            ManualMatch = s.ManualMatch, MatchedBy = s.MatchedBy, Status = s.Status, Error = s.Error,
            Poster = PosterUrl(s), Fanart = meta is { FanartFile.Length: > 0 } ? $"/api/library/{s.Id}/fanart?v={meta.UpdatedAt.ToUnixTimeSeconds()}" : "",
            Genres = meta?.Genres ?? [], Studio = meta?.Studio ?? "", AirDate = meta?.AirDate ?? "", Score = meta?.Score, TotalEpisodes = meta?.TotalEpisodes,
            EpisodeCount = main.Count, ExtraCount = episodes.Count - main.Count, LatestEpisode = main.Max(e => e.Number), Size = episodes.Sum(e => e.Size),
            WatchedCount = main.Count(e => progress.GetValueOrDefault(e.Id)?.Watched == true), Unnumbered = main.Count(e => e.Number == null),
            PlayedAt = episodes.Select(e => progress.GetValueOrDefault(e.Id)?.UpdatedAt).Max(),
            AddedAt = s.AddedAt, UpdatedAt = s.UpdatedAt
        };
    }

    public static LibraryMetadataView Metadata(LibraryMetadata meta) => new(meta.Source, meta.SourceId, meta.Name, meta.NameCn, meta.Summary,
        meta.AirDate, meta.Score, meta.TotalEpisodes, meta.Platform, meta.UpdatedAt, SourceUrl(meta));
}

public sealed record LibraryEpisodeView
{
    public string Id { get; init; } = "";
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public DateTimeOffset Modified { get; init; }
    public double? Number { get; init; }
    public LibraryEpisodeKind Kind { get; init; }
    public string? NumberSource { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    public string Title { get; init; } = "";
    public string AirDate { get; init; } = "";
    public bool Watched { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
    public DateTimeOffset? PlayedAt { get; init; }
}

public sealed record LibrarySeriesView
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    /// <summary>The name taken from the folder or release, before metadata.</summary>
    public string FolderTitle { get; init; } = "";
    public string Directory { get; init; } = "";
    public int Season { get; init; }
    public LibraryCategory Category { get; init; }
    public string FolderId { get; init; } = "";
    public int? Year { get; init; }
    public string? SubscriptionId { get; init; }
    public string? MikanId { get; init; }
    public int? BgmId { get; init; }
    public int? TmdbId { get; init; }
    public bool ManualMatch { get; init; }
    public LibraryMatchSource? MatchedBy { get; init; }
    public LibraryMetadataStatus Status { get; init; }
    public string? Error { get; init; }
    public string Poster { get; init; } = "";
    public string Fanart { get; init; } = "";
    public List<string> Genres { get; init; } = [];
    public string Studio { get; init; } = "";
    public string AirDate { get; init; } = "";
    public double? Score { get; init; }
    public int? TotalEpisodes { get; init; }
    public int EpisodeCount { get; init; }
    public int ExtraCount { get; init; }
    public double? LatestEpisode { get; init; }
    public long Size { get; init; }
    public int WatchedCount { get; init; }
    public int Unnumbered { get; init; }
    public DateTimeOffset? PlayedAt { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record LibraryMetadataView(string Source, int SourceId, string Name, string NameCn, string Summary, string AirDate, double? Score,
    int? TotalEpisodes, string Platform, DateTimeOffset UpdatedAt, string Url);

public sealed record LibraryDetailView(LibrarySeriesView Series, LibraryMetadataView? Metadata, LibraryEpisodeView? Resume, bool AiAvailable,
    LibraryScraper.AiScrapeStatus? AiScrape, IEnumerable<LibraryEpisodeView> Episodes);

public sealed record LibraryStatusView(bool Enabled, bool FetchMetadata, bool Scanning, DateTimeOffset? LastScan, string? Warning, int Series,
    int Episodes, int Matched, int Pending, int Unmatched, int Failed);

public sealed record ContinueWatchingView(string SeriesId, string Title, string Poster, DateTimeOffset? PlayedAt, LibraryEpisodeView Episode);

public sealed record LibraryOverviewView(LibraryStatusView Status, IEnumerable<ContinueWatchingView> ContinueWatching, IEnumerable<LibrarySeriesView> Series,
    IEnumerable<string> AiScraping);

public sealed record RecognizeResultView(int Recognized, int Total, LibraryDetailView Detail);

public sealed record LibrarySearchResultView(int Id, string Name, string NameCn, string Date, string Image, int? Episodes, string Url);
