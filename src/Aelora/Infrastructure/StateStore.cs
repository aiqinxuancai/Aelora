using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Aelora.Models;

namespace Aelora.Infrastructure;

/// <summary>
/// state.json. Updates are persisted atomically. <see cref="Read"/> returns a private copy; <see cref="Query"/> reads the
/// shared current state without copying, for the many places that only look at a few values.
/// </summary>
public sealed class StateStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    /// <summary>For data files: as <see cref="Json"/>, but Chinese and other text is written as is rather than escaped, a third of the size.</summary>
    public static readonly JsonSerializerOptions Storage = new(Json) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    // The committed state and its saved JSON. Neither is modified once published, so reads take no lock and never wait for a write.
    private sealed record Snapshot(AppState State, byte[] Saved);
    private readonly object gate = new();
    private readonly string file;
    private volatile Snapshot current;
    public AppPaths Paths { get; }
    public string DataDirectory => Paths.DataDirectory;

    public StateStore(IConfiguration configuration, AppPaths? paths = null)
    {
        var configuredDataDirectory = AppConfig.Get(configuration, "AELORA_DATA_DIR", "ARIA2FAST_DATA_DIR");
        var defaultDataDirectory = string.IsNullOrWhiteSpace(configuredDataDirectory) ? configuration["AELORA_DEFAULT_DATA_DIR"] : configuredDataDirectory;
        Paths = paths ?? new AppPaths().WithDataDirectory(defaultDataDirectory);
        Directory.CreateDirectory(DataDirectory);
        file = Path.Combine(DataDirectory, "state.json");
        // Fail visibly on corrupt data rather than overwrite subscriptions or credentials.
        var state = File.Exists(file)
            ? JsonSerializer.Deserialize<AppState>(File.ReadAllText(file), Json) ?? throw new InvalidDataException("配置文件为空")
            : new AppState();
        if (state.SchemaVersion != 1) throw new InvalidDataException("不支持此配置文件版本");
        if (string.IsNullOrWhiteSpace(state.Settings.DownloadDirectory))
        {
            var downloadDirectory = AppConfig.Get(configuration, "AELORA_DOWNLOAD_DIR", "ARIA2FAST_DOWNLOAD_DIR");
            if (string.IsNullOrWhiteSpace(downloadDirectory)) downloadDirectory = configuration["AELORA_DEFAULT_DOWNLOAD_DIR"];
            state.Settings.DownloadDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(downloadDirectory) ? Path.Combine(DataDirectory, "downloads") : downloadDirectory);
        }
        if (bool.TryParse(AppConfig.Get(configuration, "AELORA_LOCAL_ENABLED", "ARIA2FAST_LOCAL_ENABLED"), out var enabled)) state.Settings.LocalEnabled = enabled;
        Directory.CreateDirectory(state.Settings.DownloadDirectory);
        current = new(state, JsonSerializer.SerializeToUtf8Bytes(state, Storage));
    }

    /// <summary>A private copy of the whole state, free to modify. It costs a full deserialization; to read a few values use <see cref="Query"/>.</summary>
    public AppState Read() => Copy(current.Saved);

    /// <summary>
    /// Reads the current state without copying it, cheap enough for every request. The state is shared: neither it nor
    /// anything reached from it may be modified, so a result that references it is read-only too.
    /// </summary>
    public T Query<T>(Func<AppState, T> query) => query(current.State);

    public T Update<T>(Func<AppState, T> update)
    {
        lock (gate)
        {
            var copy = Copy(current.Saved);
            var result = update(copy);
            var saved = JsonSerializer.SerializeToUtf8Bytes(copy, Storage);
            var temp = file + ".tmp";
            File.WriteAllBytes(temp, saved);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            AtomicFile.Replace(temp, file);
            // Publish a fresh copy rather than the updated one, which the caller may still reach through the result.
            current = new(Copy(saved), saved);
            return result;
        }
    }

    public void Update(Action<AppState> update) => Update(s => { update(s); return true; });
    public void Log(string message, string level = "info", string? details = null) => Update(s =>
    {
        s.Notices.Insert(0, new(DateTimeOffset.UtcNow, level, message, details));
        if (s.Notices.Count > 400) s.Notices.RemoveRange(400, s.Notices.Count - 400);
    });
    private static AppState Copy(byte[] saved) => JsonSerializer.Deserialize<AppState>(saved, Storage)!;
}
