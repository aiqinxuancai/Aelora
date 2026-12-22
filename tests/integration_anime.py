"""Mikan sites, resource search sources and update checks."""
import json
from urllib import request, error, parse

from integration_harness import INFO_HASH, MIKAN_CHECKS, MIKAN_IMAGES, POSTER, SOURCE_REQUESTS, TASKS, TORZNAB_HASHES, TORZNAB_KEY, bangumi, free_port


def check_mikan_sites(api, fixture):
    """Site list: checked in the background through the proxy, first reachable one used everywhere, posters served by this server."""
    config = api('/state')['settings']
    assert config['mikanSites'] == [fixture] and 'mikanBaseUrl' not in config and 'mikanFallbackUrl' not in config, config
    status = api('/mikan/sites')
    assert status['active'] == fixture and status['sites'][0]['available'] and status['sites'][0]['elapsedMs'] is not None, status
    checks = len(MIKAN_CHECKS)
    api('/settings', 'PUT', {**config, 'mikanSites': [fixture + '/mikan']}, expected=400)
    api('/settings', 'PUT', {**config, 'mikanSites': ['', ' ']}, expected=400)
    # Saving other settings keeps the result; changing the sites checks them again in the background.
    api('/settings', 'PUT', {**config, 'subscriptionIntervalMinutes': 30})
    assert api('/mikan/sites')['checkedAt'] == status['checkedAt'] and len(MIKAN_CHECKS) == checks
    dead = 'http://127.0.0.1:1'
    api('/settings', 'PUT', {**config, 'mikanSites': [dead + '/', fixture, fixture + '/']})
    assert api('/state')['settings']['mikanSites'] == [dead, fixture]
    status = api('/mikan/sites')
    assert status['active'] == fixture and [s['available'] for s in status['sites']] == [False, True], status
    assert status['sites'][0]['error'] and len(MIKAN_CHECKS) == checks + 1, status
    assert api('/mikan/sites/check', 'POST')['active'] == fixture and len(MIKAN_CHECKS) == checks + 2
    checks = len(MIKAN_CHECKS)
    # An unreachable first site is skipped; Mikan links saved with any address are read from the site in use.
    preview = api('/subscriptions/preview', 'POST', {'url': 'https://mikanani.me/RSS/Bangumi?bangumiId=123&subgroupid=1', 'filter': '', 'isFilterRegex': False})
    assert preview['title'] == '测试订阅' and preview['items'], preview
    calendar = api('/anime?year=2025&season=' + parse.quote('夏'))
    assert calendar[0]['url'] == fixture + '/Home/Bangumi/123', calendar[0]
    assert calendar[0]['image'] == '/api/anime/image?path=' + parse.quote('/images/Bangumi/calendar-123.png?width=400', safe=''), calendar[0]
    # Posters: raster images only, cached by browsers, never fetched from other hosts.
    image, headers = api(calendar[0]['image'][len('/api'):], raw=True)
    assert image == POSTER and headers['Content-Type'] == 'image/png' and 'max-age' in headers['Cache-Control'], headers
    assert '/images/Bangumi/calendar-123.png?width=400' in MIKAN_IMAGES
    api('/anime/image?path=' + parse.quote('/images/evil.svg', safe=''), expected=502)
    for bad in ['/state.json', '/images/../state.json', 'https://evil.example/images/a.png', '']:
        api('/anime/image?path=' + parse.quote(bad, safe=''), expected=400)
    poster, headers = api('/anime/123/poster', raw=True)
    assert poster == POSTER and headers['Content-Type'] == 'image/png', headers
    # Thumbnails are requested from Mikan at their own size, cropped to 2:3 (the calendar card used a square).
    assert MIKAN_IMAGES[-1] == '/images/Bangumi/calendar-123.png?width=144&height=216&format=webp', MIKAN_IMAGES[-1]
    api('/anime/123/poster?w=96', raw=True)
    assert MIKAN_IMAGES[-1] == '/images/Bangumi/calendar-123.png?width=96&height=144&format=webp', MIKAN_IMAGES[-1]
    api('/anime/123/poster?w=400', expected=400)
    api('/anime/999999/poster', expected=404)
    api('/anime/abc/poster', expected=400)
    api('/anime/mikan/search?q=' + parse.quote('测试作品'))
    api('/anime/123?generateAi=false')
    assert len(MIKAN_CHECKS) == checks, 'Requests use the chosen site and never check the sites themselves'
    api('/settings', 'PUT', {**config, 'mikanSites': [fixture]})
    assert [(s['url'], s['available']) for s in api('/mikan/sites')['sites']] == [(fixture, True)]
    print('PASS Mikan sites: checked in the background only, list validation, unreachable site skipped, any Mikan address read from the site in use, posters through the server')


def check_anime_sources(api, fixture, node):
    """Resource search, Torznab and generic torrent prefetch against local fixtures (fixture RPC records addUri / addTorrent)."""
    config = api('/state')['settings']
    sources = config['animeSources']
    assert config['proxyTorrentDownloads'] is True and sources['mikan']['enabled'] and sources['acgRip']['enabled'] and not sources['acgnx']['enabled'], config
    for key, path in [('acgRip', '/acgrip'), ('nyaa', '/nyaa/'), ('dmhy', '/dmhy'), ('acgnx', '/acgnx')]:
        sources[key] = {'enabled': True, 'baseUrl': fixture + path}
    api('/settings', 'PUT', config)
    api('/settings', 'PUT', {**config, 'animeSources': {**sources, 'nyaa': {'enabled': True, 'baseUrl': 'javascript:alert(1)'}}}, expected=400)
    endpoint = {'id': 'fx', 'name': 'Fixture Prowlarr', 'url': fixture + '/torznab/api', 'apiKey': TORZNAB_KEY, 'categories': '5070'}
    api('/anime/torznab', 'POST', {**endpoint, 'url': fixture + '/torznab/api?apikey=leak'}, expected=400)
    api('/anime/torznab', 'POST', endpoint)
    caps = api('/anime/torznab/test', 'POST', endpoint)
    assert caps['title'] == 'Fixture Indexer' and caps['anime'] and caps['searchAvailable'], caps
    assert 'Invalid API Key' in str(api('/anime/torznab/test', 'POST', {**endpoint, 'apiKey': 'wrong'}, expected=502))
    assert [s['id'] for s in api('/anime/sources')] == ['mikan', 'acgrip', 'nyaa', 'dmhy', 'acgnx', 'torznab:fx']

    results = {r['sourceId']: r for r in api('/anime/search?source=all&q=' + parse.quote('测试作品'))}
    assert results['acgnx']['error'] and results['acgnx']['items'] == [], results['acgnx']
    assert '人机验证' in results['acgnx']['error'], results['acgnx']
    acg = results['acgrip']['items']
    assert len(acg) == 2 and acg[0]['url'] == fixture + '/torrents/acg-1.torrent' and acg[0]['pageUrl'] == fixture + '/acgrip/t/1', acg
    assert results['acgrip']['subscribeRssUrl'] == fixture + '/acgrip/.xml?term=' + parse.quote('测试作品'), results['acgrip']
    mikan = results['mikan']
    assert mikan['subscribeRssUrl'] == fixture + '/RSS/Search?searchstr=' + parse.quote('测试作品'), mikan
    assert mikan['items'][0]['published'] == '2026-10-17T23:42:00+08:00' and mikan['items'][0]['size'] == '1073741824', mikan
    assert mikan['items'][0]['url'] == f'{fixture}/Download/20261017/{INFO_HASH}.torrent' and mikan['items'][0]['pageUrl'] == f'{fixture}/Home/Episode/{INFO_HASH}', mikan
    # Bangumi matches open the same detail as calendar cards; reading stops before the resource table.
    bangumi = api('/anime/mikan/search?q=' + parse.quote('测试作品'))
    assert [(c['id'], c['name']) for c in bangumi] == [('123', 'Fixture Anime'), ('789', '周日待发布 & 新番'), ('555', 'Hidden Anime')], bangumi
    assert bangumi[0]['url'] == fixture + '/Home/Bangumi/123', bangumi
    assert bangumi[0]['image'] == '/api/anime/image?path=' + parse.quote('/images/Bangumi/search-123.png?width=400&height=400', safe=''), bangumi
    hidden = api('/anime/555?generateAi=false')
    assert hidden['name'] == 'Hidden Anime' and hidden['groups'] == [{'name': '全部字幕组', 'url': fixture + '/RSS/Bangumi?bangumiId=555'}], hidden
    assert api('/anime/mikan/search?q=nothing') == []
    api('/anime/mikan/search?q=', expected=400)
    nyaa = results['nyaa']['items'][0]
    assert nyaa['size'] == '1503238554' and nyaa['seeders'] == 120 and nyaa['pageUrl'] == fixture + '/nyaa/view/1', nyaa
    assert results['dmhy']['items'][0]['url'].startswith('magnet:') and results['dmhy']['items'][0]['size'] == ''
    torznab = results['torznab:fx']
    assert torznab['sourceName'] == 'Fixture Prowlarr' and len(torznab['items']) == 2 and torznab['items'][0]['leechers'] == 3, torznab
    assert 'apikey' not in torznab['subscribeRssUrl'] and 'cat=5070' in torznab['subscribeRssUrl'], torznab
    api('/anime/search?source=nyaa&q=x&category=1_3&filter=2')
    assert any(p.startswith('/nyaa/?page=rss&q=x&c=1_3&f=2') for p in SOURCE_REQUESTS), SOURCE_REQUESTS
    api('/anime/search?source=nyaa&q=x&category=bad', expected=400)
    api('/anime/search?source=all&q=', expected=400)
    api('/anime/search?source=missing&q=x', expected=400)

    # Torznab subscriptions are stored without the key; the server adds it, and download links 302 to magnets.
    preview = api('/subscriptions/preview', 'POST', {'url': torznab['subscribeRssUrl'], 'filter': '', 'isFilterRegex': False})
    assert len(preview['items']) == 2, preview
    sub = api('/subscriptions', 'POST', {'name': 'Torznab 订阅', 'url': torznab['subscribeRssUrl'], 'nodeId': node})
    before = set(TASKS)
    assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == 2
    added = [TASKS[g] for g in set(TASKS) - before]
    assert sorted(t['files'][0]['uris'][0]['uri'] for t in added) == [f'magnet:?xt=urn:btih:{digest}&dn=torznab-{i}' for i, digest in enumerate(TORZNAB_HASHES, 1)], added
    backup = json.dumps(api('/backup'))
    assert TORZNAB_KEY not in backup and 'apikey=***' in backup, backup

    # Generic .torrent prefetch, outside the Mikan host (whose fallback would reach the real site).
    config = api('/state')['settings']
    mikan = config['mikanSites']
    api('/settings', 'PUT', {**config, 'mikanSites': ['https://mikan.invalid']})

    def add(url):
        before = set(TASKS)
        result = api('/tasks', 'POST', {'urls': [url], 'nodeId': node, 'directory': None})[0]
        new = [TASKS[g] for g in set(TASKS) - before]
        return result, (new[0]['files'][0]['uris'][0]['uri'] if new else None)

    assert add(fixture + '/torrents/valid.torrent')[1] == 'fixture.torrent'
    assert add(fixture + '/torrents/hop.torrent')[1] == 'fixture.torrent'
    result, uri = add(fixture + '/torrents/html.torrent')
    assert uri is None and '不是有效种子' in result['error'], result
    unreachable = f'http://127.0.0.1:{free_port()}/missing.torrent'
    assert add(unreachable)[1] == unreachable
    assert any('已交由下载节点直接下载' in n['message'] for n in api('/state')['notices'])
    api('/settings', 'PUT', {**api('/state')['settings'], 'proxyTorrentDownloads': False})
    assert add(fixture + '/torrents/valid.torrent')[1] == fixture + '/torrents/valid.torrent'
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'proxyTorrentDownloads': True, 'mikanSites': mikan})
    api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS anime sources: multi-source search, isolation, Torznab caps/key injection/302 magnet, torrent prefetch')


def check_updates(api):
    status = api('/update')
    assert api('/state')['update']['instance'] == status['instance']
    assert status['mode'] == 'manual' and status['canInstall'] is False and status['installBlocker'], status
    assert status['current'] and status['instance'], status
    checked = api('/update/check', 'POST')
    assert checked['latest']['version'] == 'v1.0.0' and checked['latest']['notes'] == '- 修复若干问题', checked
    assert checked['releasesUrl'].endswith('/github/releases/tag/v1.0.0') and not checked['error'], checked
    # Only desktop builds download or install packages.
    api('/update/download', 'POST', expected=400)
    api('/update/install', 'POST', expected=400)
