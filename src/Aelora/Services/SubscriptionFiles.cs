using System.Text.Json.Nodes;
using Aelora.Infrastructure;
using Aelora.Models;

namespace Aelora.Services;

/// <summary>
/// Previews files identified from download records and removes a subscription with its requested files.
/// </summary>
public sealed class SubscriptionFiles(StateStore store, AriaRpc rpc, SubscriptionDownloads downloads, SubscriptionFileBrowser browser, LibraryStore library, LibraryService libraryService)
{
    private static readonly StringComparer PathComparer = LibraryFolders.PathComparer;
    private sealed record Found(List<LocalSubscriptionFile> Files, List<string> Controls, List<string> Gids, List<string> Roots);

    public async Task<SubscriptionFilesView> List(string id, CancellationToken ct)
    {
        var state = store.Read();
        var subscription = state.Subscriptions.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("订阅不存在");
        if (subscription.NodeId != "local") return new(false, [], 0);
        var found = await Collect(subscription, state.Settings, state.LocalSubscriptionDownloads, ct);
        var root = found.Roots[0];
        return new(true, found.Files.Select(f => new SubscriptionFileView(Display(root, f.Path), f.Size)), found.Files.Sum(f => f.Size));
    }

    /// <summary>Removes the subscription and selected files. With <paramref name="deleteFiles"/>, its tasks and recorded files are removed too.</summary>
    public async Task<SubscriptionDeleteResult> Delete(string id, bool deleteFiles, string? selectedRoot, IReadOnlyList<LocalSubscriptionFile> selection, CancellationToken ct)
    {
        // Validate selected paths before removing the subscription. Removing it prevents further scheduled downloads.
        var (subscription, settings, recorded, selected) = store.Update(s =>
        {
            var subscription = s.Subscriptions.FirstOrDefault(x => x.Id == id);
            var selected = selection.Count == 0 ? [] : browser.ValidateSelection(s, subscription ?? throw new FileNotFoundException("订阅不存在"), selectedRoot, selection);
            var recorded = s.LocalSubscriptionDownloads;
            s.Subscriptions.RemoveAll(x => x.Id == id);
            s.LocalSubscriptionDownloads = recorded.Where(p => p.Value.SubscriptionId != id).ToDictionary();
            return (subscription, s.Settings, recorded, selected);
        });
        if (subscription == null || (!deleteFiles && selected.Count == 0) || subscription.NodeId != "local") return new(0, []);

        var found = deleteFiles ? await Collect(subscription, settings, recorded, ct) : new Found([], [], [], downloads.Roots(settings, subscription));
        // Stop the tasks so aria2 neither holds the files open nor writes them again, then clear them from the list.
        var stopped = new HashSet<string>();
        foreach (var gid in found.Gids)
            try { await rpc.Call("forceRemove", [gid], "local", ct); stopped.Add(gid); }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { } // Already finished.
        foreach (var gid in found.Gids)
        {
            // A task just stopped takes a moment to reach the stopped list; others are tried once.
            var attempts = stopped.Contains(gid) ? 10 : 1;
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                try { await rpc.Call("removeDownloadResult", [gid], "local", ct); break; }
                catch (HttpRequestException ex) when (ex.StatusCode == null) { break; }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { if (attempt < attempts) await Task.Delay(200, ct); }
            }
        }
        var deleted = 0;
        var failed = new List<string>();
        var downloadRoot = found.Roots[0];
        var selectedPaths = selected.Select(f => f.Path).ToHashSet(PathComparer);
        var deletedPaths = new List<string>();
        foreach (var file in selected.Concat(found.Files).DistinctBy(f => f.Path, PathComparer))
        {
            Func<bool>? stillSelected = selectedPaths.Contains(file.Path)
                ? () => browser.Read(selectedRoot!, file.Path) is { } current && SubscriptionDownloads.SameFile(file, current)
                : null;
            if (await TryDelete(file.Path, ct, stillSelected))
            {
                deleted++;
                deletedPaths.Add(file.Path);
            }
            else failed.Add(Display(downloadRoot, file.Path));
        }
        foreach (var control in found.Controls) await TryDelete(control, ct);
        RemoveEmptyFolders(deletedPaths.Concat(found.Controls), found.Roots);
        store.Log($"已删除订阅 {subscription.Name} 及 {deleted} 个本地文件", failed.Count > 0 ? "warning" : "info", failed.Count > 0 ? "未能删除：\n" + string.Join("\n", failed) : null);
        libraryService.RequestScan();
        return new(deleted, failed);
    }

    private async Task<Found> Collect(Subscription subscription, WebSettings settings, Dictionary<string, LocalSubscriptionDownload> recorded, CancellationToken ct)
    {
        var roots = downloads.Roots(settings, subscription);
        var downloadRoot = roots[0];
        var owned = recorded.Where(p => p.Value.SubscriptionId == subscription.Id).ToDictionary();
        var archived = owned.Values.SelectMany(d => d.Files ?? []).ToLookup(f => f.Path, PathComparer);
        var otherFiles = recorded.Values.Where(d => d.SubscriptionId != subscription.Id)
            .SelectMany(d => d.Files ?? []).ToLookup(f => f.Path, PathComparer);

        var existing = new Dictionary<string, LocalSubscriptionFile>(PathComparer);
        void Add(string path, bool verifyArchive = false)
        {
            if (existing.ContainsKey(path) || SubscriptionDownloads.ReadFile(path, roots) is not { } file) return;
            if (verifyArchive && !archived[path].Any(f => SubscriptionDownloads.SameFile(f, file))) return;
            if (otherFiles[path].Any(f => SubscriptionDownloads.SameFile(f, file))) return;
            existing.Add(path, file);
        }

        foreach (var files in archived) Add(files.Key, verifyArchive: true);
        // Older versions only persisted video origins through the media library.
        foreach (var (relative, origin) in library.Query(l => l.Origins))
        {
            if (origin.SubscriptionId != subscription.Id) continue;
            var path = downloads.FullPath(Path.Combine(downloadRoot, relative));
            if (!archived.Contains(path)) Add(path);
        }

        var controls = new HashSet<string>(PathComparer);
        var gids = new List<string>();
        var queue = new Queue<string>(SubscriptionDownloads.HistoryGids(subscription).Concat(owned.Keys).Distinct());
        var seen = new HashSet<string>();
        while (queue.TryDequeue(out var gid) && seen.Count < 5000)
        {
            if (!seen.Add(gid)) continue;
            JsonNode task;
            try { task = await rpc.Call("tellStatus", [gid, new[] { "status", "dir", "files", "followedBy", "bittorrent" }], "local", ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == null) { break; } // The saved paths still work while aria2 is offline.
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { continue; } // The result may have been discarded.
            gids.Add(gid);
            foreach (var child in SubscriptionDownloads.FollowedBy(task)) queue.Enqueue(child);
            if (task["status"]?.ToString() == "complete" && owned.GetValueOrDefault(gid)?.Files != null) continue;
            var files = downloads.TaskPaths(task).ToList();
            foreach (var file in files) Add(file);
            // aria2 keeps progress in "<file>.aria2"; for torrents, "<dir>/<torrent name>.aria2".
            if (task["bittorrent"]?["info"]?["name"]?.ToString() is { Length: > 0 } name && task["dir"]?.ToString() is { Length: > 0 } dir)
                controls.Add(downloads.FullPath(Path.Combine(dir, name + ".aria2")));
            else foreach (var file in files) controls.Add(file + ".aria2");
        }

        // Subtitles, NFO files and thumbnails named after a video ("<video>.chs.ass", "<video>-thumb.jpg").
        foreach (var video in existing.Keys.Where(ReleaseNames.IsVideo).ToList())
        {
            var stem = Path.GetFileNameWithoutExtension(video);
            var folder = Path.GetDirectoryName(video);
            if (folder == null || !Directory.Exists(folder)) continue;
            foreach (var other in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(other);
                if (name.Length > stem.Length && name.StartsWith(stem, PathComparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                    && name[stem.Length] is '.' or '-' && !ReleaseNames.IsVideo(other)) Add(other);
            }
        }
        var list = existing.Values.OrderBy(f => f.Path, PathComparer).ToList();
        return new(list, controls.Where(p => SubscriptionDownloads.ReadFile(p, roots) != null).ToList(), gids, roots);
    }

    private static string Display(string root, string path) => SubscriptionDownloads.Inside(path, root) ? Path.GetRelativePath(root, path).Replace('\\', '/') : path;

    /// <summary>Retries briefly: on Windows a file stays locked for a moment after aria2 stops a task.</summary>
    private static async Task<bool> TryDelete(string path, CancellationToken ct, Func<bool>? stillSelected = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (stillSelected != null && !stillSelected()) return false;
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { await Task.Delay(200, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>Folders left empty, up to but never including the download root or the subscription's directory.</summary>
    private static void RemoveEmptyFolders(IEnumerable<string> files, List<string> roots)
    {
        foreach (var start in files.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathComparer).OrderByDescending(d => d.Length))
        {
            for (var folder = start; folder != null && !roots.Contains(folder, PathComparer) && roots.Any(root => SubscriptionDownloads.Inside(folder, root)); folder = Path.GetDirectoryName(folder))
            {
                try
                {
                    if (!Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).Any()) break;
                    Directory.Delete(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
            }
        }
    }
}

/// <summary>The files a subscription downloaded to this server; for a remote node, Local is false and the list empty.</summary>
public sealed record SubscriptionFilesView(bool Local, IEnumerable<SubscriptionFileView> Files, long TotalSize);
public sealed record SubscriptionFileView(string Path, long Size);
public sealed record SubscriptionDeleteResult(int Deleted, IReadOnlyList<string> Failed);
