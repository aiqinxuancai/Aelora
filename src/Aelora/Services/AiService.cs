using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aelora.Shared;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

public sealed class AiService(StateStore store, HttpGateway http, AiCacheStore cache)
{
    public sealed record ReviewTask(string Id, string AnimeId, string Name, string Status, string Progress, DateTimeOffset UpdatedAt);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ReviewTask> tasks = new();
    public ReviewTask[] ReviewTasks() => tasks.Values.OrderByDescending(x => x.UpdatedAt).ToArray();
    // Fixed-size lock stripes avoid retaining one semaphore for every title ever opened.
    private readonly SemaphoreSlim[] reviewGates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
    private string TranslationKey(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    public string? CachedTranslation(string text)
    {
        var key = TranslationKey(text);
        return cache.Query(c => c.Translations.GetValueOrDefault(key));
    }

    /// <summary>The saved review, shared with the cache: read-only.</summary>
    public AiReview? CachedReview(string id) => cache.Query(c =>
    {
        if (c.Reviews.TryGetValue(id, out var review)) return review;
        // Reuse persisted reviews from the previous profile-specific cache, including after changing models.
        return c.Reviews.Where(x => x.Key.StartsWith(id + ":", StringComparison.Ordinal))
            .OrderByDescending(x => x.Value.CreatedAt).Select(x => x.Value).FirstOrDefault();
    });

    public async Task<string> Translate(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("简介为空");
        var key = TranslationKey(text);
        if (cache.Query(c => c.Translations.GetValueOrDefault(key)) is { } cached) return cached;
        var translated = await Send(text, "将动漫简介翻译为自然简体中文，保留原意，不补充事实。只输出译文。", ct);
        cache.Update(c => c.Translations[key] = translated);
        return translated;
    }

    public async Task<string> Send(string prompt, string instruction, CancellationToken ct = default, string? profileId = null, IReadOnlyList<AiImage>? images = null)
    {
        var profile = Profile(profileId);
        return await SendProfile(profile, prompt, instruction, ct, images);
    }

    /// <summary>The selected AI profile (or the first one).</summary>
    public AiProfile? Profile(string? profileId = null)
    {
        var settings = store.Query(s => s.Settings);
        return settings.AiProfiles.FirstOrDefault(x => x.Id == (profileId ?? settings.SelectedAiId)) ?? settings.AiProfiles.FirstOrDefault();
    }

    public async Task<string> SendProfile(AiProfile? profile, string prompt, string instruction, CancellationToken ct = default, IReadOnlyList<AiImage>? images = null)
    {
        if (profile is null || string.IsNullOrWhiteSpace(profile.ApiKey) || string.IsNullOrWhiteSpace(profile.ModelName))
            throw new ArgumentException("请先在设置中配置 AI 服务、模型和 API Key");
        var url = AiProtocol.BuildRequestUrl(profile.Protocol, profile.BaseUrl, profile.ModelName);
        using var request = new HttpRequestMessage(HttpMethod.Post, Validation.HttpUrl(url));
        switch (profile.Protocol)
        {
            case AiProtocolType.Claude:
                request.Headers.Add("x-api-key", profile.ApiKey);
                request.Headers.Add("anthropic-version", "2023-06-01");
                break;
            case AiProtocolType.Gemini:
                request.Headers.Add("x-goog-api-key", profile.ApiKey);
                break;
            default:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.ApiKey);
                break;
        }
        request.Content = JsonContent.Create(Body(profile.Protocol, profile.ModelName, prompt, instruction, images ?? []));
        // Model APIs connect directly: the app proxy is meant for subscriptions, anime sources and torrent downloads.
        // A system proxy (HTTP(S)_PROXY or the OS setting) still applies.
        using var client = http.Create(useProxy: false, timeoutSeconds: 180);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"AI 服务返回 HTTP {(int)response.StatusCode}，请检查接口、模型和密钥");
        var json = await response.Content.ReadFromJsonAsync<JsonNode>(ct) ?? throw new InvalidDataException("AI 返回为空");
        var text = profile.Protocol switch
        {
            AiProtocolType.Claude => string.Join("\n", json["content"]!.AsArray().Where(x => x?["type"]?.ToString() == "text").Select(x => x!["text"]?.ToString())),
            AiProtocolType.Gemini => string.Join("\n", json["candidates"]?[0]?["content"]?["parts"]?.AsArray().Select(x => x?["text"]?.ToString()) ?? []),
            AiProtocolType.OpenAIResponses => string.Join("\n", json["output"]!.AsArray().Where(x => x?["type"]?.ToString() == "message").SelectMany(x => x!["content"]!.AsArray()).Where(x => x?["type"]?.ToString() == "output_text").Select(x => x!["text"]?.ToString())),
            _ => json["choices"]?[0]?["message"]?["content"]?.ToString() ?? ""
        };
        return string.IsNullOrWhiteSpace(text) ? throw new InvalidDataException("AI 没有返回文本") : text.Trim();
    }

    public async Task<AiReview> Review(string id, string name, string summary, CancellationToken ct, bool refresh = false)
    {
        var before = CachedReview(id);
        if (!refresh && before is not null) return before;
        var gate = reviewGates[(int)((uint)StringComparer.Ordinal.GetHashCode(id) % (uint)reviewGates.Length)];
        await gate.WaitAsync(ct);
        ReviewTask? task = null;
        void Progress(string message, string status = "running", string? details = null)
        {
            if (task is null) return;
            task = task with { Progress = message, Status = status, UpdatedAt = DateTimeOffset.UtcNow };
            tasks[id] = task;
            store.Log($"【{name}】{message}", status == "completed" ? "success" : status == "failed" ? "error" : "info", details);
        }
        try
        {
            var cached = CachedReview(id);
            if (cached is not null && (!refresh || cached.CreatedAt != before?.CreatedAt)) return cached;
            foreach (var old in tasks.Where(x => x.Value.Status != "running" && x.Value.UpdatedAt < DateTimeOffset.UtcNow.AddHours(-1)).ToArray())
                tasks.TryRemove(old.Key, out _);
            task = new(Guid.NewGuid().ToString("N"), id, name, "running", "开始调查与评析", DateTimeOffset.UtcNow);
            Progress("开始调查与评析");
            var settings = store.Query(s => s.Settings);
            var profile = settings.AiProfiles.FirstOrDefault(x => x.Id == settings.SelectedAiId) ?? settings.AiProfiles.FirstOrDefault();
            var search = new ResearchSearchTools(settings, () => http.Create(useProxy: false, timeoutSeconds: 25));
            var agent = new AnimeReviewAgent((prompt, instruction, token) => SendProfile(profile, prompt, instruction, token),
                search.Providers.Count > 0 ? search.Search : null, search.Providers,
                (url, token) => WebFetchService.Shared.FetchAsync(url, 10000, token));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(8));
            AiReview review;
            try { review = await agent.Run(name, summary, deadline.Token, message => Progress(message)); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException("番剧调查超过时间限制，请重试。已有评析仍保留。");
            }
            review = review with { Model = profile?.ModelName ?? "" };
            ct.ThrowIfCancellationRequested();
            // Commit only a complete, validated result; a failed refresh never removes the previous review.
            cache.Update(c => c.Reviews[id] = review);
            Progress("调查与评析已完成并保存", "completed");
            return review;
        }
        catch (Exception ex)
        {
            Progress(ex is OperationCanceledException ? "调查已取消，已有评析仍保留" : "调查失败，已有评析仍保留", "failed", $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally { gate.Release(); }
    }

    public async Task<List<RenameItem>> Rename(IEnumerable<string> names, CancellationToken ct)
    {
        var list = names.ToArray();
        var answer = await Send(JsonSerializer.Serialize(list), "将文件名规范为 剧名 S01E01.ext，保留扩展名和原语言，不确定时保持原名。只返回JSON数组：[{\"old\":\"原名\",\"new\":\"新名\"}]。不要生成目录。", ct);
        var result = JsonSerializer.Deserialize<List<RenameItem>>(CleanJson(answer), StateStore.Json) ?? [];
        return result.Where(x => list.Contains(x.Old) && x.New == Validation.Segment(x.New)).ToList();
    }

    /// <summary>
    /// Request body per protocol. Images (only sent to models marked as supporting them) go beside the text in each protocol's own
    /// form: image_url data URLs (Chat Completions), input_image (Responses), base64 image blocks (Claude), inline_data (Gemini).
    /// </summary>
    public static JsonObject Body(AiProtocolType protocol, string model, string prompt, string instruction, IReadOnlyList<AiImage> images)
    {
        string Base64(AiImage image) => Convert.ToBase64String(image.Data);
        string DataUrl(AiImage image) => "data:" + image.MediaType + ";base64," + Base64(image);
        JsonArray Parts(Func<JsonNode> text, Func<AiImage, JsonNode> image) => new([text(), .. images.Select(image)]);
        return protocol switch
        {
            AiProtocolType.Claude => new JsonObject
            {
                ["model"] = model, ["max_tokens"] = 4096, ["system"] = instruction,
                ["messages"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = images.Count == 0 ? prompt : Parts(() => new JsonObject { ["type"] = "text", ["text"] = prompt },
                        i => new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = i.MediaType, ["data"] = Base64(i) } })
                })
            },
            AiProtocolType.Gemini => new JsonObject
            {
                ["system_instruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = instruction }) },
                ["contents"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = Parts(() => new JsonObject { ["text"] = prompt }, i => new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = i.MediaType, ["data"] = Base64(i) } })
                })
            },
            AiProtocolType.OpenAIResponses => new JsonObject
            {
                ["model"] = model, ["instructions"] = instruction, ["store"] = false,
                ["input"] = images.Count == 0 ? prompt : new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = Parts(() => new JsonObject { ["type"] = "input_text", ["text"] = prompt }, i => new JsonObject { ["type"] = "input_image", ["image_url"] = DataUrl(i) })
                })
            },
            _ => new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = instruction }, new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = images.Count == 0 ? prompt : Parts(() => new JsonObject { ["type"] = "text", ["text"] = prompt },
                        i => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = DataUrl(i) } })
                })
            }
        };
    }

    public static string CleanJson(string text)
    {
        var start = text.IndexOfAny(['{', '[']);
        var end = Math.Max(text.LastIndexOf('}'), text.LastIndexOf(']'));
        return start >= 0 && end >= start ? text[start..(end + 1)] : text;
    }
}

/// <summary>An image for a model that accepts pictures: JPEG, PNG, WebP or GIF bytes.</summary>
public sealed record AiImage(string MediaType, byte[] Data);
