using System.Text.Json;
using System.Text.Json.Nodes;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;

namespace Aria2Fast.Web.Services;

internal sealed class SubscriptionDuplicates(StateStore store, AriaRpc rpc, AppState snapshot)
{
    private enum SourceKind { Hash, Url, UrlWithoutHash }
    private readonly record struct SourceKey(string Node, string Directory, SourceKind Kind, string Value);
    private readonly HashSet<string> loadedNodes = [];
    private readonly Dictionary<SourceKey, List<Lazy<bool>?>> candidates = [];

    public async Task LoadNode(string nodeId, CancellationToken ct)
    {
        if (!loadedNodes.Add(nodeId)) return;
        JsonObject[] tasks;
        try { tasks = await rpc.SubscriptionTasks(nodeId, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or IOException or InvalidOperationException or JsonException or OperationCanceledException)
        {
            tasks = [];
        }

        var receipts = snapshot.Downloads.Where(d => d.NodeId == nodeId && d.SubscriptionDirectory != null).ToList();
        var sources = snapshot.Subscriptions.Where(s => s.NodeId == nodeId).SelectMany(s => s.History)
            .Where(h => !h.Skipped && !string.IsNullOrEmpty(h.Gid)).Select(h => (Gid: h.Gid!, Url: h.Url))
            .Concat(receipts.Select(d => (d.Gid, Url: d.Name)))
            .ToLookup(s => s.Gid, s => s.Url);
        var parents = tasks.SelectMany(task => SubscriptionDownloads.FollowedBy(task)
            .Select(child => (Child: child, Parent: task["gid"]?.ToString())))
            .ToLookup(link => link.Child, link => link.Parent);
        var taskIds = new HashSet<string>();

        foreach (var task in tasks)
        {
            if (task["gid"]?.ToString() is not { Length: > 0 } gid) continue;
            taskIds.Add(gid);
            var status = task["status"]?.ToString();
            if (status is not ("active" or "waiting" or "paused" or "complete")
                || task["dir"]?.ToString() is not { Length: > 0 } directory
                || SubscriptionDownloads.FollowedBy(task).Any()) continue;

            var hash = TorrentDownloadService.NormalizeInfoHash(task["infoHash"]?.ToString());
            var files = nodeId == "local" && status == "complete"
                ? new Lazy<bool>(() => HasTaskFiles(task, directory)) : null;
            Add(nodeId, directory, null, hash, files);
            foreach (var url in sources[gid])
                Add(nodeId, directory, url, hash, files);
            foreach (var parent in parents[gid].Append(task["following"]?.ToString()).OfType<string>().Distinct())
                foreach (var url in sources[parent])
                    Add(nodeId, directory, url, hash, files);
        }

        // Completed receipts survive aria2 discarding stopped results. Local files can also be checked directly.
        foreach (var receipt in receipts)
        {
            if (taskIds.Contains(receipt.Gid)) continue;
            if (nodeId != "local" && !receipt.SubscriptionCompleted) continue;
            var files = nodeId == "local" ? new Lazy<bool>(() => HasRecordedFiles(receipt)) : null;
            Add(nodeId, receipt.SubscriptionDirectory!, receipt.Name, receipt.SubscriptionInfoHash, files);
        }
    }

    public bool Contains(string nodeId, string directory, string url, string? hash)
    {
        if (DirectoryKey(nodeId, directory) is not { } path) return false;
        return hash == null ? Matches(new(nodeId, path, SourceKind.Url, url))
            : Matches(new(nodeId, path, SourceKind.Hash, hash)) || Matches(new(nodeId, path, SourceKind.UrlWithoutHash, url));
    }

    private bool Matches(SourceKey key) => candidates.TryGetValue(key, out var evidence)
        && evidence.Any(files => files?.Value ?? true);

    public void Add(string nodeId, string directory, string? url, string? hash, Lazy<bool>? files = null)
    {
        if (DirectoryKey(nodeId, directory) is not { } path) return;
        if (hash != null) AddKey(new(nodeId, path, SourceKind.Hash, hash), files);
        if (url == null) return;
        AddKey(new(nodeId, path, SourceKind.Url, url), files);
        if (hash == null) AddKey(new(nodeId, path, SourceKind.UrlWithoutHash, url), files);
    }

    private void AddKey(SourceKey key, Lazy<bool>? files)
    {
        if (!candidates.TryGetValue(key, out var evidence)) candidates[key] = evidence = [];
        evidence.Add(files);
    }

    private bool HasTaskFiles(JsonObject task, string directory)
    {
        if (LocalPath(directory) is not { } root || task["files"] is not JsonArray files) return false;
        var selected = files.OfType<JsonObject>().Where(file => file["selected"]?.ToString() != "false").ToList();
        return selected.Count > 0 && selected.All(file =>
            file["path"]?.ToString() is { Length: > 0 } path && !path.StartsWith("[METADATA]", StringComparison.Ordinal)
            && LocalPath(path) is { } full && SubscriptionDownloads.ReadFile(full, [root]) is { } current
            && (!long.TryParse(file["length"]?.ToString(), out var length) || current.Size == length));
    }

    private bool HasRecordedFiles(DownloadRecord receipt)
    {
        if (LocalPath(receipt.SubscriptionDirectory!) is not { } root
            || snapshot.LocalSubscriptionDownloads.GetValueOrDefault(receipt.Gid)?.Files is not { Count: > 0 } files) return false;
        return files.All(file => SubscriptionDownloads.ReadFile(file.Path, [root]) is { } current
            && SubscriptionDownloads.SameFile(file, current));
    }

    private string? LocalPath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, store.DataDirectory)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private string? DirectoryKey(string nodeId, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        if (nodeId == "local")
        {
            var path = LocalPath(directory);
            return OperatingSystem.IsWindows() ? path?.ToUpperInvariant() : path;
        }
        // A remote node can use a different filesystem and path syntax from the Web server.
        var windows = directory.StartsWith(@"\\", StringComparison.Ordinal)
            || directory.Length >= 3 && char.IsAsciiLetter(directory[0]) && directory[1] == ':' && directory[2] is '/' or '\\';
        if (windows)
        {
            var path = directory.Replace('\\', '/').TrimEnd('/').ToUpperInvariant();
            return path.Length == 2 && path[1] == ':' ? path + "/" : path;
        }
        return directory.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : "/";
    }
}
