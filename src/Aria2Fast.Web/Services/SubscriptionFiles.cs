using System.Text.Json.Nodes;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;

namespace Aria2Fast.Web.Services;

public sealed record SubscriptionFile(string Path, long Size);

/// <summary>
/// Files a local subscription downloaded, so they can be deleted together with it. Only files known to come from
/// the subscription are included: those of its aria2 tasks (including the BT tasks magnets turn into), the videos the
/// media library recorded for it, and their sidecars. Files other subscriptions put in a shared folder are never touched.
/// </summary>
public sealed class SubscriptionFiles(StateStore store, AriaRpc rpc, LibraryStore library, LibraryService libraryService)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private sealed record Found(List<SubscriptionFile> Files, List<string> Controls, List<string> Gids, List<string> Roots);

    public async Task<object> List(string id, CancellationToken ct)
    {
        var subscription = store.Read().Subscriptions.FirstOrDefault(s => s.Id == id) ?? throw new FileNotFoundException("订阅不存在");
        if (subscription.NodeId != "local") return new { local = false, files = Array.Empty<object>(), totalSize = 0L };
        var found = await Collect(subscription, ct);
        var root = Path.GetFullPath(store.Read().Settings.DownloadDirectory);
        return new
        {
            local = true,
            files = found.Files.Select(f => new { path = Display(root, f.Path), size = f.Size }),
            totalSize = found.Files.Sum(f => f.Size),
        };
    }

    /// <summary>Removes the subscription; with <paramref name="deleteFiles"/>, also stops its tasks and deletes its local files.</summary>
    public async Task<object> Delete(string id, bool deleteFiles, CancellationToken ct)
    {
        var subscription = store.Read().Subscriptions.FirstOrDefault(s => s.Id == id);
        // Removed first, so a check running meanwhile stops submitting new tasks.
        store.Update(s => s.Subscriptions.RemoveAll(x => x.Id == id));
        if (subscription == null || !deleteFiles || subscription.NodeId != "local") return new { deleted = 0, failed = Array.Empty<string>() };

        var found = await Collect(subscription, ct);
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
        var downloadRoot = Path.GetFullPath(store.Read().Settings.DownloadDirectory);
        foreach (var file in found.Files)
        {
            if (await TryDelete(file.Path, ct)) deleted++;
            else failed.Add(Display(downloadRoot, file.Path));
        }
        foreach (var control in found.Controls) await TryDelete(control, ct);
        RemoveEmptyFolders(found.Files.Select(f => f.Path).Concat(found.Controls), found.Roots);
        store.Log($"已删除订阅 {subscription.Name} 及 {deleted} 个本地文件", failed.Count > 0 ? "warning" : "info", failed.Count > 0 ? "未能删除：\n" + string.Join("\n", failed) : null);
        libraryService.RequestScan();
        return new { deleted, failed };
    }

    private async Task<Found> Collect(Subscription subscription, CancellationToken ct)
    {
        var settings = store.Read().Settings;
        var downloadRoot = Path.GetFullPath(settings.DownloadDirectory);
        var roots = new List<string> { downloadRoot };
        if (!string.IsNullOrWhiteSpace(subscription.Directory))
            try { roots.Add(Path.GetFullPath(subscription.Directory)); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }

        var paths = new HashSet<string>(PathComparer);
        var controls = new HashSet<string>(PathComparer);
        var gids = new List<string>();
        var queue = new Queue<string>(subscription.History.Select(h => h.Gid).OfType<string>().Distinct());
        var seen = new HashSet<string>();
        while (queue.TryDequeue(out var gid) && seen.Count < 5000)
        {
            if (!seen.Add(gid)) continue;
            JsonNode task;
            try { task = await rpc.Call("tellStatus", [gid, new[] { "gid", "dir", "files", "followedBy", "bittorrent" }], "local", ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == null) { break; } // aria2 is not running: rely on the library records.
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { continue; } // Finished before aria2 last restarted.
            gids.Add(gid);
            foreach (var next in task["followedBy"] as JsonArray ?? []) if (next?.ToString() is { Length: > 0 } child) queue.Enqueue(child);
            var files = (task["files"] as JsonArray ?? []).Select(f => f?["path"]?.ToString() ?? "").Where(p => p.Length > 0 && !p.StartsWith("[METADATA]")).ToList();
            foreach (var file in files) paths.Add(Full(file));
            // aria2 keeps progress in "<file>.aria2"; for torrents, "<dir>/<torrent name>.aria2".
            if (task["bittorrent"]?["info"]?["name"]?.ToString() is { Length: > 0 } name && task["dir"]?.ToString() is { Length: > 0 } dir) controls.Add(Full(Path.Combine(dir, name + ".aria2")));
            else foreach (var file in files) controls.Add(Full(file + ".aria2"));
        }
        foreach (var (relative, origin) in library.Read().Origins)
            if (origin.SubscriptionId == subscription.Id) paths.Add(Full(Path.Combine(downloadRoot, relative)));

        var existing = paths.Where(p => Inside(p, roots) && File.Exists(p)).ToList();
        // Subtitles, NFO files and thumbnails named after a video ("<video>.chs.ass", "<video>-thumb.jpg").
        foreach (var video in existing.Where(p => ReleaseNames.IsVideo(p)).ToList())
        {
            var stem = Path.GetFileNameWithoutExtension(video);
            var folder = Path.GetDirectoryName(video);
            if (folder == null || !Directory.Exists(folder)) continue;
            foreach (var other in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(other);
                if (name.Length > stem.Length && name.StartsWith(stem, PathComparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                    && name[stem.Length] is '.' or '-' && !ReleaseNames.IsVideo(other) && !existing.Contains(other, PathComparer))
                    existing.Add(other);
            }
        }
        var list = existing.OrderBy(p => p, PathComparer).Select(p => new SubscriptionFile(p, new FileInfo(p).Length)).ToList();
        return new(list, controls.Where(p => Inside(p, roots) && File.Exists(p)).ToList(), gids, roots);
    }

    private static string Full(string path) => Path.GetFullPath(path);

    private static bool Inside(string path, IEnumerable<string> roots) => roots.Any(root =>
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != "." && !relative.StartsWith("..") && !Path.IsPathRooted(relative);
    });

    private static string Display(string root, string path) => Inside(path, [root]) ? Path.GetRelativePath(root, path).Replace('\\', '/') : path;

    /// <summary>Retries briefly: on Windows a file stays locked for a moment after aria2 stops a task.</summary>
    private static async Task<bool> TryDelete(string path, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Delete(path); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { await Task.Delay(200, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>Folders left empty, up to but never including the download root or the subscription's directory.</summary>
    private static void RemoveEmptyFolders(IEnumerable<string> files, List<string> roots)
    {
        foreach (var start in files.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathComparer).OrderByDescending(d => d.Length))
        {
            for (var folder = start; folder != null && Inside(folder, roots); folder = Path.GetDirectoryName(folder))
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
