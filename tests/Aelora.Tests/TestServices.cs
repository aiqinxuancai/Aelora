using Aelora.Infrastructure;
using Aelora.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Services assembled the way the host does, for tests that need several of them together.</summary>
static class TestServices
{
    public static LibraryService Library(StateStore store, LibraryStore library, PlaybackStore playback, HttpGateway http, AiService ai, IMemoryCache memory)
    {
        var nfo = new NfoWriter(store, library, NullLogger<NfoWriter>.Instance);
        var artwork = new LibraryArtwork(library, http, NullLogger<LibraryArtwork>.Instance);
        var mikan = new MikanService(store, http, memory, ai, new MikanSites(store, http));
        var scraper = new LibraryScraper(store, library, http, mikan, new BangumiClient(store, http), new TmdbClient(store, http), ai, nfo, artwork,
            NullLogger<LibraryScraper>.Instance);
        return new LibraryService(store, library, playback, scraper, artwork, ai, nfo, NullLogger<LibraryService>.Instance);
    }
}
