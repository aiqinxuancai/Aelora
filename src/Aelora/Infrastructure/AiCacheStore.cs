using Aelora.Models;

namespace Aelora.Infrastructure;

/// <summary>
/// ai-cache.json beside state.json. Reviews carry the text of their sources and grow with every title researched, so they
/// are kept out of state.json, which is rewritten on every settings change and activity entry. A corrupt file loses only
/// results that can be generated again.
/// </summary>
public sealed class AiCacheStore : JsonFileStore<AiCache>
{
    public AiCacheStore(StateStore store) : base(store, Path.Combine(store.DataDirectory, "ai-cache.json"), c => c.SchemaVersion == 1, "AI 评析与翻译缓存")
    {
        if (!store.Query(s => s.LegacyReviews != null || s.LegacyTranslations != null)) return;
        // Copied before state.json is cleared, so an interruption between the two writes loses nothing; the next start merges again.
        var legacy = store.Read();
        Update(cache =>
        {
            foreach (var (key, review) in legacy.LegacyReviews ?? [])
                if (!cache.Reviews.TryGetValue(key, out var saved) || saved.CreatedAt < review.CreatedAt) cache.Reviews[key] = review;
            foreach (var (key, text) in legacy.LegacyTranslations ?? []) cache.Translations.TryAdd(key, text);
        });
        store.Update(s => { s.LegacyReviews = null; s.LegacyTranslations = null; });
    }
}
