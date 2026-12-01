using System.Diagnostics;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;

namespace Aria2Fast.Web.Services;

public sealed record MikanSiteStatus(string Url, bool Available, long? ElapsedMs, string? Error);

/// <summary>
/// Picks the Mikan site every request uses: the first configured site that answers through the proxy.
/// Checked at startup, whenever the sites or the proxy change, and again when the site in use stops answering.
/// </summary>
public sealed class MikanSites(StateStore store, HttpGateway http)
{
    /// <summary>Official addresses; links to them are treated as Mikan links even when they are not in the list.</summary>
    private static readonly string[] KnownHosts = ["mikanani.me", "mikanime.tv", "mikanani.tv"];
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);
    private readonly object gate = new();
    private Task<string>? check;
    private int generation;
    private string checkedFor = "";
    private DateTimeOffset? checkedAt;
    private List<MikanSiteStatus> results = [];

    /// <summary>The site in use. The first call (and the first after a settings change) waits for the check, at most about 10 seconds.</summary>
    public Task<string> Root(CancellationToken ct = default)
    {
        var settings = store.Read().Settings;
        var key = string.Join('\n', settings.MikanSites) + "\n" + settings.ProxyUrl;
        lock (gate)
        {
            if (check == null || checkedFor != key) { checkedFor = key; check = Start(settings); }
            return check.WaitAsync(ct);
        }
    }

    /// <summary>All configured sites, the one in use first: the order to try when a request may fail over.</summary>
    public async Task<List<string>> Ordered(CancellationToken ct = default)
    {
        var active = await Root(ct);
        return [active, .. store.Read().Settings.MikanSites.Where(s => !s.Equals(active, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Checks every site again now, for the settings page.</summary>
    public async Task<object> Recheck(CancellationToken ct)
    {
        await Root(ct);
        lock (gate) check = Start(store.Read().Settings);
        await Root(ct);
        return Status();
    }

    public object Status()
    {
        lock (gate)
            return new
            {
                active = check is { IsCompletedSuccessfully: true } done ? done.Result : null,
                checking = check is { IsCompleted: false },
                checkedAt,
                sites = results,
            };
    }

    /// <summary>
    /// Runs a request against the site in use. When the site cannot be reached, the sites are checked again
    /// (at most every 30 seconds) and the request is retried once on the newly chosen site.
    /// </summary>
    public async Task<T> Use<T>(Func<string, Task<T>> request, CancellationToken ct)
    {
        var root = await Root(ct);
        try { return await request(root); }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsConnectionFailure(ex))
        {
            Task<string> next;
            lock (gate)
            {
                if (check is { IsCompletedSuccessfully: true } done && done.Result == root && DateTimeOffset.UtcNow - checkedAt > RecheckInterval)
                    check = Start(store.Read().Settings);
                next = check!;
            }
            var other = await next.WaitAsync(ct);
            if (other == root) throw;
            return await request(other);
        }
    }

    /// <summary>A link to any configured or official Mikan site.</summary>
    public static bool IsMikan(Uri uri, WebSettings settings) => uri.Scheme is "http" or "https"
        && (KnownHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
            || settings.MikanSites.Any(s => Uri.TryCreate(s, UriKind.Absolute, out var site) && uri.Authority.Equals(site.Authority, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The same path and query on another Mikan site.</summary>
    public static Uri Move(Uri uri, string site) => new UriBuilder(site) { Path = uri.AbsolutePath, Query = uri.Query, Fragment = "" }.Uri;

    /// <summary>The site could not be reached at all, as opposed to answering with an error.</summary>
    public static bool IsConnectionFailure(Exception ex) => ex is HttpRequestException { StatusCode: null } or OperationCanceledException or IOException;

    /// <summary>Called under the lock. A check that a newer one replaced neither reports nor logs, even if it finishes last.</summary>
    private Task<string> Start(WebSettings settings) => Check(settings, ++generation);

    private async Task<string> Check(WebSettings settings, int number)
    {
        var sites = settings.MikanSites.Count > 0 ? settings.MikanSites : [.. WebSettings.DefaultMikanSites];
        var checks = await Task.WhenAll(sites.Select(CheckOne));
        var chosen = checks.FirstOrDefault(c => c.Available)?.Url ?? sites[0];
        lock (gate)
        {
            if (number != generation) return chosen;
            results = [.. checks];
            checkedAt = DateTimeOffset.UtcNow;
        }
        if (!checks.Any(c => c.Available))
            store.Log("所有 Mikan 站点都无法访问，暂时使用 " + chosen, "warning", string.Join("\n", checks.Select(c => c.Url + "：" + c.Error)));
        else if (chosen != sites[0])
            store.Log("Mikan 站点 " + sites[0] + " 无法访问，已改用 " + chosen, "warning", checks[0].Error);
        return chosen;
    }

    private async Task<MikanSiteStatus> CheckOne(string site)
    {
        var timer = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(CheckTimeout);
        try
        {
            // Only the page title is read: enough to tell Mikan from a block page or a captive portal.
            var head = await http.GetTextUntilAsync(site + "/", "</title>", timeout.Token);
            return head.Contains("Mikan", StringComparison.OrdinalIgnoreCase)
                ? new(site, true, timer.ElapsedMilliseconds, null)
                : new(site, false, null, "返回的不是 Mikan 页面");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or ArgumentException)
        {
            return new(site, false, null, ex switch
            {
                OperationCanceledException => "连接超时",
                HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
                _ => ex.Message,
            });
        }
    }
}
