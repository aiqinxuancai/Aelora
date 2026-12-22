"""Subscription checks: torrent enclosures, deduplication, names and local files."""
import time
from pathlib import Path
from urllib import request, error, parse

import integration_harness as harness
from integration_harness import OTHER_NODE_TASKS, PAYLOAD, SOURCE_REQUESTS, SUBSCRIPTION_PAYLOAD, SUBSCRIPTION_TORRENT_HASH, TASKS


def check_subscription_torrent(api, fixture, node, data):
    def task_gids():
        snapshot = api('/tasks?node=' + node)
        return {task['gid'] for status in ('active', 'waiting', 'stopped') for task in snapshot[status]}

    settings = api('/state')['settings']
    api('/settings', 'PUT', {**settings, 'mikanSites': ['http://127.0.0.1:1']})
    directory = Path(data) / 'downloads'
    sub = api('/subscriptions', 'POST', {'name': 'BT fixture', 'url': fixture + '/feed-torrent', 'nodeId': node,
                                         'enabled': False, 'directory': str(directory), 'namePath': 'BT fixture', 'season': 2})
    sub_path = '/subscriptions/' + sub['id']
    torrent_path = '/torrents/download?id=1'
    before = task_gids()
    requests = SOURCE_REQUESTS.count(torrent_path)
    result = api(sub_path + '/redownload', 'POST')
    assert result == {'submitted': 1, 'skipped': 0, 'errors': []}, result
    entry, = next(s for s in api('/subscriptions') if s['id'] == sub['id'])['history']
    gid = entry['gid']
    assert entry['url'] == fixture + torrent_path
    assert SOURCE_REQUESTS.count(torrent_path) == requests + 1
    assert task_gids() - before == {gid}
    task = api('/tasks/' + gid + '?node=' + node)
    assert Path(task['dir']) == directory / 'BT fixture' / 'Season 2', task
    if node == 'local':
        assert task['bittorrent']['info']['name'] == 'source-fixture.bin', task
    else:
        assert task['files'][0]['uris'][0]['uri'] == 'fixture.torrent', task
    api('/subscriptions', 'POST', {**sub, 'enabled': True})
    assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == 0
    api('/tasks/action', 'POST', {'action': 'remove', 'gids': [gid], 'nodeId': node})
    api(sub_path, 'DELETE')
    api('/settings', 'PUT', settings)
    print('PASS subscription torrent: typed enclosure without a .torrent suffix creates a single BT task')


def check_subscription_dedup(api, fixture, node):
    feed = '/RSS/subscription-dedup?kind='
    directory = '/downloads/subscription-dedup'
    other = 'other-download-node'
    original_tasks = set(TASKS)
    subscriptions = []

    def gids(sub):
        history = next(s['history'] for s in api('/subscriptions') if s['id'] == sub['id'])
        return {entry['gid'] for entry in history if entry['gid']}

    def check(sub):
        return api('/subscriptions/check', 'POST', {'id': sub['id']})

    def add(url, expected=1, **options):
        tasks = OTHER_NODE_TASKS if options.get('nodeId') == other else TASKS
        before = set(tasks)
        sub = api('/subscriptions', 'POST', {'name': 'Subscription overlap', 'url': url, 'nodeId': node,
                                             'directory': directory, **options})
        subscriptions.append(sub)
        result = check(sub)
        assert not result['errors'] and result['submitted'] in (0, expected), result
        # The periodic check can take the same item before this explicit check starts.
        assert len(set(tasks) - before) == expected and gids(sub) == set(tasks) - before, (sub, result)
        return sub

    api('/nodes', 'POST', {'id': other, 'name': 'Other download node', 'url': fixture + '/jsonrpc-other', 'downloadDirectory': directory})
    try:
        plain = add(fixture + feed + 'plain')
        assert check(plain)['submitted'] == 0
        previous_gids = gids(plain)
        result = api('/subscriptions/' + plain['id'] + '/redownload', 'POST')
        assert result['submitted'] == 1 and not result['errors'], result
        assert len(gids(plain) - previous_gids) == 1
        add(fixture + feed + 'plain-overlap', expected=0)

        first = add('https://mikanani.me' + feed + 'torrent', namePath='Show', season=2)
        final_directory = directory + '/Show/Season 2'
        gid, = gids(first)
        assert TASKS[gid]['dir'] == final_directory and TASKS[gid]['infoHash'] == SUBSCRIPTION_TORRENT_HASH
        alias = add('https://mikanime.tv' + feed + 'torrent', expected=0, directory=final_directory)
        overlap = add(fixture + feed + 'torrent-overlap', expected=0, directory=final_directory)
        assert check(alias)['submitted'] == check(overlap)['submitted'] == 0
        pair = add(fixture + feed + 'torrent-pair', expected=0, directory=final_directory)
        result = api('/subscriptions/' + pair['id'] + '/redownload', 'POST')
        assert result['submitted'] == 1 and not result['errors'] and len(gids(pair)) == 1, result
        add('https://mikanime.tv' + feed + 'torrent-overlap', directory=directory + '/Other Season')
        add(fixture + feed + 'torrent', nodeId=other, directory=final_directory)

        legacy_url = fixture + '/feed?prefix=legacy-subscription-dedup'
        legacy_dir = directory + '/Legacy'
        legacy_gid = 'f000000000000001'
        TASKS[legacy_gid] = {**TASKS[gid], 'gid': legacy_gid, 'status': 'complete', 'dir': legacy_dir}
        legacy = {'name': 'Legacy history', 'url': legacy_url, 'nodeId': node, 'directory': directory + '/Moved',
                  'enabled': False, 'history': [{'key': 'legacy-release', 'title': 'Legacy release', 'gid': legacy_gid,
                                                 'url': fixture + '/torrents/dedup-first.torrent', 'time': '2026-01-01T00:00:00Z'}]}
        assert api('/backup/import', 'POST', [legacy])['imported'] == 1
        legacy = next(s for s in api('/subscriptions') if s['url'] == legacy_url)
        subscriptions.append(legacy)
        add(fixture + feed + 'torrent-overlap&case=legacy', expected=0, directory=legacy_dir)
        assert gids(legacy) == {legacy_gid}
    finally:
        for sub in subscriptions:
            api('/subscriptions/' + sub['id'], 'DELETE')
        api('/nodes/' + other, 'DELETE')
        for gid in set(TASKS) - original_tasks:
            TASKS.pop(gid, None)
        OTHER_NODE_TASKS.clear()
    print('PASS subscription dedup: single round, redownload, Mikan aliases, torrent hash, node and destination isolation, legacy history')


def check_subscription_dedup_real(api, data):
    feed = '/RSS/subscription-dedup?kind=torrent'
    directory = Path(data) / 'downloads' / 'subscription-dedup'

    def add(origin):
        return api('/subscriptions', 'POST', {'name': 'Subscription overlap', 'url': origin + feed, 'nodeId': 'local',
                                              'directory': str(directory)})

    def history(sub):
        return next(s['history'] for s in api('/subscriptions') if s['id'] == sub['id'])

    downloaded = directory / 'subscription-overlap.bin'

    def check(sub):
        return api('/subscriptions/check', 'POST', {'id': sub['id']})

    def wait_for_download(sub):
        entry, = history(sub)
        gid = entry['gid']
        task_path = '/tasks/' + gid + '?node=local'
        for _ in range(100):
            task = api(task_path)
            if task['status'] in ('complete', 'error'):
                break
            time.sleep(.1)
        assert task['status'] == 'complete' and task['infoHash'] == SUBSCRIPTION_TORRENT_HASH, task
        assert downloaded.read_bytes() == SUBSCRIPTION_PAYLOAD
        return gid

    first = add('https://mikanani.me')
    result = check(first)
    assert result['submitted'] == 1 and not result['errors'], result
    gid = wait_for_download(first)
    alias = add('https://mikanime.tv')
    result = check(alias)
    assert result['submitted'] == 0 and result['duplicates'] == 1 and not result['errors'], result

    def completed_notice():
        return any(n['message'] == '下载完成：subscription-overlap.bin' for n in api('/state')['notices'])

    for _ in range(100):
        if completed_notice():
            break
        time.sleep(.1)
    else:
        raise AssertionError('Subscription completion was not recorded')
    action = api('/tasks/action', 'POST', {'action': 'forget', 'gids': [gid], 'nodeId': 'local'})
    assert not action[0]['error'], action

    result = check(alias)
    assert result['submitted'] == 0 and result['duplicates'] == 1 and not result['errors'], result
    assert not any(entry['gid'] for entry in history(alias))
    snapshot = api('/tasks?node=local')
    assert not any(task.get('infoHash') == SUBSCRIPTION_TORRENT_HASH
                   for status in ('active', 'waiting', 'stopped') for task in snapshot[status])
    assert downloaded.read_bytes() == SUBSCRIPTION_PAYLOAD

    downloaded.unlink()
    result = check(alias)
    assert result['submitted'] == 1 and not result['errors'], result
    wait_for_download(alias)

    downloaded.unlink()
    replacement = add('https://mikanani.tv')
    result = check(replacement)
    assert result['submitted'] == 1 and not result['errors'], result
    wait_for_download(replacement)
    for sub in (first, alias, replacement):
        api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS real aria2 subscription dedup: Mikan alias does not resubmit after completion and result removal')


def check_subscription_names(api, fixture, node):
    """Subscriptions saved without a name are named from their feed; Mikan works carry a poster."""
    mikan = api('/subscriptions', 'POST', {'name': '', 'url': fixture + '/RSS/Search?searchstr=' + parse.quote('测试作品'), 'nodeId': node, 'enabled': False})
    assert mikan['name'] == '测试作品 · Mikan', mikan
    plain = api('/subscriptions', 'POST', {'name': '  ', 'url': fixture + '/feed?naming=1', 'nodeId': node, 'enabled': False})
    assert plain['name'] == '测试订阅', plain
    named = api('/subscriptions', 'POST', {'name': ' 自定义 ', 'url': fixture + '/feed?naming=2', 'nodeId': node, 'enabled': False})
    assert named['name'] == '自定义', named
    linked = api('/subscriptions', 'POST', {'name': '', 'url': fixture + '/RSS/Bangumi?bangumiId=123&subgroupid=1', 'nodeId': node, 'enabled': False})
    assert linked['mikanId'] == '123' and linked['name'] == '测试订阅', linked
    listed = {s['id']: s for s in api('/subscriptions')}
    assert listed[linked['id']]['posters'] == ['/api/anime/123/poster'] and listed[plain['id']]['posters'] == [], listed[linked['id']]
    files = api('/subscriptions/' + linked['id'] + '/files')
    assert files == {'local': False, 'files': [], 'totalSize': 0} or node == 'local', files
    api('/subscriptions/missing/files', expected=404)
    for sub in [mikan, plain, named, linked]:
        assert api('/subscriptions/' + sub['id'] + '?deleteFiles=true', 'DELETE') == {'deleted': 0, 'failed': []}
    assert not any(s['id'] in {mikan['id'], plain['id'], named['id'], linked['id']} for s in api('/subscriptions'))
    print('PASS subscription names from feeds, Mikan posters listed, deleting without local files')


def finished_subscription(api, sub_id, data):
    gids = [h['gid'] for h in next(s for s in api('/subscriptions') if s['id'] == sub_id)['history'] if h['gid']]
    for _ in range(150):
        tasks = [api('/tasks/' + gid + '?node=local') for gid in gids]
        if all(t['status'] == 'complete' for t in tasks):
            return gids, [Path(data) / t['files'][0]['path'] for t in tasks]
        time.sleep(.2)
    raise AssertionError(tasks)


def check_subscription_files(api, fixture, data):
    """Real aria2: deleting a subscription with its files removes only what it downloaded, even in a shared folder."""
    first = api('/subscriptions', 'POST', {'name': '删除文件测试', 'url': fixture + '/feed?prefix=keep-a', 'nodeId': 'local', 'namePath': '删除测试'})
    other = api('/subscriptions', 'POST', {'name': '同目录订阅', 'url': fixture + '/feed?prefix=keep-b', 'nodeId': 'local', 'namePath': '删除测试'})
    for sub in [first, other]:
        assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == harness.FEED_VERSION
    gids, paths = finished_subscription(api, first['id'], data)
    _, kept = finished_subscription(api, other['id'], data)
    assert paths[0].parent == kept[0].parent, (paths, kept)
    sidecar = paths[0].with_name(paths[0].stem + '.chs.ass')
    sidecar.write_text('subtitle', encoding='utf-8')  # Not a video: only an aria2 file of this subscription, so not a sidecar either.
    listed = api('/subscriptions/' + first['id'] + '/files')
    names = sorted(Path(f['path']).name for f in listed['files'])
    assert listed['local'] and names == sorted(p.name for p in paths) and listed['totalSize'] == len(PAYLOAD) * len(paths), listed
    result = api('/subscriptions/' + first['id'] + '?deleteFiles=true', 'DELETE')
    assert result == {'deleted': len(paths), 'failed': []}, result
    assert not any(p.exists() for p in paths) and all(p.exists() for p in kept) and sidecar.exists()
    for gid in gids:
        api('/tasks/' + gid + '?node=local', expected=502)
    api('/subscriptions/' + other['id'], 'DELETE')
    assert all(p.exists() for p in kept), 'Deleting without the option keeps files'
    print('PASS deleting a subscription with its files: only its own downloads, tasks removed, shared folder kept')


def check_subscription_files_after_restart(api, fixture, data):
    """Relative custom directory and disabled media library must work after aria2 forgets the results."""
    settings = api('/state')['settings']
    api('/settings', 'PUT', {**settings, 'library': {**settings['library'], 'enabled': False}})
    directory = 'shared-relative'
    first = api('/subscriptions', 'POST', {'name': '重启后删除', 'url': fixture + '/feed?prefix=restart-a', 'nodeId': 'local', 'directory': directory})
    other = api('/subscriptions', 'POST', {'name': '重启后保留', 'url': fixture + '/feed?prefix=restart-b', 'nodeId': 'local', 'directory': directory})
    for sub in [first, other]:
        assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == harness.FEED_VERSION
    gids, paths = finished_subscription(api, first['id'], data)
    _, kept = finished_subscription(api, other['id'], data)
    assert all(p.is_file() and p.parent == Path(data) / directory for p in [*paths, *kept]), (paths, kept)
    endpoint = '/subscriptions/' + first['id']
    before = api(endpoint + '/files')
    assert {Path(f['path']) for f in before['files']} == set(paths), (before, paths)
    assert api('/local/restart', 'POST')['running']
    for gid in gids:
        api('/tasks/' + gid + '?node=local', expected=502)
    assert api(endpoint + '/files') == before
    replaced = paths.pop()
    replaced.write_bytes(b'a replacement at the same path')
    assert {Path(f['path']) for f in api(endpoint + '/files')['files']} == set(paths)
    legacy = replaced.with_name('legacy.mkv')
    legacy.write_bytes(b'old file with no task')
    browse = api(endpoint + '/files/browse')
    choices = {f['path']: f for f in browse['files']}
    assert not any(p.name in choices for p in kept), choices
    chosen = {'root': browse['root'], 'files': [choices[legacy.name], choices[paths[0].name]], 'deleteFiles': True}
    assert api(endpoint + '/delete', 'POST', chosen) == {'deleted': len(paths) + 1, 'failed': []}
    assert not any(p.exists() for p in [*paths, legacy]) and all(p.exists() for p in [*kept, replaced])
    api('/subscriptions/' + other['id'], 'DELETE')
    api('/settings', 'PUT', settings)
    print('PASS subscription files after aria2 restart with a relative custom directory and media library disabled')


def check_legacy_subscription_files(api, fixture, data):
    """Without a GID or library origin, the dialog can browse and delete only the files explicitly selected."""
    root = Path(data) / 'old-subscription-downloads'
    folder = root / '旧作品' / 'Season 2'
    folder.mkdir(parents=True)
    episode = folder / '旧剧集.mkv'
    subtitle = folder / '旧剧集.chs.ass'
    unrelated = folder / '另一订阅.mkv'
    partial = folder / '下载中.mkv'
    control = partial.with_suffix('.mkv.aria2')
    for file in (episode, subtitle, unrelated, partial, control):
        file.write_bytes(b'fixture')
    sub = api('/subscriptions', 'POST', {
        'name': '没有来源记录的旧订阅', 'url': fixture + '/feed?legacy=1', 'nodeId': 'local', 'enabled': False,
        'directory': root.name, 'namePath': '旧作品', 'season': 2,
        'history': [{'key': 'old', 'title': '旧剧集', 'url': fixture + '/expired.torrent',
                     'time': '2024-01-01T00:00:00Z', 'skipped': True}]
    })
    endpoint = '/subscriptions/' + sub['id']
    assert api(endpoint + '/files')['files'] == []
    browse = api(endpoint + '/files/browse')
    assert Path(browse['directory']) == folder and browse['parent'] == '旧作品', browse
    assert browse['files'][0]['name'] == episode.name and browse['files'][0]['matchesHistory'], browse
    assert {f['name'] for f in browse['files']} == {episode.name, subtitle.name, unrelated.name}, browse
    up = api(endpoint + '/files/browse?directory=' + parse.quote(browse['parent']))
    assert up['parent'] == '' and up['folders'][0]['path'] == '旧作品/Season 2', up
    api(endpoint + '/files/browse?directory=../', expected=400)
    choice = browse['files'][0]
    api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': [{**choice, 'path': '../state.json'}]}, expected=400)
    episode.write_bytes(b'file changed after it appeared in the preview')
    api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': [choice]}, expected=400)
    assert any(s['id'] == sub['id'] for s in api('/subscriptions')) and episode.is_file()
    browse = api(endpoint + '/files/browse')
    chosen = [f for f in browse['files'] if f['name'] in (episode.name, subtitle.name)]
    assert api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': chosen}) == {'deleted': 2, 'failed': []}
    assert not episode.exists() and not subtitle.exists() and all(p.is_file() for p in (unrelated, partial, control))
    assert all(s['id'] != sub['id'] for s in api('/subscriptions'))
    print('PASS legacy subscription files are selectable without task records, with scope and stale-file checks')
