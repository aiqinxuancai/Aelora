using System.Net;
using System.Text;

namespace Aelora.Infrastructure;

public sealed class HttpGateway(StateStore store)
{
    /// <summary>
    /// The app proxy (ProxyUrl) is meant for subscriptions, Mikan, anime sources and torrent downloads. AI models, web search,
    /// notifications, Bangumi / TMDB metadata, updates and ffmpeg pass useProxy: false and connect directly (a system proxy still applies).
    /// </summary>
    public HttpClient Create(bool useProxy = true, int timeoutSeconds = 40, bool allowRedirect = true, bool useSystemProxy = true)
    {
        var proxy = useProxy ? store.Query(s => s.Settings.ProxyUrl) : "";
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = allowRedirect, UseProxy = useSystemProxy || proxy.Length > 0 };
        if (!string.IsNullOrWhiteSpace(proxy)) handler.Proxy = new WebProxy(Validation.HttpUrl(proxy));
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aelora/1.0");
        return client;
    }

    private const int TextLimit = 8 * 1024 * 1024;

    public async Task<string> GetTextAsync(string url, CancellationToken ct = default, bool useProxy = true) =>
        Encoding.UTF8.GetString(await GetBytesAsync(url, TextLimit, ct, useProxy: useProxy));

    /// <summary>Reads only up to the first occurrence of an ASCII marker (or the whole page if it never appears), for pages whose useful part precedes a large tail.</summary>
    public async Task<string> GetTextUntilAsync(string url, string marker, CancellationToken ct = default) =>
        Encoding.UTF8.GetString(await GetBytesAsync(url, TextLimit, ct, Encoding.ASCII.GetBytes(marker)));

    public async Task<byte[]> GetBytesAsync(string url, int limit, CancellationToken ct = default, byte[]? stopAt = null, bool useProxy = true)
    {
        using var client = Create(useProxy);
        using var response = await client.GetAsync(Validation.HttpUrl(url), HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + count > limit) throw new InvalidDataException($"远端内容超过 {limit / 1024 / 1024} MB 限制");
            // Search from just before the new chunk so a marker split across reads is still found.
            var from = stopAt == null ? 0 : (int)Math.Max(0, buffer.Length - stopAt.Length + 1);
            buffer.Write(bytes, 0, count);
            if (stopAt == null) continue;
            var index = buffer.GetBuffer().AsSpan(from, (int)buffer.Length - from).IndexOf(stopAt);
            if (index >= 0) return buffer.GetBuffer().AsSpan(0, from + index).ToArray();
        }
        return buffer.ToArray();
    }
}
