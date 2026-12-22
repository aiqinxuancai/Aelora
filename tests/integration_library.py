"""Media library checks: scanning, categories, playback, transcoding and online danmaku."""
import hashlib
import json
import math
import re
import subprocess
import sys
import time
from pathlib import Path
from urllib import request, error, parse

from integration_harness import BGM_AGENTS, DANMAKU_PC_REQUESTS, DANMAKU_PC_TOKEN, DANMAKU_PC_VIDEO, DANMAKU_PC_XML, DANMAKU_XML, NOTIFICATIONS, PAYLOAD


def check_library(api, fixture, data, base):
    """Media library: subscription folder → Mikan page → Bangumi subject, search fallback, poster cache and manual match."""
    downloads = Path(data) / 'downloads'

    def touch(path):
        target = downloads / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(b'video')

    config = api('/state')['settings']
    library = config['library']
    assert library['enabled'] and library['fetchMetadata'] and library['bangumiApiUrl'] == 'https://api.bgm.tv', library
    api('/settings', 'PUT', {**config, 'library': {**library, 'scanIntervalMinutes': 1}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'bangumiApiUrl': 'file:///etc/passwd'}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'bangumiApiUrl': fixture + '/bgm'}})
    sub = api('/subscriptions', 'POST', {'name': '测试番剧 · Fixture Group', 'url': fixture + '/RSS/123?group=library', 'nodeId': 'local', 'namePath': '测试番剧', 'season': 1, 'mikanId': '123', 'enabled': False})
    assert sub['mikanId'] == '123' and sub['bgmId'] is None, sub
    for episode in (1, 2, 3):
        touch(f'测试番剧/Season 1/[Fixture] 测试番剧 - {episode:02d} [1080p].mkv')
    touch('测试番剧/Season 1/[Fixture] 测试番剧 - 03 [1080p].mkv.aria2')  # still downloading
    touch('测试番剧/Season 1/[Fixture] 测试番剧 - 01 [1080p].ass')
    (downloads / '测试番剧/Season 1/[Fixture] 测试番剧 - 01 [1080p].danmaku.xml').write_text(DANMAKU_XML, encoding='utf-8')
    touch('[ANi] Search Show - 05 [1080P].mp4')
    status = api('/library/scan', 'POST')
    assert status['series'] == 2 and status['episodes'] == 3 and status['lastScan'], status
    for _ in range(150):
        overview = api('/library')
        if all(s['status'] != 'Pending' for s in overview['series']):
            break
        time.sleep(.2)
    series = {s['folderTitle']: s for s in overview['series']}
    work = series['测试番剧']
    assert work['status'] == 'Matched' and work['matchedBy'] == 'Mikan' and work['bgmId'] == 9001 and work['subscriptionId'] == sub['id'], work
    assert work['title'] == '测试番剧中文名' and work['score'] == 7.5 and work['episodeCount'] == 2 and work['latestEpisode'] == 2, work
    poster, headers = api(work['poster'].removeprefix('/api'), raw=True)
    assert poster.startswith(b'\x89PNG') and headers['Content-Type'] == 'image/png' and 'max-age' in headers['Cache-Control'], headers
    detail = api('/library/' + work['id'])
    assert [e['title'] for e in detail['episodes']] == ['第一集', '第二集'] and detail['metadata']['url'] == 'https://bgm.tv/subject/9001', detail
    assert next(s for s in api('/subscriptions') if s['id'] == sub['id'])['bgmId'] == 9001  # Mikan match kept on the subscription
    loose = series['Search Show']
    assert loose['status'] == 'Matched' and loose['matchedBy'] == 'Search' and loose['bgmId'] == 9002, loose
    assert loose['poster'] == '', loose  # SVG artwork is refused
    api('/library/' + loose['id'] + '/poster', expected=404)
    assert BGM_AGENTS and all('Aelora' in agent for agent in BGM_AGENTS), BGM_AGENTS

    manual = api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 9001})
    assert manual['series']['manualMatch'] and manual['series']['bgmId'] == 9001 and manual['series']['status'] == 'Matched', manual
    api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': -1}, expected=400)
    missing = api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 404404})
    assert missing['series']['status'] == 'Failed' and missing['series']['error'], missing
    api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 9001})
    api('/library/missing', expected=404)
    api('/library/0123456789abcdef/poster', expected=404)
    api('/library/..%2Fstate/poster', expected=404)
    api('/library/scan', 'POST')
    assert next(s for s in api('/library')['series'] if s['id'] == loose['id'])['manualMatch']

    check_playback(api, fixture, base, work, touch)
    first, second = detail['episodes']
    unmatched = api('/library/' + loose['id'])['episodes'][0]
    check_online_danmaku(api, fixture, first['id'], second['id'], unmatched['id'])

    # A subscription form opened before the match must not erase it; another Mikan work clears it.
    current = next(s for s in api('/subscriptions') if s['id'] == sub['id'])
    assert api('/subscriptions', 'POST', {**current, 'bgmId': None})['bgmId'] == 9001
    assert api('/subscriptions', 'POST', {**current, 'mikanId': '456'})['bgmId'] is None

    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'enabled': False}})
    api('/library/scan', 'POST', expected=400)
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'enabled': True}})
    api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS media library: subscription folders, Mikan -> Bangumi, search fallback, posters, manual match, settings validation')


def check_categories(api, fixture, data):
    """Library folders and categories, AI scraping with a scripted model (manual and automatic), search provider settings."""
    downloads, external = Path(data) / 'downloads', Path(data) / 'external-movies'

    def touch(path):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b'video')

    def wait(predicate, what):
        for _ in range(150):
            value = predicate()
            if value:
                return value
            time.sleep(.2)
        raise AssertionError('timed out waiting for ' + what)

    def text(path, what):
        return wait(lambda: path.read_text(encoding='utf-8') if path.exists() else None, what)

    # NFO for Jellyfin / Emby / Kodi, written when the first-phase work matched (subject 9001 with episode titles and a PNG poster).
    show = downloads / '测试番剧'
    nfo = text(show / 'tvshow.nfo', 'tvshow.nfo')
    assert 'Written by Aelora' in nfo and '<title>测试番剧中文名</title>' in nfo and '<uniqueid type="bangumi" default="true">9001</uniqueid>' in nfo and '<plot>测试简介</plot>' in nfo, nfo
    assert (show / 'poster.png').read_bytes().startswith(b'\x89PNG') and (show / 'season01-poster.png').exists(), sorted(p.name for p in show.iterdir())
    assert '<seasonnumber>1</seasonnumber>' in text(show / 'Season 1' / 'season.nfo', 'season.nfo')
    episode = text(show / 'Season 1' / '[Fixture] 测试番剧 - 01 [1080p].nfo', 'episode NFO')
    assert '<title>第一集</title>' in episode and '<episode>1</episode>' in episode and '<aired>2026-10-01</aired>' in episode, episode

    config = api('/state')['settings']
    library = config['library']
    assert config['searchProvider'] == 'keenable' and config['keenableApiKey'] == '' and config['fetchProvider'] == 'direct' and library['writeNfo'], config['searchProvider']
    api('/settings', 'PUT', {**config, 'fetchProvider': 'browser'}, expected=400)
    for invalid in ('google', 'bing'):
        api('/settings', 'PUT', {**config, 'searchProvider': invalid}, expected=400)
    assert [(f['id'], f['path'], f['category']) for f in library['folders']] == [('downloads', '', 'Anime'), ('tvshows', 'tvshows', 'Series'), ('movies', 'movies', 'Movie')], library['folders']
    api('/settings', 'PUT', {**config, 'library': {**library, 'folders': library['folders'] + [{'id': '', 'path': str(downloads / 'movies'), 'category': 'Movie'}]}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'folders': library['folders'] + [{'id': '', 'path': 'x', 'category': 'Music'}]}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'aiScrape': False, 'folders': library['folders'] + [{'id': '', 'path': str(external), 'category': 'Movie'}]}})
    folders = api('/state')['settings']['library']['folders']
    outside = folders[3]['id']
    assert outside.startswith('f') and folders[3]['path'] == str(external) and folders[3]['category'] == 'Movie', folders

    touch(downloads / 'tvshows' / 'AI 作品' / 'Season 1' / 'AI.Show.S01E02.1080p.mkv')
    touch(downloads / 'movies' / '网页作品 (2020)' / 'Web.Movie.2020.1080p.mkv')
    touch(external / 'Some Film (1999)' / 'film.mkv')
    api('/library/scan', 'POST')
    wait(lambda: all(s['status'] != 'Pending' for s in api('/library')['series']), 'metadata')
    works = {s['folderTitle']: s for s in api('/library')['series']}
    show, movie, film = works['AI 作品'], works['网页作品'], works['Some Film']
    assert show['category'] == 'Series' and show['folderId'] == 'tvshows' and show['season'] == 1 and show['latestEpisode'] == 2, show
    assert movie['category'] == 'Movie' and movie['year'] == 2020 and movie['episodeCount'] == 1, movie
    assert film['folderId'] == outside and film['directory'] == '@' + outside + '/Some Film (1999)' and film['year'] == 1999, film
    assert all(w['status'] == 'Unmatched' for w in (show, movie, film)), [(w['folderTitle'], w['status']) for w in (show, movie, film)]
    assert not any(w['folderTitle'] in ('tvshows', 'movies') for w in works.values())  # not anime works in the download root
    # A video outside the download directory plays and links like any other.
    episode = api('/library/' + film['id'])['episodes'][0]
    content, _ = api('/library/episodes/' + episode['id'] + '/stream', raw=True, headers={'Range': 'bytes=0-1'}, expected=206)
    assert episode['path'].startswith('@' + outside + '/') and content == b'vi', episode

    # AI scraping needs an AI service; the scripted fixture model answers per folder.
    api('/library/' + show['id'] + '/ai-scrape', 'POST', expected=400)
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [{'id': 'scrape-ai', 'name': 'AI', 'protocol': 'OpenAIChatCompletions', 'baseUrl': fixture, 'modelName': 'test', 'apiKey': 'test'}], 'selectedAiId': 'scrape-ai'})

    def scrape(work):
        assert api('/library/' + work['id'] + '/ai-scrape', 'POST')['state'] == 'running'
        return wait(lambda: (lambda d: d if d['aiScrape'] and d['aiScrape']['state'] != 'running' else None)(api('/library/' + work['id'])), 'AI scraping')

    found = scrape(show)
    assert found['aiScrape']['state'] == 'succeeded' and found['series']['bgmId'] == 9002 and found['series']['matchedBy'] == 'Ai' and found['metadata']['source'] == 'bangumi', found
    assembled = scrape(movie)
    meta = assembled['metadata']
    assert assembled['series']['matchedBy'] == 'Ai' and assembled['series']['title'] == '网页作品中文名' and meta['source'] == 'ai' and meta['summary'] == '根据网页整理的简介' and meta['airDate'] == '2020-05-01', assembled
    show_nfo = text(downloads / 'tvshows' / 'AI 作品' / 'tvshow.nfo', 'series NFO')
    assert '<uniqueid type="bangumi" default="true">9002</uniqueid>' in show_nfo, show_nfo
    episode = text(downloads / 'tvshows' / 'AI 作品' / 'Season 1' / 'AI.Show.S01E02.1080p.nfo', 'series episode NFO')
    assert '<season>1</season>' in episode and '<episode>2</episode>' in episode and '<title>第 2 集</title>' in episode, episode
    movie_nfo = text(downloads / 'movies' / '网页作品 (2020)' / 'movie.nfo', 'movie NFO')
    assert '<movie>' in movie_nfo and '<title>网页作品中文名</title>' in movie_nfo and '<year>2020</year>' in movie_nfo and 'uniqueid' not in movie_nfo, movie_nfo
    unsure = scrape(film)
    assert unsure['aiScrape']['state'] == 'failed' and '同名作品太多' in unsure['aiScrape']['message'] and unsure['series']['status'] == 'Unmatched', unsure
    # Automatic: an unmatched work gets one AI attempt after normal matching; the reason lands in its error.
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'aiScrape': True}})
    api('/library/scan', 'POST')
    wait(lambda: '同名作品太多' in (next(s for s in api('/library')['series'] if s['id'] == film['id'])['error'] or ''), 'automatic AI scraping')
    assert api('/library')['series'] and next(s for s in api('/library')['series'] if s['id'] == show['id'])['matchedBy'] == 'Ai'  # kept across scans

    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [], 'searchProvider': 'none', 'library': {**config['library'], 'folders': library['folders']}})
    assert api('/state')['settings']['searchProvider'] == 'none'
    api('/settings', 'PUT', {**api('/state')['settings'], 'searchProvider': 'keenable'})
    api('/library/scan', 'POST')
    assert not any(s['folderId'] == outside for s in api('/library')['series'])
    print('PASS media categories: library folders, series / movie grouping, outside folders, AI scraping (Bangumi ID, web metadata, unsure, automatic)')


def check_transcoding(api, data):
    """Third phase with a real ffmpeg (skipped without one): probing, embedded subtitles, remux and transcode HLS with seeking, burn-in."""
    import media_fixtures
    found = media_fixtures.tools()
    config = api('/state')['settings']
    # The download button's details: a build for this machine, saved in the data folder; nothing is downloaded here.
    download = api('/library/ffmpeg')['download']
    assert download['supported'] and download['site'] in ('gyan.dev', 'ffmpeg.martin-riedl.de'), download
    assert download['folder'] == str(Path(data) / 'ffmpeg') and download['status']['state'] == 'idle', download
    assert api('/library/ffmpeg/download')['state'] == 'idle'
    missing = api('/library/ffmpeg/test-decode', 'POST', {'ffmpegPath': str(Path(data) / 'missing-ffmpeg')}, expected=400)
    assert 'ffmpeg 和 ffprobe' in missing['error'], missing
    if not found:
        assert api('/library/ffmpeg')['available'] is False
        unavailable = api('/library/ffmpeg/test-decode', 'POST', expected=400)
        assert 'ffmpeg 和 ffprobe' in unavailable['error'], unavailable
        print('SKIP media transcoding: ffmpeg / ffprobe not found (set TEST_FFMPEG to their folder)')
        return
    ffmpeg, ffprobe = found
    decode_options = {'ffmpegPath': str(Path(ffmpeg).parent), 'vaapiDevice': '/dev/aelora-missing-vaapi-device'}
    methods = {'win32': {'d3d11va', 'cuda'}, 'linux': {'vaapi', 'cuda'}, 'darwin': {'videotoolbox'}}[sys.platform]
    advertised = subprocess.run([ffmpeg, '-hide_banner', '-hwaccels'], check=True, capture_output=True, text=True, timeout=10)
    methods.intersection_update(advertised.stdout.split())
    if methods:
        results = api('/library/ffmpeg/test-decode', 'POST', decode_options)
        codecs = {'H.264'} if sys.platform == 'darwin' else {'H.264', 'HEVC 10-bit'}
        assert {(r['method'], r['codec']) for r in results} == {(m, c) for m in methods for c in codecs}, results
        for result in results:
            assert (result['seconds'] is not None) != bool(result['error']), result
            if result['method'] == 'vaapi':
                assert result['error'], result  # The missing device must not produce a software decode success.
            assert 'base64,' not in (result['error'] or ''), result
    else:
        api('/library/ffmpeg/test-decode', 'POST', decode_options, expected=400)
    assert api('/state')['settings']['library'] == config['library']

    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'ffmpegPath': str(Path(ffmpeg).parent), 'maxHeight': 720}})
    status = api('/library/ffmpeg?refresh=true')
    assert status['available'] and 'libx264' in status['encoders'] and status['version'].startswith('ffmpeg'), status
    assert api('/library/ffmpeg/test', 'POST', {'encoder': 'libx264'})['seconds'] > 0
    api('/library/ffmpeg/test', 'POST', {'encoder': 'libx265'}, expected=400)
    made = media_fixtures.make(ffmpeg, Path(data) / 'downloads')
    api('/library/scan', 'POST')
    episodes = {}
    for series in api('/library')['series']:
        for episode in api('/library/' + series['id'])['episodes']:
            episodes[episode['name']] = episode['id']
    h264, hevc = episodes[made['h264'].name], episodes[made['hevc'].name]

    media = api('/library/episodes/' + h264 + '/media')
    info = media['info']
    assert media['available'] and media['maxHeight'] == 720 and info['container'] == 'mkv' and abs(info['duration'] - 12) < 0.2, media
    assert info['video']['codec'] == 'h264' and info['video']['codecString'] == 'avc1.42E01F' and info['video']['height'] == 720, info['video']
    assert info['audio'][0]['codec'] == 'aac' and info['audio'][0]['codecString'] == 'mp4a.40.2', info['audio']
    subtitle = info['subtitles'][0]
    assert subtitle['text'] and subtitle['styled'] and subtitle['label'] == '简体中文' and len(info['fonts']) == 1, info
    vtt = api('/library/episodes/' + h264 + '/subtitles/embedded/' + str(subtitle['index']), raw=True)[0].decode()
    # Some ffmpeg versions shift the whole test file by the AAC encoder delay (about 20 ms) when writing it, so allow that.
    cue = re.search(r'(\d\d):(\d\d):(\d\d\.\d{3}) --> (\d\d):(\d\d):(\d\d\.\d{3}) line:0\n内封字幕测试\n第二行', vtt)
    assert vtt.startswith('WEBVTT') and cue, vtt
    start, end = (int(cue[1]) * 3600 + int(cue[2]) * 60 + float(cue[3])), (int(cue[4]) * 3600 + int(cue[5]) * 60 + float(cue[6]))
    assert abs(start - 0.5) < 0.05 and abs(end - start - 11.0) < 0.01, vtt
    api('/library/episodes/' + h264 + '/subtitles/embedded/99', expected=404)
    other = api('/library/episodes/' + hevc + '/media')['info']
    assert other['video']['codecString'] == 'hvc1.2.4.L' + str(other['video']['level']) + '.B0' and other['video']['bitDepth'] == 10 and other['audio'][0]['codec'] == 'flac', other

    def fetch(session, name):
        return api(session['playlist'].removeprefix('/api').replace('index.m3u8', name), raw=True)[0]

    # Remux: one segment per GOP; asking for a later segment first restarts ffmpeg there, and its timestamps match the playlist.
    copy = api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy'})
    playlist = fetch(copy, 'index.m3u8').decode()
    assert copy['segments'] == 6 and copy['encoder'] == 'copy' and copy['audioCopy'] and playlist.count('#EXTINF:') == 6 and '#EXT-X-ENDLIST' in playlist, (copy, playlist)
    later = fetch(copy, '4.m4s')
    init = fetch(copy, 'init.mp4')
    assert init[4:8] == b'ftyp' and {'avc1', 'mp4a'} <= media_fixtures.codecs(init), media_fixtures.codecs(init)
    starts = media_fixtures.start_times(init, later)
    assert starts and all(abs(t - 8.0) < 0.1 for t in starts.values()), starts
    first = media_fixtures.start_times(init, fetch(copy, '0.m4s'))
    assert all(abs(t) < 0.1 for t in first.values()), first
    api(copy['playlist'].removeprefix('/api').replace('index.m3u8', '6.m4s'), expected=404)

    # Transcode HEVC 10-bit to H.264 at the 720p limit, starting in the middle.
    encode = api('/library/episodes/' + hevc + '/hls', 'POST', {'mode': 'transcode', 'height': 480})
    assert encode['segments'] == math.ceil(other['duration'] / 4 - 1e-6) >= 3 and encode['height'] == 480 and encode['encoder'] == 'libx264', (encode, other['duration'])
    middle = fetch(encode, '2.m4s')
    init = fetch(encode, 'init.mp4')
    assert 'avc1' in media_fixtures.codecs(init) and 'mp4a' in media_fixtures.codecs(init), media_fixtures.codecs(init)
    assert all(abs(t - 8.0) < 0.15 for t in media_fixtures.start_times(init, middle).values()), media_fixtures.start_times(init, middle)
    remux_hevc = api('/library/episodes/' + hevc + '/hls', 'POST', {'mode': 'copy'})
    assert 'hvc1' in media_fixtures.codecs(fetch(remux_hevc, 'init.mp4'))  # Safari needs the hvc1 sample entry

    # Burning in the embedded ASS (with its font) and the failure paths.
    burned = api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'transcode', 'burn': 'embedded:' + str(subtitle['index'])})
    assert len(fetch(burned, '1.m4s')) > 1000
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy', 'burn': 'embedded:' + str(subtitle['index'])}, expected=400)
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'stream'}, expected=400)
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'transcode', 'audio': 42}, expected=400)
    for session in (copy, encode, remux_hevc, burned):
        api(session['playlist'].removeprefix('/api').replace('/index.m3u8', ''), 'DELETE')
    api(copy['playlist'].removeprefix('/api'), expected=404)
    api('/settings', 'PUT', {**api('/state')['settings'], 'library': {**api('/state')['settings']['library'], 'transcoding': False}})
    assert api('/library/episodes/' + h264 + '/media')['available'] is False
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy'}, expected=400)
    api('/settings', 'PUT', config)
    print('PASS media transcoding: ffprobe details, embedded subtitles, remux and transcode HLS with seeking, hvc1 tagging, burn-in')


def check_play_link(api, fixture):
    """A finished local video notifies with a link to its player page. Needs real aria2: the fixture node is remote."""
    config = api('/state')['settings']
    api('/settings', 'PUT', {
        **config, 'publicUrl': 'https://media.example/',
        'pushEnabled': True, 'pushKey': 'deer-key', 'pushEndpoint': fixture + '/pushdeer',
        'barkEnabled': True, 'barkKey': 'bark-key', 'barkEndpoint': fixture + '/bark/'
    })
    NOTIFICATIONS.clear()
    filename = 'file-episode-01.mkv'
    result = api('/tasks', 'POST', {'urls': [fixture + '/' + filename], 'nodeId': 'local'})
    assert result[0]['error'] is None, result
    for _ in range(300):
        if any(provider == 'bark' for provider, _ in NOTIFICATIONS):
            break
        time.sleep(.2)
    received = dict(NOTIFICATIONS)
    expected = 'https://media.example/#play/' + hashlib.sha256(filename.encode()).hexdigest()[:16]
    size_kb = f'{len(PAYLOAD) // 1024} KB'
    assert received['bark'] == {
        'device_key': 'bark-key', 'title': filename, 'body': f'下载完成 · {size_kb}\n点击通知播放',
        'group': 'Aelora', 'url': expected,
    }, received
    assert received['pushdeer'] == {
        'pushkey': ['deer-key'], 'text': [filename + ' · 下载完成'], 'desp': [size_kb + '\n\n播放：' + expected], 'type': ['text'],
    }, received
    api('/settings', 'PUT', config)
    print('PASS completion notification links to the player (real aria2)')


def check_playback(api, fixture, base, work, touch):
    """Player API: streaming, subtitles, danmaku, progress, signed links, number corrections and AI recognition."""
    detail = api('/library/' + work['id'])
    first, second = detail['episodes'][0], detail['episodes'][1]
    content, headers = api('/library/episodes/' + first['id'] + '/stream', raw=True, headers={'Range': 'bytes=1-3'}, expected=206)
    assert content == b'ide' and headers['Content-Range'] == 'bytes 1-3/5' and headers['Content-Type'] == 'video/x-matroska', dict(headers)
    page = api('/library/episodes/' + first['id'])
    assert page['next'] == second['id'] and page['previous'] is None and page['type'] == 'video/x-matroska', page
    assert [t['label'] for t in page['subtitles']] == ['字幕'] and page['subtitles'][0]['format'] == 'ASS', page['subtitles']
    vtt, headers = api(page['subtitles'][0]['url'].removeprefix('/api'), raw=True)
    assert vtt.startswith(b'WEBVTT') and headers['Content-Type'].startswith('text/vtt'), dict(headers)
    api('/library/episodes/' + first['id'] + '/subtitles/5', expected=404)
    assert [source['format'] for source in page['danmaku']] == ['xml'], page['danmaku']
    danmaku = page['danmaku'][0]['url']
    xml, headers = api(danmaku.removeprefix('/api'), raw=True)
    assert xml.decode() == DANMAKU_XML and headers['Content-Type'].startswith('text/plain'), dict(headers)
    assert api('/library/episodes/' + second['id'])['danmaku'] == []
    api('/library/episodes/' + second['id'] + '/danmaku/0', expected=404)
    api('/library/episodes/0123456789abcdef', expected=404)
    api('/library/episodes/0123456789abcdef/stream', expected=404)

    # Progress: resume point, watched past 90 %, "continue watching" moves to the next episode.
    assert not api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': 600, 'duration': 1440})['watched']
    api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': -1, 'duration': 1440}, expected=400)
    api('/library/episodes/0123456789abcdef/progress', 'POST', {'position': 1, 'duration': 1440}, expected=404)
    resume = api('/library')['continueWatching']
    assert resume and resume[0]['episode']['id'] == first['id'] and resume[0]['episode']['position'] == 600, resume
    assert api('/library/' + work['id'])['resume']['id'] == first['id']
    assert api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': 1400, 'duration': 1440})['watched']
    overview = api('/library')
    assert overview['continueWatching'][0]['episode']['id'] == second['id'], overview['continueWatching']
    assert next(s for s in overview['series'] if s['id'] == work['id'])['watchedCount'] == 1
    marked = api('/library/' + work['id'] + '/watched', 'POST', {'watched': True})
    assert all(e['watched'] for e in marked['episodes']) and marked['resume'] is None, marked
    api('/library/episodes/' + second['id'] + '/watched', 'POST', {'watched': False})
    assert api('/library/' + work['id'])['resume']['id'] == second['id']
    api('/library/' + work['id'] + '/watched', 'POST', {'watched': False})

    # Signed links open without the login cookie, support Range and HEAD, and reject tampering.
    link = api('/library/episodes/' + first['id'] + '/link', 'POST')
    assert link['url'].startswith('/media/') and link['url'].endswith(parse.quote('[Fixture] 测试番剧 - 01 [1080p].mkv')) and link['expiresAt'], link
    with request.urlopen(request.Request(base + link['url'], headers={'Range': 'bytes=0-1'}), timeout=10) as anonymous:
        assert anonymous.status == 206 and anonymous.read() == b'vi' and anonymous.headers['Content-Type'] == 'video/x-matroska'
    with request.urlopen(request.Request(base + link['url'], method='HEAD'), timeout=10) as head:
        assert head.status == 200 and head.headers['Content-Length'] == '5'
    token = link['url'].split('/')[2]
    for bad in ('/media/' + token[:-4] + ('AAAA' if not token.endswith('AAAA') else 'BBBB') + '/x.mkv', '/media/not-a-token/x.mkv', '/api/library/episodes/' + first['id'] + '/stream', danmaku):
        try:
            request.urlopen(base + bad, timeout=10)
            raise AssertionError('unauthenticated media access: ' + bad)
        except error.HTTPError as ex:
            assert ex.code in (401, 404), (bad, ex.code)
    playlist = api('/library/' + work['id'] + '/links', 'POST')
    assert [e['episodeId'] for e in playlist['episodes']] == [e['id'] for e in detail['episodes']] and all(e['url'].startswith('/media/') for e in playlist['episodes']), playlist

    # Search for a manual match lists Bangumi candidates with artwork.
    found = api('/library/search?q=' + parse.quote('Search Show'))
    assert found[0]['id'] == 9002 and found[0]['image'].endswith('/bgm/poster.png') and found[0]['episodes'] == 12 and found[0]['url'] == 'https://bgm.tv/subject/9002', found
    api('/library/search?q=', expected=400)

    # A video without a number: AI recognition, kept across scans, manual correction, reset.
    touch('测试番剧/Season 1/测试番剧 最终回 [1080p].mkv')
    api('/library/scan', 'POST')
    detail = api('/library/' + work['id'])
    unnumbered = next(e for e in detail['episodes'] if e['number'] is None)
    assert detail['series']['unnumbered'] == 1 and not detail['aiAvailable'], detail['series']
    api('/library/' + work['id'] + '/recognize', 'POST', expected=400)  # no AI configured
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [{'id': 'library-ai', 'name': 'AI', 'protocol': 'OpenAIChatCompletions', 'baseUrl': fixture, 'modelName': 'test', 'apiKey': 'test'}], 'selectedAiId': 'library-ai'})
    recognized = api('/library/' + work['id'] + '/recognize', 'POST')
    assert recognized['recognized'] == 1 and recognized['total'] == 1 and recognized['detail']['aiAvailable'], recognized
    fixed = next(e for e in recognized['detail']['episodes'] if e['id'] == unnumbered['id'])
    assert fixed['number'] == 3 and fixed['numberSource'] == 'ai', fixed
    api('/library/' + work['id'] + '/recognize', 'POST', expected=400)  # nothing left to recognize
    api('/library/scan', 'POST')
    assert next(e for e in api('/library/' + work['id'])['episodes'] if e['id'] == unnumbered['id'])['number'] == 3
    manual = api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': 13, 'kind': 'Special'})
    corrected = next(e for e in manual['episodes'] if e['id'] == unnumbered['id'])
    assert corrected['number'] == 13 and corrected['kind'] == 'Special' and corrected['numberSource'] == 'manual', corrected
    api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': -2}, expected=400)
    api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': 1, 'kind': 'Movie'}, expected=400)
    reset = api('/library/' + work['id'] + '/numbers', 'DELETE')
    assert next(e for e in reset['episodes'] if e['id'] == unnumbered['id'])['number'] is None
    api('/settings', 'PUT', {**api('/state')['settings'], 'aiProfiles': []})

    # The public address used in notifications.
    config = api('/state')['settings']
    for invalid in ('https://media.example/?x=1', 'ftp://media.example', 'https://media.example/#play'):
        api('/settings', 'PUT', {**config, 'publicUrl': invalid}, expected=400)
    api('/settings', 'PUT', {**config, 'publicUrl': ' https://media.example/aria2/ '})
    assert api('/state')['settings']['publicUrl'] == 'https://media.example/aria2'
    api('/settings', 'PUT', {**config, 'publicUrl': ''})
    print('PASS media playback: Range streaming, subtitles, progress, signed links, Bangumi search, AI and manual episode numbers')


def check_online_danmaku(api, fixture, first_id, second_id, unmatched_id):
    """An opted-in player can fetch only an unambiguous match, without sending its token to the browser."""
    settings = api('/state')['settings']
    library = settings['library']
    assert not library['autoDanmaku'], library
    first = '/library/episodes/' + first_id
    second = '/library/episodes/' + second_id
    online = '/danmaku/online'
    server = fixture + '/danmaku-pc/'
    settings_with_server = {**library, 'danmakuServer': server, 'danmakuToken': DANMAKU_PC_TOKEN}

    DANMAKU_PC_REQUESTS.clear()
    api('/settings', 'PUT', {**settings, 'library': settings_with_server})
    assert api(first)['onlineDanmaku'] is None
    api(first + online, expected=404)
    assert DANMAKU_PC_REQUESTS == []

    enabled = {**settings_with_server, 'autoDanmaku': True}
    api('/settings', 'PUT', {**settings, 'library': enabled})
    page = api(first)
    assert page['onlineDanmaku'] == '/api' + first + online and page['danmaku'], page
    assert DANMAKU_PC_TOKEN not in json.dumps(page) and DANMAKU_PC_REQUESTS == [], DANMAKU_PC_REQUESTS
    for _ in range(2):
        xml, headers = api(first + online, raw=True)
        assert xml.decode() == DANMAKU_PC_XML and headers['Content-Type'].startswith('text/plain'), dict(headers)
    api(second + online, expected=404)
    api('/library/episodes/' + unmatched_id + online, expected=404)
    bearer = f'Bearer {DANMAKU_PC_TOKEN}'
    assert DANMAKU_PC_REQUESTS == [
        ('/danmaku-pc/api/v1/library', bearer), ('/danmaku-pc/api/v1/comment/id/' + DANMAKU_PC_VIDEO, bearer)
    ], DANMAKU_PC_REQUESTS

    api('/settings', 'PUT', {**settings, 'library': {**enabled, 'danmakuToken': ''}})
    api(first + online, expected=502)
    assert DANMAKU_PC_REQUESTS[-1] == ('/danmaku-pc/api/v1/library', None), DANMAKU_PC_REQUESTS

    DANMAKU_PC_REQUESTS.clear()
    api('/settings', 'PUT', {**settings, 'library': {**enabled, 'danmakuServer': fixture + '/danmaku-pc-redirect/'}})
    api(first + online, expected=502)
    assert DANMAKU_PC_REQUESTS == [('/danmaku-pc-redirect/api/v1/library', bearer)], DANMAKU_PC_REQUESTS
    api('/settings', 'PUT', settings)
    print('PASS online danmaku: opt-in, exact match, ambiguous match, bearer auth, caching and rejected redirects')
