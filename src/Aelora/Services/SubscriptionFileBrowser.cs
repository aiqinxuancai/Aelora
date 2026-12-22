using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>Browses a subscription's download folder for older files the user can explicitly select.</summary>
public sealed class SubscriptionFileBrowser(StateStore store, SubscriptionDownloads downloads, LibraryStore library)
{
    private const FileAttributes HiddenOrLink = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
    private static readonly StringComparer PathComparer = LibraryFolders.PathComparer;
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = HiddenOrLink, IgnoreInaccessible = true };
    private static readonly HashSet<string> AppDataNames = new(PathComparer)
    {
        "state.json", "state.json.tmp", "keys", "library", "ffmpeg", "aria2.conf", "aria2.session",
        "dht.dat", "dht6.dat", "initial-password.txt", "desktop-launch.vbs", "desktop-launch.sh",
        "desktop.log", "desktop-error.log", InstanceLock.LockFileName, InstanceLock.InfoFileName
    };

    public BrowseView Browse(string id, string? directory, CancellationToken ct)
    {
        var state = store.Read();
        var subscription = state.Subscriptions.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("订阅不存在");
        var root = Root(state.Settings, subscription);
        var folder = Resolve(root, directory ?? DownloadPaths.Compose("", subscription.NamePath, subscription.AutoDir ? 0 : subscription.Season));
        if (directory == null && !CanBrowse(root, folder)) folder = root;

        var histories = HistoryNames(subscription);
        var (otherDownloads, otherOrigins) = OtherFiles(state, id);
        var folders = new List<(string Name, string Path, bool MatchesHistory)>();
        var files = new List<(string Name, LocalSubscriptionFile File, bool MatchesHistory)>();
        if (CanBrowse(root, folder))
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Options))
            {
                ct.ThrowIfCancellationRequested();
                if (IsAppData(entry.FullName)) continue;
                var relative = Relative(root, entry.FullName);
                if (entry is DirectoryInfo) folders.Add((entry.Name, relative, histories.Contains(entry.Name)));
                else if (Read(root, entry.FullName) is { } file && !otherOrigins.Contains(file.Path)
                    && !otherDownloads[file.Path].Any(f => SubscriptionDownloads.SameFile(f, file)))
                    files.Add((entry.Name, file with { Path = relative }, histories.Contains(entry.Name) || histories.Contains(Path.GetFileNameWithoutExtension(entry.Name))));
            }
        }

        var parent = Path.GetDirectoryName(folder);
        return new(
            root,
            folder,
            !PathComparer.Equals(root, folder) && parent != null ? Relative(root, parent) : null,
            folders.OrderByDescending(d => d.MatchesHistory).ThenBy(d => d.Name, PathComparer)
                .Select(d => new BrowseFolder(d.Name, d.Path, d.MatchesHistory)),
            files.OrderByDescending(f => f.MatchesHistory).ThenBy(f => f.Name, PathComparer)
                .Select(f => new BrowseFile(f.Name, f.File.Path, f.File.Size, f.File.LastWriteTimeUtc, f.MatchesHistory, FileKind(f.Name))));
    }

    internal List<LocalSubscriptionFile> ValidateSelection(AppState state, Subscription subscription, string? listedRoot, IReadOnlyList<LocalSubscriptionFile> selection)
    {
        var root = Root(state.Settings, subscription);
        if (!PathComparer.Equals(root, listedRoot)) throw new ArgumentException("订阅的下载目录已变更，请重新打开删除窗口");
        var (otherDownloads, otherOrigins) = OtherFiles(state, subscription.Id);
        var files = new Dictionary<string, LocalSubscriptionFile>(PathComparer);
        foreach (var chosen in selection)
        {
            if (string.IsNullOrWhiteSpace(chosen?.Path)) throw new ArgumentException("请选择要删除的文件");
            var path = Resolve(root, chosen.Path);
            if (Read(root, path) is not { } file || !SubscriptionDownloads.SameFile(file, chosen)
                || otherOrigins.Contains(path) || otherDownloads[path].Any(f => SubscriptionDownloads.SameFile(f, file)))
                throw new ArgumentException("所选文件已变化或无法删除，请重新打开删除窗口：" + chosen.Path);
            files.TryAdd(path, file);
        }
        return files.Values.ToList();
    }

    internal LocalSubscriptionFile? Read(string root, string path)
    {
        if (IsAppData(path) || path.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase) || File.Exists(path + ".aria2")) return null;
        if (SubscriptionDownloads.ReadFile(path, [root]) is not { } file) return null;
        try { return (File.GetAttributes(path) & HiddenOrLink) == 0 ? file : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal string Root(WebSettings settings, Subscription subscription)
    {
        if (subscription.NodeId != "local") throw new ArgumentException("只能浏览本机订阅的下载目录");
        return Path.TrimEndingDirectorySeparator(downloads.FullPath(string.IsNullOrWhiteSpace(subscription.Directory)
            ? settings.DownloadDirectory : subscription.Directory));
    }

    private bool CanBrowse(string root, string path)
    {
        if (!Directory.Exists(path) || IsAppData(path)) return false;
        try
        {
            if (!PathComparer.Equals(root, path)) Validation.LocalFile(root, path);
            return (File.GetAttributes(path) & HiddenOrLink) == 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    private bool IsAppData(string path)
    {
        if (!SubscriptionDownloads.Inside(path, store.DataDirectory)) return false;
        var relative = Path.GetRelativePath(store.DataDirectory, path);
        return AppDataNames.Contains(relative.Split(Path.DirectorySeparatorChar, 2)[0]);
    }

    private (ILookup<string, LocalSubscriptionFile> Downloads, HashSet<string> Origins) OtherFiles(AppState state, string id)
    {
        var otherIds = state.Subscriptions.Where(s => s.Id != id && s.NodeId == "local").Select(s => s.Id).ToHashSet();
        var saved = state.LocalSubscriptionDownloads.Values.Where(d => otherIds.Contains(d.SubscriptionId))
            .SelectMany(d => d.Files ?? []).ToLookup(f => f.Path, PathComparer);
        var originPaths = library.Query(l => l.Origins.Where(p => otherIds.Contains(p.Value.SubscriptionId))
            .Select(p => downloads.FullPath(Path.Combine(state.Settings.DownloadDirectory, p.Key))).ToHashSet(PathComparer));
        return (saved, originPaths);
    }

    private static string Resolve(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new ArgumentException("只能选择订阅下载目录内的文件");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(relative.Length > 0 ? relative : ".", root));
        if (!PathComparer.Equals(root, path) && !SubscriptionDownloads.Inside(path, root)) throw new ArgumentException("只能选择订阅下载目录内的文件");
        return path;
    }

    private static string Relative(string root, string path) => PathComparer.Equals(root, path) ? "" : Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static string FileKind(string name)
    {
        if (ReleaseNames.IsVideo(name)) return "video";
        return Subtitles.IsSubtitle(name) ? "subtitle" : "other";
    }

    private static HashSet<string> HistoryNames(Subscription subscription)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in subscription.History)
        {
            if (entry.Title?.Trim() is { Length: > 0 } title)
            {
                names.Add(title);
                if (ReleaseNames.IsVideo(title) || title.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                    names.Add(title[..title.LastIndexOf('.')]);
            }
            if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ftp")) continue;
            var filename = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (Path.HasExtension(filename))
            {
                names.Add(filename);
                names.Add(Path.GetFileNameWithoutExtension(filename));
            }
        }
        return names;
    }
}

/// <summary>One folder of a subscription's download directory, for choosing old files to delete; paths are relative to Root.</summary>
public sealed record BrowseView(string Root, string Directory, string? Parent, IEnumerable<BrowseFolder> Folders, IEnumerable<BrowseFile> Files);
public sealed record BrowseFolder(string Name, string Path, bool MatchesHistory);
public sealed record BrowseFile(string Name, string Path, long Size, DateTime LastWriteTimeUtc, bool MatchesHistory, string Kind);
