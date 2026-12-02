using Aria2Fast.Web.Infrastructure;

namespace Aria2Fast.Web.Services;

/// <summary>Local danmaku files next to a library video, in preference order.</summary>
internal static class DanmakuSources
{
    private const int SizeLimit = 10 * 1024 * 1024;
    // The index is part of the source URL. Keep the same slot when a file is removed.
    private static readonly string[] Suffixes = [".danmaku.xml", ".danmaku.json", ".xml", ".json"];
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    internal sealed record Source(int Index, string Label, string Format, string Path);

    public static List<Source> Find(string video)
    {
        var directory = Path.GetDirectoryName(video)!;
        var stem = Path.GetFileNameWithoutExtension(video);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sources = new Source?[Suffixes.Length];
        try
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", Options))
            {
                if (!file.Name.StartsWith(stem, comparison)) continue;
                var suffix = file.Name[stem.Length..];
                var index = Array.FindIndex(Suffixes, s => s.Equals(suffix, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || file.Length is <= 0 or > SizeLimit) continue;
                // Prefer the canonical spelling if multiple files differ only by extension case.
                if (sources[index] is { } current && suffix != Suffixes[index]
                    && (current.Label.EndsWith(Suffixes[index], StringComparison.Ordinal) || string.CompareOrdinal(current.Label, file.Name) <= 0)) continue;
                sources[index] = new(index, file.Name, file.Extension[1..].ToLowerInvariant(), file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return sources.OfType<Source>().ToList();
    }

    public static async Task<string> Read(string video, int index, CancellationToken ct)
    {
        if (Find(video).FirstOrDefault(source => source.Index == index) is not { } found)
            throw new FileNotFoundException("弹幕文件不存在");
        var path = Validation.LocalFile(Path.GetDirectoryName(video)!, found.Path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        var length = stream.Length;
        if (length > SizeLimit) throw new ArgumentException("弹幕文件超过 10 MB");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, ct);
        return Subtitles.Decode(bytes);
    }
}
