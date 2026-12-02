using System.Diagnostics;
using System.Text.Json;

namespace Aria2Fast.Web.Infrastructure;

/// <summary>
/// Prevents running two instances against the same data directory and publishes the running URL
/// so a second desktop launch opens the existing workspace instead of colliding on local aria2 ports.
/// </summary>
public sealed class InstanceLock : IDisposable
{
    public const string LockFileName = ".instance.lock";
    public const string InfoFileName = ".instance.json";
    public sealed record RunningInstance(int ProcessId, string Url, DateTimeOffset StartedAtUtc, bool OpenedBrowser);

    private readonly string infoPath;
    private FileStream? stream;

    private InstanceLock(string infoPath, FileStream stream)
    {
        this.infoPath = infoPath;
        this.stream = stream;
    }

    public static InstanceLock? TryAcquire(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var lockPath = Path.Combine(dataDirectory, LockFileName);
        var infoPath = Path.Combine(dataDirectory, InfoFileName);
        FileStream stream;
        try
        {
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        try { if (File.Exists(infoPath)) File.Delete(infoPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new InstanceLock(infoPath, stream);
    }

    public static async Task<(InstanceLock? Lock, RunningInstance? Running)> AcquireOrWaitAsync(string dataDirectory, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            if (TryAcquire(dataDirectory) is { } acquired) return (acquired, null);
            if (ReadRunning(dataDirectory) is { } running) return (null, running);
            if (DateTimeOffset.UtcNow >= deadline) break;
            await Task.Delay(100);
        }
        return (TryAcquire(dataDirectory), ReadRunning(dataDirectory));
    }

    public static RunningInstance? ReadRunning(string dataDirectory)
    {
        var infoPath = Path.Combine(dataDirectory, InfoFileName);
        if (!File.Exists(infoPath)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<RunningInstance>(File.ReadAllText(infoPath), StateStore.Json);
            if (info is null || info.ProcessId <= 0) return null;
            if (!Uri.TryCreate(info.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
            return IsProcessAlive(info.ProcessId) ? info : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static bool ShouldOpenRunningBrowser(RunningInstance running, DateTimeOffset now, bool autoStart) =>
        !autoStart && (!running.OpenedBrowser || now - running.StartedAtUtc >= TimeSpan.FromSeconds(2));

    public void Publish(string url, bool openedBrowser)
    {
        var temp = infoPath + ".tmp";
        var info = new RunningInstance(Environment.ProcessId, url, DateTimeOffset.UtcNow, openedBrowser);
        File.WriteAllText(temp, JsonSerializer.Serialize(info, StateStore.Json));
        AtomicFile.Replace(temp, infoPath);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        var held = Interlocked.Exchange(ref stream, null);
        if (held is null) return;
        try { if (File.Exists(infoPath)) File.Delete(infoPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        held.Dispose();
    }
}
