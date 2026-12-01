using System.Text.Json.Nodes;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;

namespace Aria2Fast.Web.Services;

/// <summary>Persists the completed file paths of local subscription tasks before aria2 discards their results.</summary>
public sealed class SubscriptionDownloads(StateStore store, AriaRpc rpc)
{
    internal static IEnumerable<string> HistoryGids(Subscription subscription) => subscription.History
        .Where(h => !h.Skipped).Select(h => h.Gid).OfType<string>().Where(gid => gid.Length > 0);

    internal static IEnumerable<string> FollowedBy(JsonNode task) => (task["followedBy"] as JsonArray ?? [])
        .Select(gid => gid?.ToString()).OfType<string>().Where(gid => gid.Length > 0);

    internal static bool NeedsCapture(AppState state)
    {
        var local = state.Subscriptions.Where(s => s.NodeId == "local").ToList();
        var ids = local.Select(s => s.Id).ToHashSet();
        return local.SelectMany(HistoryGids).Any(gid => !state.LocalSubscriptionDownloads.ContainsKey(gid))
            || state.LocalSubscriptionDownloads.Values.Any(d => d.Files == null && ids.Contains(d.SubscriptionId));
    }

    public async Task CaptureStopped(CancellationToken ct)
    {
        var snapshot = store.Read();
        if (NeedsCapture(snapshot)) Capture(snapshot, (await rpc.Call("tellStopped", [0, 1000], "local", ct)).AsArray());
    }

    public void Capture(AppState snapshot, JsonArray stopped)
    {
        var completed = stopped.OfType<JsonObject>().Where(t => t["status"]?.ToString() == "complete" && t["gid"] != null)
            .ToDictionary(t => t["gid"]!.ToString());
        if (completed.Count == 0) return;

        var subscriptions = snapshot.Subscriptions.Where(s => s.NodeId == "local").ToDictionary(s => s.Id);
        var owners = subscriptions.Values.SelectMany(s => HistoryGids(s).Select(gid => (Gid: gid, Id: s.Id)))
            .Concat(snapshot.LocalSubscriptionDownloads.Where(p => subscriptions.ContainsKey(p.Value.SubscriptionId))
                .Select(p => (Gid: p.Key, Id: p.Value.SubscriptionId)))
            .Distinct().GroupBy(p => p.Gid).ToDictionary(g => g.Key, g => g.Count() == 1 ? g.Single().Id : null);

        var links = new List<(string Parent, string Child)>();
        foreach (var (gid, task) in completed)
        {
            links.AddRange(FollowedBy(task).Select(child => (gid, child)));
            if (task["following"]?.ToString() is { Length: > 0 } parent) links.Add((parent, gid));
        }
        var children = links.ToLookup(l => l.Parent, l => l.Child);
        var queue = new Queue<(string Gid, string Id)>(owners.Where(p => p.Value != null && (completed.ContainsKey(p.Key) || children.Contains(p.Key)))
            .Select(p => (p.Key, p.Value!)));
        var seen = new HashSet<string>();
        var updates = new Dictionary<string, LocalSubscriptionDownload>();
        while (queue.TryDequeue(out var entry))
        {
            var (gid, id) = entry;
            if (!seen.Add(gid)) continue;
            foreach (var child in children[gid])
                if (!owners.TryGetValue(child, out var owner) || owner == id) queue.Enqueue((child, id));

            var previous = snapshot.LocalSubscriptionDownloads.GetValueOrDefault(gid);
            if (previous?.Files != null) continue;
            List<LocalSubscriptionFile>? files = null;
            if (completed.TryGetValue(gid, out var task))
            {
                var roots = Roots(snapshot.Settings, subscriptions[id]);
                var paths = TaskPaths(task).Distinct(LibraryFolders.PathComparer).ToList();
                var present = paths.Select(p => ReadFile(p, roots)).OfType<LocalSubscriptionFile>().ToList();
                if (present.Count > 0 || paths.Count == 0) files = present;
            }
            if (files != null || previous == null) updates[gid] = new(id, files);
        }
        if (updates.Count == 0) return;
        store.Update(state =>
        {
            var localIds = state.Subscriptions.Where(s => s.NodeId == "local").Select(s => s.Id).ToHashSet();
            foreach (var (gid, download) in updates)
            {
                if (!localIds.Contains(download.SubscriptionId)) continue;
                if (state.LocalSubscriptionDownloads.TryGetValue(gid, out var existing)
                    && (existing.SubscriptionId != download.SubscriptionId || existing.Files != null)) continue;
                state.LocalSubscriptionDownloads[gid] = download;
            }
        });
    }

    internal List<string> Roots(WebSettings settings, Subscription subscription)
    {
        var roots = new List<string> { Path.TrimEndingDirectorySeparator(FullPath(settings.DownloadDirectory)) };
        if (!string.IsNullOrWhiteSpace(subscription.Directory))
            try { roots.Add(Path.TrimEndingDirectorySeparator(FullPath(subscription.Directory))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        return roots;
    }

    // The bundled aria2 runs in the data directory and can return relative file and task paths.
    internal string FullPath(string path) => Path.GetFullPath(path, store.DataDirectory);

    internal IEnumerable<string> TaskPaths(JsonNode task) => (task["files"] as JsonArray ?? []).OfType<JsonObject>()
        .Where(f => f["selected"]?.ToString() != "false").Select(f => f["path"]?.ToString()).OfType<string>()
        .Where(p => p.Length > 0 && !p.StartsWith("[METADATA]", StringComparison.Ordinal)).Select(FullPath);

    internal static bool Inside(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative)
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static LocalSubscriptionFile? ReadFile(string path, IReadOnlyList<string> roots)
    {
        var root = roots.FirstOrDefault(r => Inside(path, r));
        if (root == null || !File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(Validation.LocalFile(root, path));
            return new(info.FullName, info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool SameFile(LocalSubscriptionFile a, LocalSubscriptionFile b) => a.Size == b.Size && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
}
