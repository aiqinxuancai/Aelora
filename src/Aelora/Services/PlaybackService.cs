using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>Playing library videos: the player page, streaming, subtitles, danmaku, progress and links for external players.</summary>
public sealed class PlaybackService(StateStore store, LibraryStore library, PlaybackStore playback, MediaLinks links)
{
    /// <summary>The episode and its file, which must still be inside its library folder.</summary>
    public (LibraryEpisode Episode, string File) Resolve(string id)
    {
        var episode = library.Query(s => s.Episodes.FirstOrDefault(e => e.Id == id)) ?? throw new FileNotFoundException("视频不存在或已被移除");
        return (episode, Locate(episode, Folders()));
    }

    private (string Root, List<LibraryFolders.Folder> Folders) Folders()
    {
        var settings = store.Query(s => s.Settings);
        return (settings.DownloadDirectory, LibraryFolders.Resolve(settings.Library, settings.DownloadDirectory));
    }

    private static string Locate(LibraryEpisode episode, (string Root, List<LibraryFolders.Folder> Folders) folders)
    {
        var file = LibraryFolders.Locate(episode.Path, folders.Folders, folders.Root);
        return File.Exists(file) ? file : throw new FileNotFoundException("视频文件不存在，可能已被移动或删除，请重新扫描媒体库");
    }

    public PlayerView Player(string id)
    {
        var (episode, file) = Resolve(id);
        var (series, list) = Series(episode.SeriesId);
        var progress = Progress(list);
        var index = list.FindIndex(e => e.Id == id);
        // Previous and next stay within the kind, so specials do not interrupt the main episodes.
        var previous = list.Take(index).LastOrDefault(e => e.Kind == episode.Kind);
        var next = list.Skip(index + 1).FirstOrDefault(e => e.Kind == episode.Kind);
        return new(
            LibraryViews.EpisodeItem(episode, series.Metadata, progress),
            new(series.Id, LibraryViews.DisplayTitle(series), series.Season, series.Category, LibraryViews.PosterUrl(series)),
            $"/api/library/episodes/{id}/stream", ContentType(file),
            Subtitles.Find(file, episode.Number).Select((t, i) => new PlayerSubtitle(i, t.Label, t.Language, t.Format, $"/api/library/episodes/{id}/subtitles/{i}")),
            DanmakuSources.Find(file).Select(source => new PlayerDanmaku(source.Label, source.Format, $"/api/library/episodes/{id}/danmaku/{source.Index}")),
            OnlineDanmaku.Configured(store.Query(s => s.Settings.Library)) ? $"/api/library/episodes/{id}/danmaku/online" : null,
            previous?.Id, next?.Id,
            list.Select(e => LibraryViews.EpisodeItem(e, series.Metadata, progress)));
    }

    private (LibrarySeries Series, List<LibraryEpisode> Episodes) Series(string seriesId) => library.Query(s =>
        (s.Series.FirstOrDefault(x => x.Id == seriesId) ?? throw new FileNotFoundException("作品不存在或已被移除"),
         LibraryViews.Ordered(s.Episodes.Where(e => e.SeriesId == seriesId)).ToList()));

    private Dictionary<string, PlaybackProgress> Progress(IEnumerable<LibraryEpisode> episodes) => playback.Query(p =>
        episodes.Where(e => p.Episodes.ContainsKey(e.Id)).ToDictionary(e => e.Id, e => p.Episodes[e.Id]));

    public string Subtitle(string id, int index)
    {
        var (episode, file) = Resolve(id);
        var tracks = Subtitles.Find(file, episode.Number);
        if (index < 0 || index >= tracks.Count) throw new FileNotFoundException("字幕不存在");
        // Subtitles are found beside the video or in a Subs folder below it.
        var path = Validation.LocalFile(Path.GetDirectoryName(file)!, tracks[index].Path);
        if (new FileInfo(path).Length > Subtitles.SizeLimit) throw new ArgumentException("字幕文件超过 10 MB");
        return Subtitles.ToVtt(File.ReadAllBytes(path), Path.GetExtension(path));
    }

    public Task<string> Danmaku(string id, int index, CancellationToken ct) => DanmakuSources.Read(Resolve(id).File, index, ct);

    /// <summary>
    /// Past 90 % (the credits) counts as watched. A watched episode stays watched when replayed; only marking it
    /// unwatched clears that.
    /// </summary>
    public PlaybackProgress Save(string id, double position, double duration, bool? watched)
    {
        if (!double.IsFinite(position) || !double.IsFinite(duration) || position < 0 || duration < 0 || duration > 7 * 86400) throw new ArgumentException("播放进度无效");
        if (!library.Query(s => s.Episodes.Any(e => e.Id == id))) throw new FileNotFoundException("视频不存在或已被移除");
        if (duration > 0) position = Math.Min(position, duration);
        PlaybackProgress? saved = null;
        playback.Update(p =>
        {
            var old = p.Episodes.GetValueOrDefault(id);
            var done = watched ?? (old?.Watched == true || (duration > 0 && position >= duration * 0.9));
            p.Episodes[id] = saved = new(position, duration > 0 ? duration : old?.Duration ?? 0, done, DateTimeOffset.UtcNow);
        });
        return saved!;
    }

    public void Mark(string id, bool watched)
    {
        if (!library.Query(s => s.Episodes.Any(e => e.Id == id))) throw new FileNotFoundException("视频不存在或已被移除");
        Mark([id], watched);
    }

    /// <summary>Marks a whole work, e.g. one already watched elsewhere. Extras (OP / ED / menus) are left alone.</summary>
    public int MarkSeries(string seriesId, bool watched)
    {
        var ids = Series(seriesId).Episodes.Where(e => e.Kind != LibraryEpisodeKind.Extra).Select(e => e.Id).ToList();
        Mark(ids, watched);
        return ids.Count;
    }

    private void Mark(IReadOnlyCollection<string> ids, bool watched)
    {
        var now = DateTimeOffset.UtcNow;
        playback.Update(p =>
        {
            // Unwatched episodes have no entry, so they do not count as recently played.
            foreach (var id in ids)
                if (watched) p.Episodes[id] = new(0, p.Episodes.GetValueOrDefault(id)?.Duration ?? 0, true, now);
                else p.Episodes.Remove(id);
        });
    }

    public MediaLinkView Link(string id)
    {
        var (episode, file) = Resolve(id);
        return new(MediaUrl(episode.Id, file), DateTimeOffset.UtcNow + MediaLinks.Lifetime);
    }

    /// <summary>Signed links for a whole work, for an M3U playlist in an external player.</summary>
    public SeriesLinksView SeriesLinks(string seriesId)
    {
        var (series, list) = Series(seriesId);
        var folders = Folders();
        var items = new List<EpisodeLinkView>();
        foreach (var episode in list)
        {
            string file;
            try { file = Locate(episode, folders); }
            catch (Exception ex) when (ex is FileNotFoundException or ArgumentException) { continue; }
            var item = LibraryViews.EpisodeInfo(series.Metadata, episode);
            items.Add(new(episode.Id, episode.Number, episode.Kind, item == null ? "" : item.NameCn.Length > 0 ? item.NameCn : item.Name, Path.GetFileName(file), MediaUrl(episode.Id, file)));
        }
        return new(series.Id, LibraryViews.DisplayTitle(series), series.Season, DateTimeOffset.UtcNow + MediaLinks.Lifetime, items);
    }

    // The file name only makes the link readable in players; the token alone selects the video.
    private string MediaUrl(string id, string file) => "/media/" + links.Token(id) + "/" + Uri.EscapeDataString(Path.GetFileName(file));

    /// <summary>The file a signed link points to, or null when the link is invalid, expired or revoked, or the file is gone.</summary>
    public string? Open(string token)
    {
        if (links.EpisodeId(token) is not { } id) return null;
        try { return Resolve(id).File; }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException) { return null; }
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".mov" => "video/quicktime",
        ".ts" or ".m2ts" => "video/mp2t",
        ".avi" => "video/x-msvideo",
        ".flv" => "video/x-flv",
        ".wmv" => "video/x-ms-wmv",
        ".rmvb" => "application/vnd.rn-realmedia-vbr",
        _ => "application/octet-stream"
    };
}

public sealed record PlayerView(LibraryEpisodeView Episode, PlayerSeries Series, string Stream, string Type, IEnumerable<PlayerSubtitle> Subtitles,
    IEnumerable<PlayerDanmaku> Danmaku, string? OnlineDanmaku, string? Previous, string? Next, IEnumerable<LibraryEpisodeView> Episodes);
public sealed record PlayerSeries(string Id, string Title, int Season, LibraryCategory Category, string Poster);
public sealed record PlayerSubtitle(int Index, string Label, string Language, string Format, string Url);
public sealed record PlayerDanmaku(string Label, string Format, string Url);
/// <summary>A signed address an external player can open without the login cookie.</summary>
public sealed record MediaLinkView(string Url, DateTimeOffset ExpiresAt);
public sealed record SeriesLinksView(string Id, string Title, int Season, DateTimeOffset ExpiresAt, List<EpisodeLinkView> Episodes);
public sealed record EpisodeLinkView(string EpisodeId, double? Number, LibraryEpisodeKind Kind, string Title, string Name, string Url);
