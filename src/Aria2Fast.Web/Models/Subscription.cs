namespace Aria2Fast.Web.Models;

public sealed class Subscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新订阅";
    public string Url { get; set; } = "";
    public string NodeId { get; set; } = "local";
    public string Directory { get; set; } = "";
    public string NamePath { get; set; } = "";
    /// <summary>Mikan bangumiId; taken from Mikan RSS addresses when present.</summary>
    public string? MikanId { get; set; }
    /// <summary>Bangumi subject; filled in by the media library once matched through Mikan or by hand.</summary>
    public int? BgmId { get; set; }
    public int? TmdbId { get; set; }
    public int Season { get; set; }
    public string Filter { get; set; } = "";
    public string ExcludeFilter { get; set; } = "";
    public bool IsFilterRegex { get; set; }
    public bool? IsExcludeFilterRegex { get; set; }
    public bool AutoDir { get; set; }
    public bool Enabled { get; set; } = true;
    public bool SkipExisting { get; set; }
    public bool Initialized { get; set; }
    public DateTimeOffset? LastChecked { get; set; }
    public string? LastError { get; set; }
    public List<SubscriptionEntry> History { get; set; } = [];
}

public sealed record SubscriptionEntry(string Key, string Title, string Url, string? Gid, DateTimeOffset Time, bool Skipped = false);
// A null file list remembers a follow-up task before it has completed (for example, a magnet's payload).
public sealed record LocalSubscriptionDownload(string SubscriptionId, List<LocalSubscriptionFile>? Files);
public sealed record LocalSubscriptionFile(string Path, long Size, DateTime LastWriteTimeUtc);
public sealed record FeedItem(string Key, string Title, string Url, DateTimeOffset? Published, string Size,
    string? InfoHash = null, int? Seeders = null, int? Leechers = null, string? PageUrl = null, string? Category = null)
{
    internal bool HasTorrentType { get; init; }
}
public sealed record FeedPreview(string Title, List<FeedItem> Items);
public sealed record AnimeCard(string Id, string Name, string Url, string Image, string Day, bool HasReleases = true);
public sealed record AnimeGroup(string Name, string Url);
public sealed record AnimeDetail(string Id, string Name, string Summary, List<AnimeGroup> Groups, TmdbInfo? Tmdb, AiReview? Review, string OriginalSummary = "");
public sealed record TmdbInfo(int Id, string Name, string Overview, double Score, int VoteCount, double Popularity, string Poster, string FirstAirDate);
public sealed record RenameItem(string Old, string New);
