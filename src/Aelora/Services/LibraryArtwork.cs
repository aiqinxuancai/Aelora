using System.Text.RegularExpressions;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>Posters ("{id}.ext") and background images ("{id}-fanart.ext") cached for the works in the library.</summary>
public sealed class LibraryArtwork(LibraryStore library, HttpGateway http, ILogger<LibraryArtwork> logger)
{
    private const int ImageLimit = 10 * 1024 * 1024;

    /// <summary>Poster files are named after the series ID, so serving one needs no index read.</summary>
    public string FanartPath(string id)
    {
        if (!Regex.IsMatch(id, "^[0-9a-f]{16}$")) throw new FileNotFoundException("背景图不存在");
        return Directory.EnumerateFiles(library.PosterDirectory, id + "-fanart.*").FirstOrDefault(p => !p.EndsWith(".tmp", StringComparison.Ordinal))
            ?? throw new FileNotFoundException("背景图不存在");
    }

    public string PosterPath(string id)
    {
        if (!Regex.IsMatch(id, "^[0-9a-f]{16}$")) throw new FileNotFoundException("海报不存在");
        return Directory.EnumerateFiles(library.PosterDirectory, id + ".*").FirstOrDefault(p => !p.EndsWith(".tmp", StringComparison.Ordinal))
            ?? throw new FileNotFoundException("海报不存在");
    }

    /// <summary>Downloads the poster and the background image the metadata points to, and records their file names in it.</summary>
    public async Task<LibraryMetadata> Fetch(string id, LibraryMetadata metadata, CancellationToken ct, bool untrusted = false)
    {
        // Addresses the AI agent found on the web may point anywhere, so they are fetched from public addresses only.
        untrusted |= metadata.Source == "ai";
        if (metadata.PosterUrl.Length > 0 && await Download(id, "", metadata.PosterUrl, untrusted, ct) is { } poster) metadata = metadata with { PosterFile = poster };
        if (metadata.FanartUrl.Length > 0 && await Download(id, "-fanart", metadata.FanartUrl, untrusted, ct) is { } fanart) metadata = metadata with { FanartFile = fanart };
        return metadata;
    }

    /// <summary>
    /// Posters cached before the switch to 400 px covers (Bangumi /r/800/, TMDB w500) are replaced once by the smaller size,
    /// which looks smoother on screen. Only the image is fetched again.
    /// </summary>
    public async Task UpgradePosters(CancellationToken ct)
    {
        var stale = library.Read().Series.Where(s => s.Metadata is { PosterFile.Length: > 0 } m && LargePoster(m.PosterUrl)).Select(s => (s.Id, s.Metadata!)).ToList();
        foreach (var (id, metadata) in stale)
        {
            var smaller = metadata with { PosterUrl = metadata.PosterUrl.Replace("/r/800/", "/r/400/").Replace("/t/p/w500/", "/t/p/w342/"), PosterFile = "" };
            var updated = await Fetch(id, smaller, ct);
            if (updated.PosterFile.Length == 0) continue;
            library.Update(l =>
            {
                if (l.Series.FirstOrDefault(s => s.Id == id) is { Metadata: { } current } series && current.SourceId == metadata.SourceId && current.Source == metadata.Source)
                    series.Metadata = current with { PosterUrl = updated.PosterUrl, PosterFile = updated.PosterFile, UpdatedAt = DateTimeOffset.UtcNow };
            });
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    private static bool LargePoster(string url) => url.Contains("lain.bgm.tv/r/800/", StringComparison.Ordinal) || url.Contains("image.tmdb.org/t/p/w500/", StringComparison.Ordinal);

    /// <summary>Deletes the images of works no longer in the library.</summary>
    public void RemoveStale(LibraryState state)
    {
        var ids = state.Series.Select(s => s.Id).ToHashSet();
        foreach (var file in Directory.EnumerateFiles(library.PosterDirectory))
        {
            var name = Path.GetFileName(file);
            // "{id}.ext" and "{id}-fanart.ext": the ID is the first 16 characters.
            if (name.Length < 16 || !ids.Contains(name[..16])) try { File.Delete(file); } catch (IOException) { }
        }
    }

    private async Task<string?> Download(string id, string suffix, string url, bool untrusted, CancellationToken ct)
    {
        try
        {
            var bytes = untrusted ? await WebFetchService.Shared.DownloadAsync(url, ImageLimit, ct) : await http.GetBytesAsync(url, ImageLimit, ct, useProxy: false);
            var extension = ImageExtension(bytes) ?? throw new InvalidDataException("图片不是 JPEG、PNG、WebP 或 GIF");
            var target = Path.Combine(library.PosterDirectory, id + suffix + extension);
            await File.WriteAllBytesAsync(target + ".tmp", bytes, ct);
            AtomicFile.Replace(target + ".tmp", target);
            foreach (var stale in Directory.EnumerateFiles(library.PosterDirectory, id + suffix + ".*").Where(p => p != target)) File.Delete(stale);
            return Path.GetFileName(target);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Metadata is useful without artwork; refreshing the work retries the download.
            logger.LogInformation(ex, "图片下载失败 {Url}", url);
            return null;
        }
    }

    /// <summary>Raster formats only: SVG can carry script and is never stored.</summary>
    public static string? ImageExtension(ReadOnlySpan<byte> data) => data switch
    {
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => ".png",
        [0x47, 0x49, 0x46, 0x38, ..] => ".gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => ".webp",
        _ => null
    };

    public static string ContentType(string path) => Path.GetExtension(path) switch
    {
        ".jpg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", _ => "application/octet-stream"
    };
}
