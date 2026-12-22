using System.Diagnostics;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

public sealed record MikanSiteStatus(string Url, bool Available, long? ElapsedMs, string? Error);

/// <summary>
/// Picks the Mikan site every request uses: the first configured site that answers through the proxy.
/// Sites are only checked in the background: when the server starts, after the sites or the proxy change, and from the
/// settings page. Requests never start a check; they use its result.
/// </summary>
public sealed class MikanSites(StateStore store, HttpGateway http) : IHostedService
{
    /// <summary>Official addresses; links to them are treated as Mikan links even when they are not in the list.</summary>
    private static readonly string[] KnownHosts = ["mikanani.me", "mikanime.tv", "mikanani.tv"];
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    private readonly object gate = new();
    private Task<string>? check;
    private int generation;
    private string checkedFor = "";
    private DateTimeOffset? checkedAt;
    private List<MikanSiteStatus> results = [];

    // Registered before the other background services, so the first subscription check and library scan find it under way.
    Task IHostedService.StartAsync(CancellationToken cancellationToken)
    {
        Recheck();
        return Task.CompletedTask;
    }

    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The site in use. Requests never start a check: they take the result of the last one, waiting only while one is
    /// running (just after startup or a settings change, at most about 10 seconds). Before any check, the first configured site.
    /// </summary>
    public async Task<string> Root(CancellationToken ct = default)
    {
        Task<string>? current;
        lock (gate) current = check;
        return current == null ? Preferred(store.Query(s => s.Settings)) : await current.WaitAsync(ct);
    }

    /// <summary>All configured sites, the one in use first: the order in which torrent downloads fail over.</summary>
    public async Task<List<string>> Ordered(CancellationToken ct = default)
    {
        var active = await Root(ct);
        return [active, .. store.Query(s => s.Settings.MikanSites).Where(s => !s.Equals(active, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Starts checking the sites in the background. With <paramref name="onlyIfChanged"/>, nothing is done when the sites and the proxy are those last checked.</summary>
    public Task<string> Recheck(bool onlyIfChanged = false)
    {
        var settings = store.Query(s => s.Settings);
        var key = string.Join('\n', settings.MikanSites) + "\n" + settings.ProxyUrl;
        lock (gate)
        {
            if (onlyIfChanged && check != null && key == checkedFor) return check;
            checkedFor = key;
            return check = Run(settings, ++generation);
        }
    }

    public SitesStatus Status()
    {
        lock (gate)
            return new(check is { IsCompletedSuccessfully: true } done ? done.Result : null, check is { IsCompleted: false }, checkedAt, results);
    }

    /// <summary>The site in use (null until the first check finishes) and each site's last result.</summary>
    public sealed record SitesStatus(string? Active, bool Checking, DateTimeOffset? CheckedAt, List<MikanSiteStatus> Sites);

    /// <summary>A link to any configured or official Mikan site.</summary>
    public static bool IsMikan(Uri uri, WebSettings settings) => uri.Scheme is "http" or "https"
        && (KnownHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
            || settings.MikanSites.Any(s => Uri.TryCreate(s, UriKind.Absolute, out var site) && uri.Authority.Equals(site.Authority, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The same path and query on another Mikan site.</summary>
    public static Uri Move(Uri uri, string site) => new UriBuilder(site) { Path = uri.AbsolutePath, Query = uri.Query, Fragment = "" }.Uri;

    private static string Preferred(WebSettings settings) => settings.MikanSites.FirstOrDefault() ?? WebSettings.DefaultMikanSites[0];

    /// <summary>Started under the lock. A check that a newer one replaced neither reports nor logs, even if it finishes last.</summary>
    private async Task<string> Run(WebSettings settings, int number)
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
        // Any failure only means the site is not usable; a check must always finish with a result.
        catch (Exception ex)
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
