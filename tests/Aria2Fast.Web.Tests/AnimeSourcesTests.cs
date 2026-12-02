using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aria2Fast.Web.Infrastructure;
using Aria2Fast.Web.Models;
using Aria2Fast.Web.Services;
using Aria2Fast.Web.Services.Sources;

static class AnimeSourcesTests
{
    static void Check(bool condition, string message = "Anime source assertion failed") { if (!condition) throw new Exception(message); }
    static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    const string Hash = "0123456789abcdef0123456789abcdef01234567";

    public static int Run()
    {
        var count = 0;
        void Test(string name, Action action) { action(); count++; Console.WriteLine("PASS " + name); }

        Test("Torrent identity hashes the exact top-level info dictionary", () =>
        {
            const string info = "d6:lengthi4e4:name1:x12:piece lengthi16384e6:pieces20:abcdefghijklmnopqrste";
            var expected = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes(info)));
            Check(TorrentDownloadService.Validate(Encoding.ASCII.GetBytes("d8:announce1:a4:info" + info + "e")) == expected);
            Check(TorrentDownloadService.Validate(Encoding.ASCII.GetBytes("d8:announce1:b4:info" + info + "e")) == expected);
            Throws<InvalidDataException>(() => TorrentDownloadService.Validate("d4:nestd4:infodeee"u8.ToArray()));
        });

        Test("Nyaa feed: .torrent link, GiB size, info hash, seeders and view page", () =>
        {
            var item = FeedService.Parse($"""
                <rss xmlns:nyaa="https://nyaa.si/xmlns/nyaa" version="2.0"><channel><title>Nyaa</title><item>
                <title>[Group] Show - 01 [1080p]</title><link>https://nyaa.si/download/1.torrent</link>
                <guid isPermaLink="true">https://nyaa.si/view/1</guid><pubDate>Mon, 05 Oct 2026 12:00:00 -0000</pubDate>
                <nyaa:seeders>120</nyaa:seeders><nyaa:leechers>8</nyaa:leechers><nyaa:infoHash>{Hash.ToUpperInvariant()}</nyaa:infoHash>
                <nyaa:category>Anime - Non-English-translated</nyaa:category><nyaa:size>1.4 GiB</nyaa:size></item></channel></rss>
                """, "https://nyaa.si/?page=rss").Items.Single();
            Check(item.Url == "https://nyaa.si/download/1.torrent" && item.PageUrl == "https://nyaa.si/view/1");
            Check(item.Size == "1503238554" && item.InfoHash == Hash && item.Seeders == 120 && item.Leechers == 8);
            Check(item.Category == "Anime - Non-English-translated" && item.Published?.Day == 5);
        });
        Test("DMHY feed: magnet enclosure, page link and hash from magnet; placeholder length ignored", () =>
        {
            var item = FeedService.Parse($"""
                <rss><channel><item><title>动画 01</title><link>https://share.dmhy.org/topics/view/1_a.html</link>
                <enclosure url="magnet:?xt=urn:btih:{Hash}&amp;tr=https://t.example/announce" length="1" type="application/x-bittorrent"/>
                <category domain="https://share.dmhy.org/topics/list/sort_id/2">動畫</category></item></channel></rss>
                """, "https://share.dmhy.org/topics/rss/rss.xml").Items.Single();
            Check(item.Url.StartsWith("magnet:?xt=urn:btih:" + Hash) && item.PageUrl == "https://share.dmhy.org/topics/view/1_a.html");
            Check(item.InfoHash == Hash && item.Size == "" && item.Category == "動畫");
        });
        Test("ACG.RIP feed: relative .torrent enclosure with byte length", () =>
        {
            var item = FeedService.Parse("<rss><channel><item><title>作品 02</title><link>https://acg.rip/t/2</link><guid>https://acg.rip/t/2</guid><enclosure url='/t/2.torrent' length='734003200' type='application/x-bittorrent'/></item></channel></rss>",
                "https://acg.rip/.xml?term=x").Items.Single();
            Check(item.Url == "https://acg.rip/t/2.torrent" && item.Size == "734003200" && item.PageUrl == "https://acg.rip/t/2");
        });
        Test("Torznab feed: enclosure download link, attributes, peers to leechers and comments page", () =>
        {
            var item = FeedService.Parse($"""
                <rss xmlns:torznab="http://torznab.com/schemas/2015/feed"><channel><item><title>Show S01E03</title>
                <guid>https://indexer.example/details/3</guid><link>http://prowlarr:9696/1/download?apikey=k&amp;link=x</link>
                <comments>https://indexer.example/details/3</comments><size>2147483648</size>
                <enclosure url="http://prowlarr:9696/1/download?apikey=k&amp;link=x" length="0" type="application/x-bittorrent"/>
                <torznab:attr name="seeders" value="40"/><torznab:attr name="peers" value="55"/><torznab:attr name="infohash" value="{Hash}"/>
                <torznab:attr name="magneturl" value="magnet:?xt=urn:btih:{Hash}"/></item></channel></rss>
                """, "http://prowlarr:9696/1/api").Items.Single();
            Check(item.Url.StartsWith("http://prowlarr:9696/1/download") && item.PageUrl == "https://indexer.example/details/3");
            Check(item.Size == "2147483648" && item.Seeders == 40 && item.Leechers == 15 && item.InfoHash == Hash);
            var magnet = FeedService.Parse($"<rss><channel><item><title>T</title><link>https://indexer.example/details/4</link><attr name='magneturl' value='magnet:?xt=urn:btih:{Hash}'/><attr name='size' value='1048576'/></item></channel></rss>", "http://jackett:9117/api").Items.Single();
            Check(magnet.Url.StartsWith("magnet:") && magnet.Size == "1048576" && magnet.PageUrl == "https://indexer.example/details/4");
        });
        Test("Kisssub show page becomes a magnet while keeping the legacy dedupe key", () =>
        {
            var page = $"https://www.kisssub.org/show-{Hash.ToUpperInvariant()}.html";
            var item = FeedService.Parse($"<rss><channel><item><title>番剧 03</title><link>{page}</link></item></channel></rss>", "https://www.kisssub.org/rss.xml").Items.Single();
            Check(item.Url.StartsWith("magnet:?xt=urn:btih:" + Hash + "&dn=") && item.PageUrl == page && item.InfoHash == Hash);
            Check(item.Key == Key(page), "Existing subscription history must keep matching");
        });
        Test("Info hash without any link synthesizes a magnet", () =>
        {
            var item = FeedService.Parse($"<rss><channel><item><guid>x</guid><title>Raw</title><infoHash>{Hash}</infoHash></item></channel></rss>", "https://example.com").Items.Single();
            Check(item.Url == $"magnet:?xt=urn:btih:{Hash}&dn=Raw");
        });
        Test("Plain feeds are unchanged: enclosure URL, key and size", () =>
        {
            var item = FeedService.Parse("<rss><channel><item><title>E01</title><link>https://example.com/page</link><enclosure url='https://example.com/file.bin' length='4096'/></item></channel></rss>", "https://example.com").Items.Single();
            Check(item.Url == "https://example.com/file.bin" && item.Size == "4096" && item.Key == Key("https://example.com/file.bin") && item.PageUrl == "https://example.com/page");
            Check(FeedService.Parse("<rss><channel><item><title>x</title><link>javascript:alert(1)</link></item></channel></rss>", "https://example.com").Items.Count == 0);
        });
        Test("Mikan feed: publish time from <torrent> is China time", () =>
        {
            var item = FeedService.Parse($"""
                <rss version="2.0"><channel><item><guid isPermaLink="false">[组] 作品 01</guid><link>https://mikanani.me/Home/Episode/{Hash}</link><title>[组] 作品 01</title>
                <torrent xmlns="https://mikanani.me/0.1/"><link>https://mikanani.me/Home/Episode/{Hash}</link><contentLength>8160437760</contentLength><pubDate>2026-10-17T23:42:00</pubDate></torrent>
                <enclosure type="application/x-bittorrent" length="8160437760" url="https://mikanani.me/Download/20261017/{Hash}.torrent" /></item></channel></rss>
                """, "https://mikanani.me/RSS/Search?searchstr=x").Items.Single();
            Check(item.Published == new DateTimeOffset(2026, 10, 17, 15, 42, 0, TimeSpan.Zero) && item.Size == "8160437760");
            Check(item.Url.EndsWith(".torrent") && item.PageUrl == $"https://mikanani.me/Home/Episode/{Hash}");
            var plain = FeedService.Parse("<rss><channel><item><title>T</title><pubDate>Mon, 05 Oct 2026 12:00:00 +0000</pubDate><torrent><pubDate>2020-01-01T00:00:00</pubDate></torrent><enclosure url='https://e.example/a.torrent'/></item></channel></rss>", "https://e.example").Items.Single();
            Check(plain.Published == new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero), "A standard pubDate wins");
        });
        Test("Mikan search page: bangumi list with posters, entities and duplicates", () =>
        {
            var cards = MikanCalendarParser.ParseSearch("""
                <ul class="list-inline an-ul"><li><a href="/Home/Bangumi/3141" target="_blank"><span data-src="/images/Bangumi/202309/a.jpg?width=400&amp;height=400" class="b-lazy"></span>
                <div class="an-info"><div class="an-text" title="&#x846C;&#x9001;&#x7684;&#x8299;&#x8389;&#x83B2;">&#x846C;&#x9001;</div></div></a></li>
                <li><a href="/Home/Bangumi/3821"><div class="an-text">Second &amp; Season</div></a></li><li><a href="/Home/Bangumi/3141"><div class="an-text" title="dup">dup</div></a></li>
                <li><a href="/Home/Bangumi/x"><div class="an-text">bad</div></a></li></ul>
                <a href="/Home/Bangumi/999">outside the list</a><div class="episode-table"></div>
                """, "https://mikan.example");
            Check(cards.Select(c => c.Id).SequenceEqual(["3141", "3821"]));
            Check(cards[0].Name == "葬送的芙莉莲" && cards[0].Url == "https://mikan.example/Home/Bangumi/3141");
            Check(cards[0].Image == "/api/anime/image?path=%2Fimages%2FBangumi%2F202309%2Fa.jpg%3Fwidth%3D400%26height%3D400", "Posters are served through this server");
            Check(cards[1].Name == "Second & Season" && cards[1].Image == "" && cards[1].HasReleases);
            Check(MikanCalendarParser.ParseSearch("<html><p>没有结果</p></html>", "https://mikan.example").Count == 0);
        });
        Test("Torznab error document is reported instead of an empty feed", () =>
            Throws<InvalidDataException>(() => FeedService.Parse("<?xml version='1.0'?><error code='100' description='Invalid API Key'/>", "http://prowlarr:9696/1/api")));
        Test("Size parser handles binary units, separators and placeholders", () =>
        {
            Check(FeedService.ParseSize("320.5 MiB") == "336068608" && FeedService.ParseSize("2 TB") == "2199023255552" && FeedService.ParseSize("1,5 GB") == "1610612736");
            Check(FeedService.ParseSize("1,234,567") == "1234567" && FeedService.ParseSize("512 bytes") == "512" && FeedService.ParseSize("1") == null);
            Check(FeedService.ParseSize("abc") == null && FeedService.ParseSize("") == null && FeedService.ParseSize("1 iB") == null);
        });

        var settings = new WebSettings();
        settings.AnimeSources.Torznab.Add(new() { Id = "p", Name = "Prowlarr", Url = "http://prowlarr:9696/1/api", ApiKey = "secret key" });
        Test("Torznab API key is added only to requests for the configured endpoint", () =>
        {
            Check(TorznabUrls.WithApiKey("http://prowlarr:9696/1/api?t=search&q=x", settings) == "http://prowlarr:9696/1/api?t=search&q=x&apikey=secret%20key");
            Check(TorznabUrls.WithApiKey("http://PROWLARR:9696/1/api/?q=x", settings).EndsWith("apikey=secret%20key"));
            Check(TorznabUrls.WithApiKey("http://prowlarr:9696/2/api?q=x", settings) == "http://prowlarr:9696/2/api?q=x");
            Check(TorznabUrls.WithApiKey("http://prowlarr:9696/1/api?apikey=own", settings) == "http://prowlarr:9696/1/api?apikey=own");
            Check(TorznabUrls.WithApiKey("https://acg.rip/.xml?term=x", settings) == "https://acg.rip/.xml?term=x");
        });
        Test("API keys are masked for display and backups", () =>
        {
            Check(TorznabUrls.Mask("http://p/1/download?apikey=abc&link=x#f") == "http://p/1/download?apikey=***&link=x#f");
            Check(TorznabUrls.Mask("http://j/dl/a/?jackett_apikey=abc&path=y") == "http://j/dl/a/?jackett_apikey=***&path=y");
            Check(TorznabUrls.Mask("https://example.com/a.torrent") == "https://example.com/a.torrent");
        });
        Test("Search URLs: escaping, mirrors with path prefixes, categories and secret-free Torznab subscriptions", () =>
        {
            var web = new WebSettings { MikanSites = ["https://mikan.example"], AnimeSources = new() { Acgnx = new() { Enabled = true, BaseUrl = "" }, Dmhy = new() { Enabled = true, BaseUrl = "https://mirror.example/dmhy/" } } };
            var sources = web.AnimeSources;
            sources.Torznab.Add(new() { Id = "p", Name = "Prowlarr", Url = "http://prowlarr:9696/1/api", ApiKey = "k", Categories = "5070,5000" });
            sources.Torznab.Add(new() { Id = "off", Name = "Off", Url = "http://off/api", Enabled = false });
            var enabled = AnimeSearchService.Enabled(web).ToDictionary(s => s.Id);
            Check(enabled.Keys.SequenceEqual(["mikan", "acgrip", "nyaa", "dmhy", "acgnx", "torznab:p"]));
            var query = new AnimeSearchQuery("葬送 & 01");
            Check(enabled["mikan"].FeedUrl(query) == "https://mikan.example/RSS/Search?searchstr=%E8%91%AC%E9%80%81%20%26%2001");
            Throws<ArgumentException>(() => enabled["mikan"].FeedUrl(query with { Category = "2" }));
            sources.Mikan.Enabled = false;
            Check(AnimeSearchService.Enabled(web)[0].Id == "acgrip");
            Check(enabled["acgrip"].FeedUrl(query) == "https://acg.rip/.xml?term=%E8%91%AC%E9%80%81%20%26%2001");
            Check(enabled["acgrip"].FeedUrl(query with { Category = "1" }).StartsWith("https://acg.rip/1.xml?term="));
            Check(enabled["nyaa"].FeedUrl(query with { Category = "1_3", Filter = "2" }).EndsWith("&c=1_3&f=2"));
            Check(enabled["nyaa"].FeedUrl(query).EndsWith("&c=1_0&f=0"));
            Check(enabled["dmhy"].FeedUrl(query with { Category = "2" }) == "https://mirror.example/dmhy/topics/rss/rss.xml?keyword=%E8%91%AC%E9%80%81%20%26%2001&sort_id=2");
            Check(enabled["acgnx"].FeedUrl(query).StartsWith("https://share.acgnx.se/rss.xml?keyword="));
            Throws<ArgumentException>(() => enabled["nyaa"].FeedUrl(query with { Category = "1_0&x=y" }));
            Throws<ArgumentException>(() => enabled["acgnx"].FeedUrl(query with { Category = "2" }));
            var torznab = enabled["torznab:p"].FeedUrl(query);
            Check(torznab == "http://prowlarr:9696/1/api?t=search&cat=5070%2C5000&q=%E8%91%AC%E9%80%81%20%26%2001" && !torznab.Contains("apikey"));
        });
        Test("Prefetch: Mikan always, other torrent and Torznab links follow the switch", () =>
        {
            var download = new Uri("https://example.com/download?id=1");
            Check(TorrentDownloadService.Matches(new Uri("https://mikanani.me/Download/a.torrent"), settings));
            Check(TorrentDownloadService.Matches(new Uri("https://nyaa.si/download/1.torrent"), settings));
            Check(TorrentDownloadService.Matches(new Uri("http://prowlarr:9696/1/download?link=x"), settings));
            Check(!TorrentDownloadService.Matches(new Uri("https://example.com/file.zip"), settings));
            Check(!TorrentDownloadService.Matches(download, settings));
            Check(TorrentDownloadService.Matches(download, settings, hasTorrentType: true));
            Check(!TorrentDownloadService.Matches(new Uri("magnet:?xt=urn:btih:" + Hash), settings, hasTorrentType: true));
            settings.ProxyTorrentDownloads = false;
            Check(TorrentDownloadService.Matches(new Uri("https://mikanani.me/Download/a.torrent"), settings));
            Check(TorrentDownloadService.Matches(new Uri("https://mikanani.me/Download/123"), settings, hasTorrentType: true));
            Check(!TorrentDownloadService.Matches(new Uri("https://nyaa.si/download/1.torrent"), settings));
            Check(!TorrentDownloadService.Matches(new Uri("http://prowlarr:9696/1/download?link=x"), settings));
            Check(!TorrentDownloadService.Matches(download, settings, hasTorrentType: true));
            settings.ProxyTorrentDownloads = true;
        });
        Test("Torznab endpoint validation keeps keys out of URLs and normalizes categories", () =>
        {
            var endpoint = new TorznabEndpoint { Name = " Jackett ", Url = " http://jackett:9117/api/v2.0/indexers/all/results/torznab/api ", Categories = " 5070, 5000 " };
            Validation.Torznab(endpoint);
            Check(endpoint.Name == "Jackett" && endpoint.Categories == "5070,5000" && endpoint.Url.StartsWith("http://jackett"));
            Throws<ArgumentException>(() => Validation.Torznab(new TorznabEndpoint { Url = "http://p/api?apikey=x" }));
            Throws<ArgumentException>(() => Validation.Torznab(new TorznabEndpoint { Url = "http://p/api", Categories = "anime" }));
            Throws<ArgumentException>(() => Validation.Torznab(new TorznabEndpoint { Url = "ftp://p/api" }));
            Throws<ArgumentException>(() => Validation.AnimeSources(new AnimeSourcesSettings { Nyaa = new() { Enabled = true, BaseUrl = "javascript:alert(1)" } }));
        });
        Test("Mikan sites: old main site and torrent fallback become the list, and are not written back", () =>
        {
            WebSettings Load(string json) => JsonSerializer.Deserialize<WebSettings>(json, StateStore.Json)!;
            var both = Load("{\"mikanBaseUrl\":\"https://mirror.example/ \",\"mikanFallbackUrl\":\"https://mikanani.me\"}");
            Check(both.MikanSites.SequenceEqual(["https://mirror.example", "https://mikanani.me"]));
            var saved = JsonSerializer.Serialize(both, StateStore.Json);
            Check(!saved.Contains("mikanBaseUrl") && !saved.Contains("mikanFallbackUrl") && Load(saved).MikanSites.SequenceEqual(both.MikanSites));
            Check(Load("{\"mikanBaseUrl\":\"https://mikanime.tv\",\"mikanFallbackUrl\":\"\"}").MikanSites.SequenceEqual(["https://mikanime.tv"]));
            Check(Load("{\"mikanBaseUrl\":\"https://mikanime.tv\",\"mikanFallbackUrl\":\"https://MIKANIME.tv/\"}").MikanSites.Count == 1);
            Check(Load("{}").MikanSites.SequenceEqual(WebSettings.DefaultMikanSites) && Load("{\"mikanSites\":null}").MikanSites.Count == 2);
            Check(Load("{\"mikanSites\":[\"https://a.example\"]}").MikanSites.SequenceEqual(["https://a.example"]));
        });
        Test("Mikan sites: validation keeps origins only, in order and without duplicates", () =>
        {
            Check(Validation.MikanSites([" https://mikanani.me/ ", "", null, "https://MIKANANI.me", "http://127.0.0.1:8081"]).SequenceEqual(["https://mikanani.me", "http://127.0.0.1:8081"]));
            Throws<ArgumentException>(() => Validation.MikanSites(["https://mirror.example/mikan"]));
            Throws<ArgumentException>(() => Validation.MikanSites(["https://mirror.example/?a=1"]));
            Throws<ArgumentException>(() => Validation.MikanSites(["ftp://mirror.example"]));
            Throws<ArgumentException>(() => Validation.MikanSites(["  "]));
            Throws<ArgumentException>(() => Validation.MikanSites(Enumerable.Range(1, 11).Select(i => $"https://m{i}.example")));
        });
        Test("Mikan sites: official and configured addresses are Mikan links, moved with path and query", () =>
        {
            var web = new WebSettings { MikanSites = ["https://mirror.example:8443"] };
            Check(MikanSites.IsMikan(new Uri("https://mikanani.me/RSS/Bangumi?bangumiId=1"), web) && MikanSites.IsMikan(new Uri("http://MIKANIME.tv/x"), web));
            Check(MikanSites.IsMikan(new Uri("https://mirror.example:8443/RSS/x"), web) && !MikanSites.IsMikan(new Uri("https://mirror.example/RSS/x"), web));
            Check(!MikanSites.IsMikan(new Uri("https://acg.rip/.xml"), web) && !MikanSites.IsMikan(new Uri("ftp://mikanani.me/a"), web));
            Check(MikanSites.Move(new Uri("https://mikanani.me/RSS/Bangumi?bangumiId=1&subgroupid=2#x"), "http://127.0.0.1:81").AbsoluteUri == "http://127.0.0.1:81/RSS/Bangumi?bangumiId=1&subgroupid=2");
            Check(TorrentDownloadService.IsMikan(new Uri("https://mirror.example:8443/Download/a.torrent"), web) && !TorrentDownloadService.IsMikan(new Uri("https://mikanani.me/Home/Bangumi/1"), web));
        });
        Test("Mikan posters: image paths only, served through this server and mapped back", () =>
        {
            Check(MikanCalendarParser.PosterPath("/images/Bangumi/a.jpg?width=400&amp;height=560") == "/images/Bangumi/a.jpg?width=400&height=560");
            Check(MikanCalendarParser.PosterPath("https://mikanani.me/images/Bangumi/a.jpg?x=1") == "/images/Bangumi/a.jpg?x=1");
            foreach (var bad in new[] { "/poster.svg", "javascript:alert(1)", "/images/../state.json", "/images//evil.example/a", "/images\\a", "", null })
                Check(MikanCalendarParser.PosterPath(bad) == null && MikanCalendarParser.Poster(bad) == "", "Rejected: " + bad);
            var poster = MikanCalendarParser.Poster("/images/Bangumi/a b.jpg?w=1&h=2");
            Check(poster == "/api/anime/image?path=%2Fimages%2FBangumi%2Fa%20b.jpg%3Fw%3D1%26h%3D2" && MikanCalendarParser.PosterPathOf(poster) == "/images/Bangumi/a b.jpg?w=1&h=2");
            Check(MikanCalendarParser.PosterPathOf("https://elsewhere.example/a.jpg") == null);
            // Thumbnails ask Mikan for their own size, cropped to 2:3, whatever size the calendar card used.
            Check(MikanCalendarParser.PosterAt("/images/Bangumi/a.jpg?width=400&height=400&format=webp", 96) == "/images/Bangumi/a.jpg?width=96&height=144&format=webp");
            Check(MikanCalendarParser.PosterAt("/images/Bangumi/a.jpg", 144) == "/images/Bangumi/a.jpg?width=144&height=216&format=webp");
            Check(MikanService.PosterWidths.SequenceEqual([96, 144]));
        });
        Test("Subscription names from the feed: Mikan works and groups, search keywords, titles, sites", () =>
        {
            FeedPreview Feed(string title, params string[] items) => new(title, items.Select((t, i) => new FeedItem(i.ToString(), t, "https://e.example/" + i, null, "")).ToList());
            Check(SubscriptionService.SuggestName("https://mikanani.me/RSS/Bangumi?bangumiId=3821", Feed("Mikan Project - 葬送的芙莉莲 第二季")) == "葬送的芙莉莲 第二季");
            Check(SubscriptionService.SuggestName("https://mikanani.me/RSS/Bangumi?bangumiId=3821&subgroupid=583", Feed("Mikan Project - 葬送的芙莉莲 第二季", "[ANi] Sousou no Frieren - 38 [1080P]")) == "葬送的芙莉莲 第二季 · ANi");
            Check(SubscriptionService.SuggestName("https://mikanani.me/RSS/Bangumi?bangumiId=1&subgroupid=2", Feed("Mikan Project - 作品", "【喵萌奶茶屋】★01月新番★[作品][01]")) == "作品 · 喵萌奶茶屋");
            Check(SubscriptionService.SuggestName("https://mikanani.me/RSS/Bangumi?bangumiId=1&subgroupid=2", Feed("Mikan Project - 作品", "作品 01 无字幕组前缀")) == "作品");
            Check(SubscriptionService.SuggestName("https://mikanani.me/RSS/Search?searchstr=%E8%91%AC%E9%80%81", Feed("Mikan Project - 搜索结果:葬送")) == "葬送 · Mikan");
            Check(SubscriptionService.SuggestName("https://www.acg.rip/.xml?term=frieren%201080p", Feed("ACG.RIP")) == "frieren 1080p · acg.rip");
            Check(SubscriptionService.SuggestName("https://nyaa.si/?page=rss&q=Frieren&c=1_0&f=0", null) == "Frieren · nyaa.si");
            Check(SubscriptionService.SuggestName("https://example.com/feed.xml", Feed("  My   Feed  ")) == "My Feed");
            Check(SubscriptionService.SuggestName("https://example.com/feed.xml", null) == "example.com");
            Check(SubscriptionService.SuggestName("https://example.com/feed.xml", Feed(new string('长', 100))).Length == 80);
        });
        Test("Old and null source settings deserialize to defaults", () =>
        {
            var old = JsonSerializer.Deserialize<WebSettings>("{\"proxyUrl\":\"\"}", StateStore.Json)!;
            Check(old.ProxyTorrentDownloads && old.AnimeSources.Mikan.Enabled && old.AnimeSources.AcgRip.Enabled && !old.AnimeSources.Acgnx.Enabled && old.AnimeSources.Torznab.Count == 0);
            var nulls = JsonSerializer.Deserialize<WebSettings>("{\"animeSources\":{\"nyaa\":null,\"torznab\":null}}", StateStore.Json)!;
            Check(nulls.AnimeSources.Torznab.Count == 0 && !nulls.AnimeSources.Nyaa.Enabled && nulls.AnimeSources.Dmhy.Enabled);
            Check(JsonSerializer.Deserialize<WebSettings>("{\"animeSources\":null}", StateStore.Json)!.AnimeSources.Nyaa.Enabled);
        });
        return count;
    }
}
