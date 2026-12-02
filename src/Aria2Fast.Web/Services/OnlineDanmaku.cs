using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Microsoft.Extensions.Caching.Memory;

namespace Aria2Fast.Web.Services;

/// <summary>Fetches on demand from the configured DandanPlay PC library and caches the result per video.</summary>
public sealed class OnlineDanmaku(StateStore store, LibraryStore library, DandanPlayClient client, IMemoryCache memory, IHostApplicationLifetime lifetime)
{
    private static readonly TimeSpan CommentsAge = TimeSpan.FromHours(2);
    private static readonly TimeSpan LibraryAge = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly SemaphoreSlim libraryGate = new(1);
    private readonly ConcurrentDictionary<(string Id, CacheIdentity Identity), Lazy<Task<string>>> fetching = new();

    private sealed record CacheIdentity(string ServerKey, long Length, DateTime Modified);
    private sealed record CachedDanmaku(CacheIdentity Identity, DateTimeOffset FetchedAt, string Xml);

    internal static bool Configured(LibrarySettings settings) => settings.AutoDanmaku && !string.IsNullOrWhiteSpace(settings.DanmakuServer);

    internal static void Validate(LibrarySettings settings)
    {
        settings.DanmakuServer = settings.DanmakuServer?.Trim() ?? "";
        settings.DanmakuToken = settings.DanmakuToken?.Trim() ?? "";
        if (settings.DanmakuServer.Length > 0) settings.DanmakuServer = Server(settings.DanmakuServer).AbsoluteUri;
        if (settings.AutoDanmaku && settings.DanmakuServer.Length == 0) throw new ArgumentException("请填写弹弹play PC 远程访问地址");
        if (settings.DanmakuToken.Length > 512 || settings.DanmakuToken.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("弹弹play PC API 密钥格式无效");
    }

    private static Uri Server(string value)
    {
        var uri = Validation.HttpUrl(value);
        if (value.Contains('?') || value.Contains('#')) throw new ArgumentException("弹弹play PC 地址不能包含查询参数或片段");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    public async Task<string> Fetch(LibraryEpisode episode, string file, CancellationToken ct)
    {
        var settings = store.Read().Settings.Library;
        if (!Configured(settings)) throw new FileNotFoundException("在线弹幕尚未启用");
        var server = Server(settings.DanmakuServer);
        var token = settings.DanmakuToken;
        var video = new FileInfo(file);
        var serverKey = LibraryScanner.Hash(server.AbsoluteUri + "\n" + token);
        var identity = new CacheIdentity(serverKey, video.Length, video.LastWriteTimeUtc);
        var key = (episode.Id, identity);
        var work = fetching.GetOrAdd(key, _ => new Lazy<Task<string>>(async () =>
        {
            try { return await Get(episode.Id, video.Name, identity, server, token, lifetime.ApplicationStopping); }
            finally { fetching.TryRemove(key, out var _); }
        }));
        return await work.Value.WaitAsync(ct);
    }

    private async Task<string> Get(string episodeId, string name, CacheIdentity identity, Uri server, string token, CancellationToken ct)
    {
        // Reuse the per-video cache folder so library scans discard the cache when the video is gone.
        var folder = Path.Combine(library.MediaDirectory, episodeId);
        var path = Path.Combine(folder, "dandanplay.json");
        if (ReadCache(path, identity) is { } hit) return hit;

        var catalogue = await GetLibrary(server, token, identity.ServerKey, ct);
        var matches = catalogue.Where(v => v.Size == identity.Length && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(v => v.Id).Take(2).ToList();
        if (matches.Count == 0) throw new FileNotFoundException("弹弹play PC 媒体库中没有找到同名且大小一致的视频");
        if (matches.Count > 1) throw new FileNotFoundException("弹弹play PC 媒体库中有多条同名同大小记录，无法确定弹幕来源");
        var xml = await client.Comments(server, token, matches[0].Id, ct);
        try
        {
            Directory.CreateDirectory(folder);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new CachedDanmaku(identity, DateTimeOffset.UtcNow, xml), CacheJson), ct);
                AtomicFile.Replace(temporary, path);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return xml;
    }

    private async Task<List<DandanPlayClient.Video>> GetLibrary(Uri server, string token, string serverKey, CancellationToken ct)
    {
        var cacheKey = (typeof(OnlineDanmaku), serverKey);
        await libraryGate.WaitAsync(ct);
        try
        {
            if (memory.TryGetValue(cacheKey, out List<DandanPlayClient.Video>? cached) && cached != null) return cached;
            return memory.Set(cacheKey, await client.Library(server, token, ct), LibraryAge);
        }
        finally { libraryGate.Release(); }
    }

    private static string? ReadCache(string path, CacheIdentity identity)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 64 * 1024 * 1024) return null;
            var cached = JsonSerializer.Deserialize<CachedDanmaku>(File.ReadAllText(path), CacheJson);
            return cached?.Identity == identity && cached.FetchedAt > DateTimeOffset.UtcNow - CommentsAge ? cached.Xml : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}
