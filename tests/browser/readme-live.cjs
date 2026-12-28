// Read-only external inputs for README captures. Only the local queue, subscription states and watch history
// are staged. No video, torrent, music, subscription or AI work is requested from a live service.
const assert = require('node:assert/strict');

const minute = 60000;
const ago = minutes => new Date(Date.now() - minutes * minute).toISOString();
const MB = 1024 * 1024;
const pad = n => String(n).padStart(2, '0');

async function loadDemo(client, base) {
    async function get(url, options = {}) {
        const response = await client.fetch(url, { timeout: 35000, maxRetries: 2, ...options });
        if (!response.ok()) throw Error(url + ' returned HTTP ' + response.status());
        return response;
    }
    async function api(endpoint, method = 'GET', data) {
        const response = await get(base + '/api' + endpoint, { method, headers: { 'X-Aelora': '1' }, data });
        if (method !== 'PUT') return response.json();
    }
    async function image(url) {
        const response = await get(url);
        const type = response.headers()['content-type'].split(';')[0];
        const bytes = await response.body();
        assert(/^image\/(jpeg|png|webp)$/.test(type) && bytes.length > 1000, 'No usable picture at ' + url);
        return 'data:' + type + ';base64,' + bytes.toString('base64');
    }
    // integration.py --serve creates an isolated, disposable instance whose default source is a test fixture.
    const { settings } = await api('/state');
    settings.mikanSites = process.env.MIKAN_TEST_URL
        ? [process.env.MIKAN_TEST_URL]
        : ['https://mikanime.tv', 'https://mikanani.me'];
    await api('/settings', 'PUT', settings);
    const now = new Date();
    const season = ['冬', '春', '夏', '秋'][Math.floor(now.getMonth() / 3)];
    const cards = await api('/anime?year=' + now.getFullYear() + '&season=' + encodeURIComponent(season));
    assert(cards.length > 0, 'Mikan returned an empty season');
    console.log('Mikan', now.getFullYear(), season, cards.length);
    const feeds = [];
    for (const card of cards.filter(c => c.hasReleases && c.image).slice(0, 16)) {
        const detail = await api('/anime/' + card.id + '?generateAi=false');
        for (const group of detail.groups.slice(0, 2)) {
            const feed = await api('/subscriptions/preview', 'POST', {
                url: group.url,
                filter: '',
                isFilterRegex: false
            });
            const items = feed.items.map(x => x.item).filter(x => x.title && Number(x.size) > 0);
            if (!items.length) continue;
            feeds.push({ card, detail, group, items });
            break;
        }
        if (feeds.length >= 6) break;
    }
    assert(feeds.length >= 6, 'Not enough live Mikan feeds for the screenshots');
    const featured =
        feeds.find(({ detail }) => detail.summary && /[的了一是为]/.test(detail.summary)) ||
        feeds.find(({ detail }) => detail.summary);
    assert(featured, 'No live Mikan synopsis available');
    const subscriptions = feeds.map(({ card, group, items }, i) => ({
        id: card.id,
        name: card.name + ' · ' + group.name,
        mikanId: card.id,
        url: group.url,
        nodeId: 'nas',
        enabled: i !== 5,
        posters: [`/api/anime/${card.id}/poster`],
        filter: items[0].title.match(/1080p|720p|HEVC/i)?.[0] || '',
        excludeFilter: '',
        lastChecked: ago(i === 5 ? 2200 : 4),
        history: items.slice(0, 12).map(x => ({ title: x.title, time: x.published, skipped: false }))
    }));
    function task(i, status, ratio, down = 0, up = 0) {
        const { title, size } = feeds[i].items[0];
        return {
            gid: 'a' + String(i + 1).padStart(15, '0'),
            status,
            totalLength: size,
            completedLength: String(Math.round(Number(size) * ratio)),
            downloadSpeed: String(Math.round(down * MB)),
            uploadSpeed: String(Math.round(up * MB)),
            bittorrent: { info: { name: title } }
        };
    }
    const tasks = {
        nodeId: 'nas',
        stats: { downloadSpeed: Math.round(34.8 * MB), uploadSpeed: Math.round(1.7 * MB), numActive: 3, numWaiting: 1 },
        active: [
            task(0, 'active', 0.724, 18.6, 1.2),
            task(1, 'active', 0.417, 9.8),
            task(2, 'active', 0.235, 6.4, 0.5)
        ],
        waiting: [task(3, 'waiting', 0), task(4, 'paused', 0.58)],
        stopped: [task(5, 'complete', 1)]
    };

    // Official episode stills for the four "continue watching" items, keyed by Bangumi subject.
    const stills = new Map([
        [400602, [6, 'https://frieren-anime.jp/wp-content/uploads/2023/10/01_02.jpg']],
        [328609, [4, 'https://bocchi.rocks/tv/story/SYS/CONTENTS/story_2406_photo_1666676729280211323']],
        [425909, [3, 'https://yorukura-anime.com/assets/images/story/03_03.jpg']],
        [292970, [5, 'https://majotabi.jp/assets/story/5_3.jpg']]
    ]);
    const works = [];
    for (const id of [400602, 328609, 425909, 292970, 404804, 253, 290426, 296870, 160209, 311, 295]) {
        const subject = await (await get('https://api.bgm.tv/v0/subjects/' + id)).json();
        assert.equal(subject.type, 2, 'Expected a Bangumi animation subject');
        const movie = subject.platform === '剧场版';
        const title = subject.name_cn || subject.name;
        const poster = await image(subject.images.common);
        const index = works.length;
        const [resumeAt, stillUrl] = stills.get(id) || [];
        const updatedAt = ago((index + 1) * 180);
        const series = {
            id: String(id),
            title,
            originalTitle: subject.name,
            category: movie ? 'Movie' : 'Anime',
            directory: title,
            year: Number(subject.date.slice(0, 4)),
            season: movie ? 0 : 1,
            status: 'Matched',
            score: subject.rating.score,
            totalEpisodes: subject.eps,
            episodeCount: subject.eps,
            watchedCount: resumeAt ? resumeAt - 1 : 0,
            poster,
            fanart: stillUrl ? await image(stillUrl) : null,
            updatedAt,
            addedAt: updatedAt,
            playedAt: resumeAt ? updatedAt : null
        };
        const metadata = {
            source: 'bangumi',
            sourceId: String(id),
            name: subject.name,
            nameCn: title,
            summary: subject.summary,
            airDate: subject.date,
            totalEpisodes: subject.eps,
            score: subject.rating.score,
            url: 'https://bgm.tv/subject/' + id
        };
        let episodes = [];
        if (resumeAt) {
            const list = await (
                await get('https://api.bgm.tv/v0/episodes?subject_id=' + id + '&type=0&limit=100')
            ).json();
            episodes = list.data
                .filter(e => Number.isInteger(e.sort) && e.sort > 0)
                .map(e => {
                    const duration = e.duration.split(':').reduce((n, v) => n * 60 + Number(v), 0);
                    const watched = e.sort < resumeAt;
                    const position = watched
                        ? duration
                        : e.sort === resumeAt
                          ? Math.round(duration * (0.51 - index * 0.08))
                          : 0;
                    return {
                        id: String(e.id),
                        name: title + ' - ' + pad(e.sort) + '.mkv',
                        title: e.name_cn || e.name,
                        kind: 'Episode',
                        number: e.sort,
                        airDate: e.airdate,
                        position,
                        duration,
                        watched
                    };
                });
        }
        const resume = episodes.find(e => e.number === resumeAt);
        if (resumeAt) assert(resume?.title && resume.duration, 'Missing episode for ' + title);
        works.push({ series, metadata, episodes, resume });
    }
    console.log('Bangumi', works.map(w => w.series.title).join(' / '));
    const first = works[0],
        e = first.resume;
    const playback = { ...e, position: 0 };
    const overview = {
        status: { enabled: true, fetchMetadata: true, pending: 0, scanning: false },
        aiScraping: [],
        series: works.map(w => w.series),
        continueWatching: works.filter(w => w.resume).map(w => ({ seriesId: w.series.id, episode: w.resume }))
    };
    const endpoints = new Map([
        ['/subscriptions', subscriptions],
        ['/tasks', tasks],
        ['/library', overview],
        ['/library/' + first.series.id, first],
        [
            '/library/episodes/' + e.id,
            {
                series: first.series,
                episode: playback,
                episodes: first.episodes.map(ep => (ep.id === e.id ? playback : ep)),
                previous: first.episodes.find(a => a.number === e.number - 1).id,
                next: first.episodes.find(a => a.number === e.number + 1).id,
                subtitles: [],
                stream: '/preview/episode'
            }
        ],
        ['/library/episodes/' + e.id + '/media', { available: false }]
    ]);
    async function stage(page) {
        await page.route('**/api/**', async route => {
            const req = route.request(),
                endpoint = new URL(req.url()).pathname.slice(4);
            if (req.method() === 'GET' && endpoints.has(endpoint))
                return route.fulfill({ json: endpoints.get(endpoint) });
            if (endpoint === '/state') {
                const response = await route.fetch(),
                    json = await response.json();
                json.nodes = [{ id: 'nas', name: '家庭 NAS' }];
                json.selectedNodeId = 'nas';
                return route.fulfill({ response, json });
            }
            // Calendar, details, badges and posters always use the running Aelora app.
            return route.continue();
        });
    }
    return { stage, featured: featured.card.id, still: first.series.fanart, work: first.series.id, episode: e.id };
}
module.exports = loadDemo;
