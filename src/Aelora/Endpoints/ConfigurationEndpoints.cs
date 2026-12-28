using Aelora.Infrastructure;
using Aelora.Models;
using Aelora.Services;

namespace Aelora.Endpoints;

public static class ConfigurationEndpoints
{
    public sealed record DesktopToggle(bool Enabled);
    public sealed record DesktopFolder(string Target);
    public static void MapConfiguration(this RouteGroupBuilder api)
    {
        api.MapGet("/state", (HttpContext context, StateStore store, LocalAriaService local, SubscriptionService subs, DesktopService desktop, UpdateService updates, IConfiguration config) =>
        {
            var (nodes, selectedNodeId, settings, notices, trackers) = store.Query(s => (s.Nodes, s.SelectedNodeId, s.Settings, s.Notices, s.Trackers));
            return new { nodes, selectedNodeId, settings, notices, desktop = desktop.Status(DesktopLan.IsLocal(context.Connection.RemoteIpAddress)), local = new { local.Running, local.Error }, trackers, checking = subs.Checking, auth = AuthEndpoints.Status(store, config), update = updates.Status() };
        });
        api.MapGet("/desktop/lan", (DesktopService desktop) => desktop.RequireLan().RefreshAsync());
        api.MapPut("/desktop/lan", (DesktopToggle input, DesktopService desktop) => desktop.RequireLan().RefreshAsync(input.Enabled));
        api.MapPut("/desktop/autostart", (DesktopToggle input, DesktopService desktop) => { desktop.SetAutoStart(input.Enabled); return desktop.Status(); });
        api.MapPost("/desktop/shortcut", async (DesktopService desktop, CancellationToken ct) => new { path = await desktop.CreateShortcut(ct) });
        api.MapPost("/desktop/open-folder", (DesktopFolder input, DesktopService desktop) => new { path = desktop.OpenFolder(input.Target) });
        api.MapPost("/desktop/quit", (DesktopService desktop) => { desktop.RequestQuit(); return Results.Ok(new { ok = true }); });
        api.MapPut("/settings", async (WebSettings input, StateStore store, LocalAriaService local, AriaRpc rpc, LibraryService library, MikanSites mikan, CancellationToken ct) =>
        {
            if (input.SubscriptionIntervalMinutes is < 1 or > 1440 || input.LocalRpcPort is < 1024 or > 65535) throw new ArgumentException("轮询间隔或 RPC 端口无效");
            if (input.Library.ScanIntervalMinutes is < 5 or > 1440) throw new ArgumentException("媒体库扫描间隔应在 5 至 1440 分钟之间");
            input.Library.BangumiApiUrl = string.IsNullOrWhiteSpace(input.Library.BangumiApiUrl) ? LibrarySettings.DefaultBangumiApiUrl : input.Library.BangumiApiUrl.Trim();
            Validation.HttpUrl(input.Library.BangumiApiUrl);
            OnlineDanmaku.Validate(input.Library);
            Validation.Transcoding(input.Library);
            input.SearchProvider = string.IsNullOrWhiteSpace(input.SearchProvider) ? "keenable" : input.SearchProvider.Trim().ToLowerInvariant();
            if (input.SearchProvider != "none" && !ResearchSearchTools.All.Contains(input.SearchProvider)) throw new ArgumentException("不支持的网络搜索服务");
            input.KeenableApiKey = input.KeenableApiKey?.Trim() ?? "";
            input.DeepSeekApiKey = input.DeepSeekApiKey?.Trim() ?? "";
            input.FetchProvider = string.IsNullOrWhiteSpace(input.FetchProvider) ? "direct" : input.FetchProvider.Trim().ToLowerInvariant();
            if (input.FetchProvider is not ("direct" or "deepseek")) throw new ArgumentException("不支持的网页读取方式");
            input.MikanSites = Validation.MikanSites(input.MikanSites);
            Validation.HttpUrl(input.PushEndpoint);
            Validation.HttpUrl(input.BarkEndpoint);
            input.PublicUrl = input.PublicUrl?.Trim().TrimEnd('/') ?? "";
            if (input.PublicUrl.Length > 0 && (Validation.HttpUrl(input.PublicUrl).Query.Length > 0 || input.PublicUrl.Contains('#')))
                throw new ArgumentException("访问地址只能包含协议、域名、端口和路径");
            if (input.Oss.IntervalMinutes is < 1 or > 1440) throw new ArgumentException("OSS 同步间隔应在 1 至 1440 分钟之间");
            if (input.Oss.AutoSync)
            {
                Validation.HttpUrl(input.Oss.Endpoint);
                if (string.IsNullOrWhiteSpace(input.Oss.Bucket) || string.IsNullOrWhiteSpace(input.Oss.AccessKeyId) || string.IsNullOrWhiteSpace(input.Oss.AccessKeySecret))
                    throw new ArgumentException("启用自动同步前请填写完整 OSS 配置");
            }
            if (input.ProxyUrl.Length > 0) Validation.HttpUrl(input.ProxyUrl);
            Validation.AnimeSources(input.AnimeSources);
            if (string.IsNullOrWhiteSpace(input.DownloadDirectory) || input.DownloadDirectory.Contains('\n') || input.DownloadDirectory.Contains('\r')) throw new ArgumentException("下载目录无效");
            input.DownloadDirectory = Path.GetFullPath(input.DownloadDirectory);
            LibraryFolders.Validate(input.Library, input.DownloadDirectory);
            foreach (var profile in input.AiProfiles) { Validation.HttpUrl(profile.BaseUrl); if (string.IsNullOrWhiteSpace(profile.ModelName)) throw new ArgumentException("模型名称不能为空"); }
            var tuning = input.LocalOptions.Where(x => LocalAriaOptions.Defaults.ContainsKey(x.Key)).ToDictionary();
            input.LocalOptions = tuning;
            LocalAriaOptions.Validate(input);
            var limits = tuning.Where(x => x.Key is "max-overall-download-limit" or "max-overall-upload-limit").ToDictionary();
            if (local.Running && limits.Count > 0)
            {
                // Overall limits apply to active transfers too; per-task defaults do not.
                try { await rpc.Call("changeGlobalOption", [limits], "local", ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new InvalidOperationException("限速未能应用到本地 aria2，设置未保存：" + ex.Message, ex);
                }
            }
            store.Update(s =>
            {
                input.LocalOptions = new(s.Settings.LocalOptions);
                foreach (var pair in tuning) input.LocalOptions[pair.Key] = pair.Value;
                s.Settings = input;
            });
            // The download directory or library switches may have changed.
            if (input.Library.Enabled) library.RequestScan();
            // Check the Mikan sites again in the background if they or the proxy changed.
            _ = mikan.Recheck(onlyIfChanged: true);
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/local/diagnostics", (LocalDiagnostics diagnostics, CancellationToken ct) => diagnostics.Inspect(ct));
        api.MapPost("/local/trackers/update", (TrackerService trackers, CancellationToken ct) => trackers.Update(ct));
        api.MapPost("/local/restart", async (LocalAriaService local, CancellationToken ct) => { await local.Restart(ct); return new { local.Running, local.Error }; });
        api.MapPost("/nodes", (AriaNode node, StateStore store) =>
        {
            Validation.HttpUrl(node.Url);
            if (node.Id == "local") throw new ArgumentException("本地节点请通过设置管理");
            if (string.IsNullOrWhiteSpace(node.Name)) throw new ArgumentException("节点名称不能为空");
            store.Update(s => { s.Nodes.RemoveAll(n => n.Id == node.Id); s.Nodes.Add(node); });
            return node;
        });
        api.MapDelete("/nodes/{id}", (string id, StateStore store) =>
        {
            store.Update(s =>
            {
                if (id == "local" || s.Subscriptions.Any(x => x.NodeId == id)) throw new ArgumentException("本地节点或有订阅关联的节点不可删除");
                s.Nodes.RemoveAll(n => n.Id == id);
                if (s.SelectedNodeId == id) s.SelectedNodeId = "local";
            });
            return Results.Ok();
        });
        api.MapPost("/nodes/{id}/select", (string id, StateStore store, AriaRpc rpc) => { _ = rpc.Node(id); store.Update(s => s.SelectedNodeId = id); return Results.Ok(); });
        api.MapPost("/nodes/{id}/test", (string id, AriaRpc rpc, CancellationToken ct) => rpc.Call("getVersion", nodeId: id, ct: ct));
        api.MapGet("/nodes/{id}/directory", async (string id, DownloadPaths paths, CancellationToken ct) => new { directory = await paths.Default(id, ct) });
        var notificationSample = new DownloadCompletion("示例视频.mkv", "256 MB");
        // With AI titles on, the tests show what the AI makes of a long release name; an AI failure is reported and the test still sent.
        async Task<(DownloadCompletion Sample, string? AiTitle, string? AiError)> Sample(StateStore store, BackgroundWorker worker, CancellationToken ct)
        {
            if (!store.Query(s => s.Settings.AiPushTitle)) return (notificationSample, null, null);
            var sample = new DownloadCompletion(PushTitles.Sample, "256 MB");
            try
            {
                var title = await worker.AiTitle(sample, ct);
                return (sample with { Name = title }, title, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { return (sample, null, ex.Message); }
        }
        api.MapPost("/push/test", async (BackgroundWorker worker, StateStore store, CancellationToken ct) =>
        {
            var (sample, aiTitle, aiError) = await Sample(store, worker, ct);
            await worker.Push(sample.PushDeerTitle + "（测试）", sample.PushDeerBody(null), ct);
            return new { aiTitle, aiError };
        });
        api.MapPost("/bark/test", async (BackgroundWorker worker, StateStore store, CancellationToken ct) =>
        {
            var (sample, aiTitle, aiError) = await Sample(store, worker, ct);
            await worker.PushBark(sample.Name, sample.BarkBody(null) + "\n这是一条测试通知", ct);
            return new { aiTitle, aiError };
        });
        api.MapPost("/ai/test", async (AiService ai, CancellationToken ct) => new { text = await ai.Send("请回复：连接成功", "你是接口测试助手。", ct) });
        api.MapPost("/ai/test-profile", async (AiProfile profile, AiService ai, CancellationToken ct) =>
        {
            Validation.HttpUrl(profile.BaseUrl);
            if (!Enum.IsDefined(profile.Protocol)) throw new ArgumentException("不支持的 AI 协议");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var text = await ai.SendProfile(profile, "请回复：连接成功", "你是接口测试助手。", ct);
            return new { text, elapsedMs = timer.ElapsedMilliseconds };
        });
        api.MapPost("/ai/profiles", (AiProfile profile, StateStore store) =>
        {
            Validation.HttpUrl(profile.BaseUrl);
            if (!Enum.IsDefined(profile.Protocol) || string.IsNullOrWhiteSpace(profile.Name) || string.IsNullOrWhiteSpace(profile.ModelName) || string.IsNullOrWhiteSpace(profile.ApiKey))
                throw new ArgumentException("请填写接口名称、有效协议、模型和 API Key");
            store.Update(s =>
            {
                var index = s.Settings.AiProfiles.FindIndex(p => p.Id == profile.Id);
                if (index >= 0) s.Settings.AiProfiles[index] = profile;
                else s.Settings.AiProfiles.Add(profile);
                if (string.IsNullOrEmpty(s.Settings.SelectedAiId)) s.Settings.SelectedAiId = profile.Id;
            });
            return profile;
        });
        api.MapPost("/ai/profiles/{id}/select", (string id, StateStore store) =>
        {
            store.Update(s =>
            {
                if (!s.Settings.AiProfiles.Any(p => p.Id == id)) throw new ArgumentException("AI 接口不存在");
                s.Settings.SelectedAiId = id;
            });
            return Results.Ok();
        });
        api.MapDelete("/ai/profiles/{id}", (string id, StateStore store) =>
        {
            store.Update(s =>
            {
                s.Settings.AiProfiles.RemoveAll(p => p.Id == id);
                if (s.Settings.SelectedAiId == id) s.Settings.SelectedAiId = s.Settings.AiProfiles.FirstOrDefault()?.Id ?? "";
            });
            return Results.Ok();
        });
        api.MapGet("/backup", (BackupService backup) => Results.File(backup.Export(), "application/json", "aelora-subscriptions.json"));
        api.MapPost("/backup/import", async (HttpRequest request, BackupService backup, CancellationToken ct) =>
        {
            using var reader = new StreamReader(request.Body);
            return new BackupImportResult(backup.Import(await reader.ReadToEndAsync(ct)));
        });
        api.MapPost("/backup/oss/{action}", (string action, BackupService backup) => action switch { "upload" => (object)backup.Upload(), "download" => backup.Download(), _ => throw new ArgumentException("无效操作") });
    }
}
