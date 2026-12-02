using System.Security.Cryptography;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace Aria2Fast.Web.Services;

/// <summary>A prefetched download: torrent bytes, or the magnet link the site redirected to.</summary>
public sealed record PrefetchedTorrent(byte[]? Data, string? Magnet, string? InfoHash = null);

/// <summary>Raised when every candidate site failed. <see cref="Unreachable"/> means no site could be connected to at all.</summary>
public sealed class TorrentPrefetchException(string message, bool unreachable) : InvalidOperationException(message)
{
    public bool Unreachable { get; } = unreachable;
}

/// <summary>Fetches torrents on the server through ProxyUrl, follows redirects to magnet links and rejects error pages before aria2 sees them.</summary>
public sealed class TorrentDownloadService(HttpGateway http)
{
    public const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxRedirects = 5;

    public static bool IsMikan(Uri uri, WebSettings settings, bool hasTorrentType = false) =>
        IsTorrent(uri, hasTorrentType) && MikanSites.IsMikan(uri, settings);

    /// <summary>Mikan torrents are always prefetched. Other torrent and Torznab links follow the ProxyTorrentDownloads switch.</summary>
    public static bool Matches(Uri uri, WebSettings settings, bool hasTorrentType = false) => uri.Scheme is "http" or "https"
        && (IsMikan(uri, settings, hasTorrentType) || (settings.ProxyTorrentDownloads
            && (IsTorrent(uri, hasTorrentType) || settings.AnimeSources.Torznab.Any(e => SameSite(uri, e.Url)))));

    private static bool IsTorrent(Uri uri, bool hasTorrentType) => hasTorrentType || uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

    private static bool SameSite(Uri uri, string? site) =>
        !string.IsNullOrWhiteSpace(site) && Uri.TryCreate(site, UriKind.Absolute, out var other) && uri.Authority.Equals(other.Authority, StringComparison.OrdinalIgnoreCase);

    /// <param name="mikanSites">For Mikan torrents: the sites to try in order, the one in use first. The torrent's own site is tried last.</param>
    public async Task<PrefetchedTorrent> Fetch(Uri source, IReadOnlyList<string>? mikanSites, CancellationToken ct)
    {
        var urls = mikanSites == null ? [source] : mikanSites.Select(site => MikanSites.Move(source, site)).Append(source).Distinct().ToList();
        var failures = new List<string>();
        var unreachable = true;
        foreach (var url in urls)
        {
            try { return await FetchOne(url, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                // An HTTP status or invalid content means the site answered; only connection failures and timeouts count as unreachable.
                unreachable &= ex is OperationCanceledException or IOException || (ex is HttpRequestException { StatusCode: null });
                failures.Add($"{url.Authority}：{(ex is OperationCanceledException ? "下载超时" : ex.Message)}");
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new TorrentPrefetchException((urls.Count > 1 ? "种子下载失败（已尝试所有配置站点）：" : "种子下载失败：") + string.Join("；", failures), unreachable);
    }

    private async Task<PrefetchedTorrent> FetchOne(Uri url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var client = http.Create(timeoutSeconds: 20, allowRedirect: false);
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.TryGetValues("Location", out var values) && values.FirstOrDefault() is { Length: > 0 } location)
            {
                // Prowlarr, Jackett and several sites answer a download link with a redirect to the magnet link.
                if (location.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) return new(null, location, MagnetInfoHash(location));
                if (!Uri.TryCreate(url, location, out var next) || next.Scheme is not ("http" or "https")) throw new InvalidDataException("站点跳转到了不支持的地址");
                url = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("种子超过 16 MB 限制");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + count > MaxBytes) throw new InvalidDataException("种子超过 16 MB 限制");
                buffer.Write(chunk, 0, count);
            }
            var bytes = buffer.ToArray();
            return new(bytes, null, Validate(bytes));
        }
        throw new InvalidDataException("跳转次数过多");
    }

    internal static string? MagnetInfoHash(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "magnet") return null;
        const string prefix = "urn:btih:";
        foreach (var value in QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("xt"))
            if (value?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true && NormalizeInfoHash(value[prefix.Length..]) is { } hash)
                return hash;
        return null;
    }

    internal static string? NormalizeInfoHash(string? value)
    {
        if (value == null) return null;
        value = value.Trim();
        if (value.Length == 40) return value.All(Uri.IsHexDigit) ? value.ToUpperInvariant() : null;
        if (value.Length != 32) return null;

        Span<byte> bytes = stackalloc byte[20];
        var accumulator = 0;
        var bits = 0;
        var offset = 0;
        foreach (var symbol in value)
        {
            var digit = symbol switch
            {
                >= 'A' and <= 'Z' => symbol - 'A',
                >= 'a' and <= 'z' => symbol - 'a',
                >= '2' and <= '7' => symbol - '2' + 26,
                _ => -1,
            };
            if (digit < 0) return null;
            accumulator = (accumulator << 5) | digit;
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes[offset++] = (byte)(accumulator >> bits);
            accumulator &= (1 << bits) - 1;
        }
        return Convert.ToHexString(bytes);
    }

    // Validate the bencoded envelope and hash the exact encoded info dictionary.
    public static string Validate(byte[] data)
    {
        var position = 0;
        var infoStart = 0;
        var infoLength = 0;
        InvalidDataException Invalid() => new("返回内容不是有效种子，可能是站点错误页面或文件损坏");
        ReadOnlySpan<byte> ReadString()
        {
            var length = 0;
            var start = position;
            while (position < data.Length && data[position] is >= (byte)'0' and <= (byte)'9')
            {
                if (length > data.Length / 10) throw Invalid();
                length = length * 10 + data[position++] - '0';
            }
            if (position == start || position >= data.Length || data[position++] != ':' || length > data.Length - position) throw Invalid();
            var value = data.AsSpan(position, length);
            position += length;
            return value;
        }
        void ReadValue(int depth)
        {
            if (depth > 64 || position >= data.Length) throw Invalid();
            var kind = data[position];
            if (kind is >= (byte)'0' and <= (byte)'9') { ReadString(); return; }
            position++;
            if (kind == 'i')
            {
                if (position < data.Length && data[position] == '-') position++;
                var start = position;
                while (position < data.Length && data[position] is >= (byte)'0' and <= (byte)'9') position++;
                if (start == position || position >= data.Length || data[position++] != 'e') throw Invalid();
                return;
            }
            if (kind is not ((byte)'d') and not ((byte)'l')) throw Invalid();
            while (position < data.Length && data[position] != 'e')
            {
                var isInfo = false;
                if (kind == 'd')
                {
                    var key = ReadString();
                    isInfo = depth == 0 && key.SequenceEqual("info"u8);
                }
                var start = position;
                ReadValue(depth + 1);
                if (isInfo)
                {
                    infoStart = start;
                    infoLength = data[start] == 'd' ? position - start : 0;
                }
            }
            if (position >= data.Length || data[position++] != 'e') throw Invalid();
        }
        if (data.Length == 0 || data[0] != 'd') throw Invalid();
        ReadValue(0);
        if (infoLength == 0 || position != data.Length) throw Invalid();
        return Convert.ToHexString(SHA1.HashData(data.AsSpan(infoStart, infoLength)));
    }
}
