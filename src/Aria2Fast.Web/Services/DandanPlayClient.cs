using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using Aria2Fast.Web.Infrastructure;

namespace Aria2Fast.Web.Services;

/// <summary>Read-only client for the operator's DandanPlay PC Remote Access service.</summary>
public sealed class DandanPlayClient(HttpGateway http)
{
    private const int LibraryLimit = 16 * 1024 * 1024;
    private const int CommentsLimit = 10 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Video(Guid Id, string Name, long Size);

    public async Task<List<Video>> Library(Uri server, string token, CancellationToken ct)
    {
        var bytes = await Download(new Uri(server, "api/v1/library"), token, LibraryLimit, 15, ct);
        try
        {
            var videos = JsonSerializer.Deserialize<List<Video>>(bytes, Json) ?? throw new InvalidDataException("弹弹play PC 媒体库响应为空");
            videos.RemoveAll(video => video is not { Name.Length: > 0, Size: > 0 } || video.Id == Guid.Empty);
            return videos;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("无法读取弹弹play PC 媒体库列表", ex);
        }
    }

    public async Task<string> Comments(Uri server, string token, Guid id, CancellationToken ct)
    {
        var bytes = await Download(new Uri(server, $"api/v1/comment/id/{id:D}"), token, CommentsLimit, 40, ct);
        var xml = Subtitles.Decode(bytes).Trim();
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = CommentsLimit
            });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "i")
                throw new InvalidDataException("弹弹play PC 返回的内容不是标准弹幕 XML");
            var hasComment = false;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (hasComment || reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || reader.Name != "d" || reader.IsEmptyElement
                    || !Supported(reader.GetAttribute("p"))) continue;
                using var comment = reader.ReadSubtree();
                while (comment.Read())
                    if (comment.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && !string.IsNullOrWhiteSpace(comment.Value))
                        hasComment = true;
            }
            if (!hasComment) throw new InvalidDataException("弹弹play PC 未返回可显示的弹幕");
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("弹弹play PC 返回了无效的弹幕 XML", ex);
        }
        // The caller writes UTF-8. Drop any declaration for the original encoding.
        return xml.Length > 5 && xml.StartsWith("<?xml", StringComparison.Ordinal) && char.IsWhiteSpace(xml[5])
            ? xml[(xml.IndexOf("?>", StringComparison.Ordinal) + 2)..].TrimStart()
            : xml;
    }

    private static bool Supported(string? value)
    {
        var fields = value?.Split(',', 4);
        return fields is { Length: >= 2 } && fields[1].Trim() is "1" or "2" or "3" or "4" or "5" or "6"
            && double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) && double.IsFinite(time) && time >= 0;
    }

    private async Task<byte[]> Download(Uri uri, string token, int limit, int timeoutSeconds, CancellationToken ct)
    {
        using var client = http.Create(useProxy: false, timeoutSeconds: timeoutSeconds, allowRedirect: false, useSystemProxy: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new HttpRequestException("弹弹play PC 拒绝访问，请检查 API 密钥", null, response.StatusCode);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new HttpRequestException("弹弹play PC 未找到所需接口或视频", null, response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"弹弹play PC 请求失败（HTTP {(int)response.StatusCode}）", null, response.StatusCode);
            if (response.Content.Headers.ContentLength > limit) throw TooLarge(limit);
            using var output = new MemoryStream();
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[8192];
            for (int count; (count = await stream.ReadAsync(buffer, deadline.Token)) > 0;)
            {
                if (output.Length + count > limit) throw TooLarge(limit);
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("等待弹弹play PC 响应超时");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == null)
        {
            throw new HttpRequestException("无法连接弹弹play PC，请检查远程访问地址和服务状态", ex);
        }
    }

    private static InvalidDataException TooLarge(int limit) => new($"弹弹play PC 响应超过 {limit / 1024 / 1024} MB");
}
