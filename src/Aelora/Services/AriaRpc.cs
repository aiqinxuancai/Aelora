using System.Text.Json.Nodes;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <param name="mikan">Orders Mikan sites for torrent downloads; without it the configured order is used.</param>
public sealed class AriaRpc(StateStore store, HttpGateway http, MikanSites? mikan = null)
{
    private readonly TorrentDownloadService torrents = new(http);
    private readonly SemaphoreSlim retryGate = new(1);
    private readonly Dictionary<string, string> retried = [];
    public async Task<string> Retry(string gid, string? nodeId, CancellationToken ct)
    {
        var node = Node(nodeId);
        await retryGate.WaitAsync(ct);
        try
        {
            var key = node.Id + ":" + gid;
            if (retried.TryGetValue(key, out var existing)) return existing;
            var task = await Call("tellStatus", [gid], node.Id, ct);
            if (task["status"]?.ToString() != "error") throw new ArgumentException("仅出错的任务可以重试");
            var (urls, options) = DownloadRetry.Source(task);
            try
            {
                if (await Call("getOption", [gid], node.Id, ct) is JsonObject saved)
                    foreach (var option in new[] { "header", "referer", "user-agent", "all-proxy", "http-user", "http-passwd", "ftp-user", "ftp-passwd", "max-download-limit", "max-upload-limit", "split", "max-connection-per-server", "bt-tracker" })
                        if (saved[option] is { } value) options[option] = value.ToString();
            }
            catch (InvalidOperationException) { } // aria2 may discard options for stopped tasks.
            var torrent = await Prefetch(urls[0], hasTorrentType: false, ct);
            var newGid = await Submit(urls, options, node.Id, torrent, ct);
            retried[key] = newGid;
            if (retried.Count > 2000) retried.Remove(retried.Keys.First());
            Track(node.Id, newGid, urls[0]);
            try { await Call("removeDownloadResult", [gid], node.Id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { store.Log("任务已重试，但旧错误记录未能清理：" + gid, "warning"); }
            store.Log($"任务已重试：{gid} → {newGid}", "success");
            return newGid;
        }
        finally { retryGate.Release(); }
    }

    public AriaNode Node(string? id = null)
    {
        return store.Query(s => s.Nodes.FirstOrDefault(n => n.Id == (id ?? s.SelectedNodeId))) ?? throw new ArgumentException("节点不存在");
    }

    public async Task<JsonNode> Call(string method, object?[]? args = null, string? nodeId = null, CancellationToken ct = default)
    {
        var node = Node(nodeId);
        var parameters = new List<object?>();
        if (!string.IsNullOrEmpty(node.Secret)) parameters.Add("token:" + node.Secret);
        parameters.AddRange(args ?? []);
        using var client = http.Create(false, 20);
        // aria2's HTTP RPC server requires Content-Length; JsonContent streams chunked bodies.
        var payload = System.Text.Json.JsonSerializer.Serialize(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString("N"), method = "aria2." + method, @params = parameters });
        using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Validation.HttpUrl(node.Url), content, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidDataException("RPC 返回为空");
        if (json["error"] is { } error) throw new InvalidOperationException(error["message"]?.ToString() ?? "RPC 错误");
        return json["result"]?.DeepClone() ?? JsonValue.Create("")!;
    }

    // What the download list uses. Leaves out piece bitfields and the like, which grow with each torrent and are polled
    // every few seconds for up to 2000 tasks; the detail view asks for the full status itself.
    private static readonly string[] ListKeys = ["gid", "status", "totalLength", "completedLength", "downloadSpeed", "uploadSpeed", "errorCode", "errorMessage", "files", "bittorrent", "infoHash"];

    public async Task<TaskSnapshot> Snapshot(string? nodeId, CancellationToken ct)
    {
        var id = Node(nodeId).Id;
        var queries = new[] { Call("getGlobalStat", nodeId: id, ct: ct), Call("tellActive", [ListKeys], id, ct), Call("tellWaiting", [0, 1000, ListKeys], id, ct), Call("tellStopped", [0, 1000, ListKeys], id, ct) };
        var data = await Task.WhenAll(queries);
        return new(id, data[0], data[1], data[2], data[3]);
    }

    internal async Task<JsonObject[]> SubscriptionTasks(string nodeId, CancellationToken ct)
    {
        string[] fields = ["gid", "status", "dir", "infoHash", "followedBy", "following"];
        string[] stoppedFields = nodeId == "local" ? [.. fields, "files"] : fields;
        var results = await Task.WhenAll(
            Call("tellActive", [fields], nodeId, ct),
            Call("tellWaiting", [0, 1000, fields], nodeId, ct),
            Call("tellStopped", [0, 1000, stoppedFields], nodeId, ct));
        return results.SelectMany(x => x.AsArray()).OfType<JsonObject>().ToArray();
    }

    public async Task<string> Add(string uri, string? directory, string? nodeId = null, Dictionary<string, string>? options = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https" or "ftp" or "magnet")) throw new ArgumentException("不支持的下载链接");
        var node = Node(nodeId);
        options ??= [];
        var dir = string.IsNullOrWhiteSpace(directory) ? (node.Id == "local" ? store.Query(s => s.Settings.DownloadDirectory) : node.DownloadDirectory) : directory;
        if (!string.IsNullOrWhiteSpace(dir)) options["dir"] = dir;
        var torrent = await Prefetch(uri, hasTorrentType: false, ct);
        var gid = await Submit([uri], options, node.Id, torrent, ct);
        Track(node.Id, gid, uri);
        return gid;
    }

    internal async Task<PrefetchedTorrent?> Prefetch(string url, bool hasTorrentType, CancellationToken ct)
    {
        var settings = store.Query(s => s.Settings);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || !TorrentDownloadService.Matches(source, settings, hasTorrentType))
            return null;
        var isMikan = TorrentDownloadService.IsMikan(source, settings, hasTorrentType);
        IReadOnlyList<string>? mikanSites = null;
        if (isMikan) mikanSites = mikan == null ? settings.MikanSites : await mikan.Ordered(ct);
        try { return await torrents.Fetch(source, mikanSites, ct); }
        catch (TorrentPrefetchException ex) when (ex.Unreachable && !isMikan)
        {
            // The download node may still reach a site the Web server cannot.
            store.Log("服务端预取种子失败，已交由下载节点直接下载：" + source.Authority, "warning", ex.Message);
            return null;
        }
    }

    internal Task<string> SubmitSubscription(string url, string directory, string nodeId, PrefetchedTorrent? torrent, CancellationToken ct) =>
        Submit([url], string.IsNullOrWhiteSpace(directory) ? [] : new() { ["dir"] = directory }, nodeId, torrent, ct);

    private async Task<string> Submit(string[] urls, Dictionary<string, string> options, string nodeId, PrefetchedTorrent? torrent, CancellationToken ct)
    {
        if (torrent != null)
        {
            // An old failed HTTP task's output name belongs to the torrent, not its payload.
            var torrentOptions = new Dictionary<string, string>(options);
            torrentOptions.Remove("out");
            if (torrent.Data is { } data)
                return (await Call("addTorrent", [Convert.ToBase64String(data), Array.Empty<string>(), torrentOptions], nodeId, ct)).ToString();
            if (torrent.Magnet is { } magnet)
                return (await Call("addUri", [new[] { magnet }, torrentOptions], nodeId, ct)).ToString();
        }
        return (await Call("addUri", [urls, options], nodeId, ct)).ToString();
    }

    public void Track(string nodeId, string gid, string name) => store.Update(s => Track(s, nodeId, gid, name));

    internal static void Track(AppState state, string nodeId, string gid, string name, string? subscriptionDirectory = null, string? infoHash = null)
    {
        state.Downloads.Add(new(nodeId, gid, name, DateTimeOffset.UtcNow)
        {
            SubscriptionDirectory = subscriptionDirectory,
            SubscriptionInfoHash = infoHash
        });
        if (state.Downloads.Count > 20000) state.Downloads.RemoveAll(x => x.Notified);
    }
}

public sealed record TaskSnapshot(string NodeId, JsonNode Stats, JsonNode Active, JsonNode Waiting, JsonNode Stopped);
