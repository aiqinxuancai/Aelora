using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Aelora.Services;

internal sealed record DownloadCompletion(string Name, string Details)
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>Selected video file names, for the AI that shortens the title.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>The last levels of the download directory, also for the AI: a subscription's folder is usually the work's Chinese name.</summary>
    public string Folder { get; init; } = "";

    public string PushDeerTitle => Name + " · 下载完成";

    public string PushDeerBody(string? link) => link == null ? Details
        : (Details.Length > 0 ? Details + "\n\n" : "") + "播放：" + link;

    public string BarkBody(string? link) => "下载完成"
        + (Details.Length > 0 ? " · " + Details : "")
        + (link != null ? "\n点击通知播放" : "");

    public static DownloadCompletion FromTask(JsonNode task, string source)
    {
        var files = (task["files"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(f => (File: f, Name: FileName(f["path"]?.ToString())))
            .Where(f => f.Name.Length > 0 && !f.Name.StartsWith("[METADATA]", StringComparison.Ordinal)).ToList();
        var selected = files.Where(f => f.File["selected"]?.ToString() != "false").ToList();
        var torrentName = task["bittorrent"]?["info"]?["name"]?.ToString();
        var name = !string.IsNullOrWhiteSpace(torrentName) ? torrentName
            : selected.Select(f => f.Name).FirstOrDefault(ReleaseNames.IsVideo)
              ?? selected.FirstOrDefault().Name ?? SourceName(source) ?? "下载任务";

        var details = new List<string>(2);
        if (selected.Count > 1) details.Add($"{selected.Count} 个文件");

        var lengths = selected.Select(f => Length(f.File["length"])).ToList();
        var size = lengths.All(n => n.HasValue) ? lengths.Sum(n => (decimal)n.GetValueOrDefault()) : 0;
        if (size == 0 && selected.Count == files.Count) size = Length(task["totalLength"]).GetValueOrDefault();
        if (size > 0) details.Add(FormatSize(size));

        return new(SingleLine(name), string.Join(" · ", details))
        {
            Files = selected.Select(f => f.Name).Where(ReleaseNames.IsVideo).ToArray(),
            Folder = FolderName(task["dir"]?.ToString())
        };
    }

    // "蜜柑计划RSS订阅/飙马野郎 JOJO的奇妙冒险/Season 1" from "/data/downloads/蜜柑计划RSS订阅/飙马野郎 JOJO的奇妙冒险/Season 1"; the levels above stay on this server.
    private static string FolderName(string? directory) =>
        string.Join('/', (directory ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));

    private static string? SourceName(string source)
    {
        // A tracked source may be a signed or authenticated URL. Only use its display name.
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return FileName(source) is { Length: > 0 } name ? name : null;
        var display = uri.Scheme switch
        {
            "magnet" => QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("dn").FirstOrDefault(),
            "http" or "https" or "ftp" or "sftp" => Uri.UnescapeDataString(FileName(uri.AbsolutePath)),
            "file" => FileName(uri.LocalPath),
            _ => null
        };
        return string.IsNullOrWhiteSpace(display) ? null : display;
    }

    // A remote aria2 node can run on a different OS than the Web server.
    private static string FileName(string? path) => Path.GetFileName((path ?? "").Replace('\\', '/')).Trim();

    private static string SingleLine(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static long? Length(JsonNode? value) => long.TryParse(value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null;

    private static string FormatSize(decimal size)
    {
        var unit = 0;
        while (size >= 1024 && unit < SizeUnits.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return size.ToString("0.#", CultureInfo.InvariantCulture) + " " + SizeUnits[unit];
    }
}
