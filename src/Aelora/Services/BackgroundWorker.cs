using Aelora.Infrastructure;

namespace Aelora.Services;

public sealed class BackgroundWorker(StateStore store, SubscriptionService subscriptions, AriaRpc rpc, HttpGateway http, LibraryService library, SubscriptionDownloads subscriptionDownloads, AiService ai, ILogger<BackgroundWorker> logger) : BackgroundService
{
    private static readonly TimeSpan AiTitleTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AiTitlePause = TimeSpan.FromMinutes(2);
    // Push titles already decided, kept until every channel has sent so a retry neither asks the AI again nor changes the title.
    private readonly Dictionary<(string NodeId, string Gid), string> pushTitles = [];
    private DateTimeOffset aiTitlesPausedUntil;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCheck = DateTimeOffset.UtcNow.AddSeconds(8);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (DateTimeOffset.UtcNow >= nextCheck)
                {
                    await subscriptions.Check(ct: stoppingToken);
                    nextCheck = DateTimeOffset.UtcNow.AddMinutes(store.Query(s => s.Settings.SubscriptionIntervalMinutes));
                }
                await CheckCompletions(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "后台检查失败"); }
        }
    }

    private async Task CheckCompletions(CancellationToken ct)
    {
        // Runs every few seconds, so it reads the shared state rather than a copy; changes go through store.Update.
        var snapshot = store.Query(s => s);
        var pending = snapshot.Downloads.Where(x => !x.Notified).ToLookup(x => x.NodeId);
        var capture = SubscriptionDownloads.NeedsCapture(snapshot);
        var nodes = pending.Select(g => g.Key);
        if (capture && snapshot.Settings.LocalEnabled && !pending.Contains("local")) nodes = nodes.Append("local");
        foreach (var node in nodes)
        {
            try
            {
                var stopped = (await rpc.Call("tellStopped", [0, 1000], node, ct)).AsArray();
                if (capture && node == "local") subscriptionDownloads.Capture(snapshot, stopped);
                foreach (var download in pending[node])
                {
                    var task = stopped.FirstOrDefault(x => x?["gid"]?.ToString() == download.Gid && x?["status"]?.ToString() == "complete");
                    if (task == null) continue;
                    // Magnet metadata completes separately; follow the real content GID.
                    if (task["followedBy"] is System.Text.Json.Nodes.JsonArray children && children.Count > 0)
                    {
                        store.Update(s =>
                        {
                            s.Downloads.First(x => x.NodeId == download.NodeId && x.Gid == download.Gid).Notified = true;
                            foreach (var child in children)
                                if (!s.Downloads.Any(x => x.NodeId == download.NodeId && x.Gid == child!.ToString()))
                                    AriaRpc.Track(s, download.NodeId, child!.ToString(), download.Name, download.SubscriptionDirectory, download.SubscriptionInfoHash);
                        });
                        continue;
                    }
                    // Only the local node's files are readable by this server.
                    if (download.NodeId == "local") library.Completed(download.Gid, task);
                    if (download.SubscriptionDirectory != null && !download.SubscriptionCompleted)
                        store.Update(s =>
                        {
                            var record = s.Downloads.First(x => x.NodeId == download.NodeId && x.Gid == download.Gid);
                            record.SubscriptionDirectory = task["dir"]?.ToString() ?? record.SubscriptionDirectory;
                            record.SubscriptionInfoHash = TorrentDownloadService.NormalizeInfoHash(task["infoHash"]?.ToString()) ?? record.SubscriptionInfoHash;
                            record.SubscriptionCompleted = true;
                        });
                    var completion = DownloadCompletion.FromTask(task, download.Name);
                    var sent = true;
                    var link = download.NodeId == "local" ? library.PlayLink(task) : null;
                    var deer = snapshot.Settings.PushEnabled && !download.PushDeerNotified;
                    var bark = snapshot.Settings.BarkEnabled && !download.BarkNotified;
                    var pushed = (deer || bark) && snapshot.Settings.AiPushTitle ? await WithAiTitle(download, completion, ct) : completion;
                    if (deer) sent &= await NotifyCompletion(download, pushed, link, bark: false, ct);
                    if (bark) sent &= await NotifyCompletion(download, pushed, link, bark: true, ct);
                    if (!sent) continue;
                    pushTitles.Remove((download.NodeId, download.Gid));
                    store.Update(s => s.Downloads.First(x => x.NodeId == download.NodeId && x.Gid == download.Gid).Notified = true);
                    store.Log("下载完成：" + completion.Name, "success");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogDebug(ex, "节点完成检查失败 {Node}", node); }
        }
    }

    /// <summary>
    /// The completion named by the AI. When the AI is not set up, fails or is slow, the original name is pushed instead,
    /// and the AI is left alone for a while so it cannot hold up the completions behind this one.
    /// </summary>
    private async Task<DownloadCompletion> WithAiTitle(Models.DownloadRecord download, DownloadCompletion completion, CancellationToken ct)
    {
        var key = (download.NodeId, download.Gid);
        if (pushTitles.TryGetValue(key, out var title)) return completion with { Name = title };
        if (DateTimeOffset.UtcNow < aiTitlesPausedUntil) return completion;
        try { title = await AiTitle(completion, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            aiTitlesPausedUntil = DateTimeOffset.UtcNow + AiTitlePause;
            logger.LogWarning(ex, "AI 精简推送标题失败，使用原名称推送 {Name}", completion.Name);
            store.Log("AI 精简推送标题失败，已使用原名称推送：" + completion.Name, "warning", ex.Message);
            title = completion.Name;
        }
        pushTitles[key] = title;
        return completion with { Name = title };
    }

    /// <summary>Asks the selected AI for a short title such as "作品名 第05集".</summary>
    internal async Task<string> AiTitle(DownloadCompletion completion, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AiTitleTimeout);
        try { return await PushTitles.Suggest(completion.Name, completion.Files, completion.Folder, (prompt, instruction, token) => ai.Send(prompt, instruction, token), timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"AI 接口 {AiTitleTimeout.TotalSeconds:0} 秒内没有返回");
        }
    }

    public async Task Push(string title, string description, CancellationToken ct)
    {
        var settings = store.Query(s => s.Settings);
        if (string.IsNullOrWhiteSpace(settings.PushKey)) throw new ArgumentException("请设置 PushDeer Key");
        using var client = http.Create(useProxy: false);
        using var response = await client.PostAsync(Validation.HttpUrl(settings.PushEndpoint), new FormUrlEncodedContent(new Dictionary<string, string> { ["pushkey"] = settings.PushKey, ["text"] = title, ["desp"] = description, ["type"] = "text" }), ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>(ct);
        if (body?["code"]?.ToString() is { } code && code != "0") throw new InvalidOperationException("PushDeer 推送失败");
    }

    /// <summary>With a public address set, a finished video links to the player (Bark opens it on tap; PushDeer shows it in the text).</summary>
    private async Task<bool> NotifyCompletion(Models.DownloadRecord download, DownloadCompletion completion, string? link, bool bark, CancellationToken ct)
    {
        try
        {
            if (bark) await PushBark(completion.Name, completion.BarkBody(link), ct, link);
            else await Push(completion.PushDeerTitle, completion.PushDeerBody(link), ct);
            store.Update(s =>
            {
                var record = s.Downloads.First(x => x.NodeId == download.NodeId && x.Gid == download.Gid);
                if (bark) record.BarkNotified = true;
                else record.PushDeerNotified = true;
            });
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Provider} 下载完成推送失败，将重试", bark ? "Bark" : "PushDeer");
            return false;
        }
    }

    public async Task PushBark(string title, string description, CancellationToken ct, string? url = null)
    {
        var settings = store.Query(s => s.Settings);
        if (string.IsNullOrWhiteSpace(settings.BarkKey)) throw new ArgumentException("请设置 Bark 设备 Key");
        var endpoint = new UriBuilder(Validation.HttpUrl(settings.BarkEndpoint.Trim()));
        endpoint.Path = endpoint.Path.TrimEnd('/');
        if (!endpoint.Path.EndsWith("/push", StringComparison.OrdinalIgnoreCase)) endpoint.Path += "/push";
        using var client = http.Create(useProxy: false);
        var message = new Dictionary<string, string> { ["device_key"] = settings.BarkKey.Trim(), ["title"] = title, ["body"] = description, ["group"] = "Aelora" };
        if (url != null) message["url"] = url;
        using var response = await client.PostAsJsonAsync(endpoint.Uri, message, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>(ct);
        if (body?["code"]?.ToString() != "200") throw new InvalidOperationException("Bark 推送失败，请检查设备 Key 和接口地址");
    }
}
