"""Exercise Mikan torrent failover across the site list against local sites and the real bundled aria2."""
import hashlib
import json
import threading
import time
from html import escape
from urllib import request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from integration import start_app
from real_downloads import bencode

info = {b'name': b'fallback-fixture.bin', b'length': 4, b'piece length': 16384,
        b'pieces': hashlib.sha1(b'test').digest()}
torrent = bencode({b'info': info})
MIKAN_ORIGIN = 'https://mikanani.me'
FEED_PATH = '/RSS/Bangumi?bangumiId=123&subgroupid=1'
TORRENT_PATH = '/Download/20260804/episode?label=keep%2Fme&source=rss'


class Site(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        self.server.requests.append(self.path)
        if self.path == '/' and self.server.mikan_home:
            body = b'<html><title>Mikan Project</title></html>'
        elif self.path == FEED_PATH:
            url = escape(MIKAN_ORIGIN + TORRENT_PATH)
            body = (f'<rss><channel><title>Mikan fixture</title><item><title>Episode</title>'
                    f'<enclosure url="{url}" type="application/x-bittorrent" length="{len(torrent)}"/>'
                    '</item></channel></rss>').encode()
        else:
            mode = self.server.mode
            if mode == 'error':
                self.send_error(503)
                return
            if mode == 'disconnect':
                self.connection.close()
                return
            body = {'valid': torrent, 'html': b'<html>polluted</html>', 'invalid': b'd4:info',
                    'large': b'd' * (16 * 1024 * 1024 + 1)}[mode]
        self.send_response(200)
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except (ConnectionError, OSError):
            pass


def check_subscription(api, primary, backup, origins):
    backup.mikan_home = True
    primary.mode, backup.mode = 'valid', 'html'
    settings = api('/state')['settings']
    api('/settings', 'PUT', {**settings, 'proxyTorrentDownloads': False})
    assert api('/mikan/sites/check', 'POST')['active'] == origins[1]

    sub = api('/subscriptions', 'POST', {'name': 'Mikan fixture', 'url': MIKAN_ORIGIN + FEED_PATH,
                                         'nodeId': 'local', 'enabled': False})
    sub_path = '/subscriptions/' + sub['id']
    result = api(sub_path + '/redownload', 'POST')
    assert result == {'submitted': 1, 'skipped': 0, 'errors': []}, result
    entry, = next(s for s in api('/subscriptions') if s['id'] == sub['id'])['history']
    assert entry['url'] == MIKAN_ORIGIN + TORRENT_PATH, entry
    task = api('/tasks/' + entry['gid'] + '?node=local')
    assert task['infoHash'] == hashlib.sha1(bencode(info)).hexdigest(), task
    assert backup.requests.count(FEED_PATH) == 1 and FEED_PATH not in primary.requests
    assert backup.requests.count(TORRENT_PATH) == primary.requests.count(TORRENT_PATH) == 1
    print('PASS Mikan subscription: active site and fallback preserve torrent path and query with generic prefetch disabled')


def main():
    sites = []
    for mode in ['html', 'valid']:
        site = ThreadingHTTPServer(('127.0.0.1', 0), Site)
        site.mode, site.requests, site.mikan_home = mode, [], False
        threading.Thread(target=site.serve_forever, daemon=True).start()
        sites.append(site)
    primary, backup = sites
    origins = [f'http://127.0.0.1:{site.server_port}' for site in sites]
    _, _, api, cleanup, data = start_app(True)
    try:
        settings = api('/state')['settings']
        # Neither local site serves a Mikan home page, so the site check keeps the list order: primary first.
        settings['mikanSites'] = origins
        api('/settings', 'PUT', settings)
        assert api('/state')['settings']['mikanSites'] == origins
        path = '/Download/20260804/test.torrent?test=1'

        def hits(site):
            # Site checks also request '/'; only torrent requests count here.
            return [r for r in site.requests if r == path]

        def add():
            return api('/tasks', 'POST', {'urls': [origins[0] + path], 'nodeId': 'local',
                       'options': {'pause': 'true'}, 'directory': str(Path(data) / 'downloads')})[0]

        def check(result):
            assert not result['error'], result
            task = api('/tasks/' + result['gid'] + '?node=local')
            assert task['infoHash'] == hashlib.sha1(bencode(info)).hexdigest(), task
            assert task['bittorrent']['info']['name'] == 'fallback-fixture.bin', task
            assert task['status'] == 'paused', task
            api('/tasks/action', 'POST', {'action': 'remove', 'gids': [result['gid']], 'nodeId': 'local'})
            api('/tasks/action', 'POST', {'action': 'forget', 'gids': [result['gid']], 'nodeId': 'local'})

        for mode in ['html', 'error', 'invalid', 'disconnect', 'large']:
            primary.mode = mode
            previous = len(hits(backup))
            check(add())
            assert len(hits(backup)) == previous + 1
            print('PASS fallback on ' + mode)
        primary.mode = 'valid'
        previous = len(hits(backup))
        check(add())
        assert len(hits(backup)) == previous
        print('PASS primary success does not contact backup')
        primary.mode = backup.mode = 'html'
        failed = add()
        assert failed['gid'] is None and all(str(s.server_port) in failed['error'] for s in sites), failed
        print('PASS both failures reported without creating a task')
        settings['mikanSites'] = [origins[0]]
        api('/settings', 'PUT', settings)
        previous = len(hits(backup))
        assert add()['error'] and len(hits(backup)) == previous
        print('PASS a single site disables fallback')
        settings['mikanSites'] = [origins[0], origins[0] + '/']
        api('/settings', 'PUT', settings)
        previous = len(hits(primary))
        assert add()['error'] and len(hits(primary)) == previous + 1
        print('PASS same site is only attempted once')
        primary.mode, backup.mode = 'error', 'valid'
        settings['mikanSites'] = origins
        api('/settings', 'PUT', settings)
        node = next(n for n in api('/state')['nodes'] if n['id'] == 'local')
        body = json.dumps({'jsonrpc': '2.0', 'id': 'old-task', 'method': 'aria2.addUri',
                           'params': ['token:' + node['secret'], [origins[0] + path],
                                      {'max-tries': '1', 'retry-wait': '0'}]}).encode()
        with request.urlopen(request.Request(node['url'], data=body, headers={'Content-Type': 'application/json'})) as response:
            old_gid = json.load(response)['result']
        for _ in range(50):
            if api('/tasks/' + old_gid)['status'] == 'error':
                break
            time.sleep(.1)
        else:
            raise AssertionError('Old HTTP task did not fail')
        retried = api('/tasks/action', 'POST', {'action': 'retry', 'gids': [old_gid], 'nodeId': 'local'})[0]
        assert not retried['error'], retried
        task = api('/tasks/' + retried['result'])
        assert task['infoHash'] == hashlib.sha1(bencode(info)).hexdigest(), task
        assert task['files'][0]['path'].endswith('fallback-fixture.bin'), task
        assert not any(t['gid'] == old_gid for t in api('/tasks')['stopped'])
        api('/tasks/action', 'POST', {'action': 'remove', 'gids': [retried['result']], 'nodeId': 'local'})
        print('PASS old failed HTTP task retries through backup as a BT task')
        check_subscription(api, primary, backup, origins)
    finally:
        cleanup()
        for site in sites:
            site.shutdown()
            site.server_close()


if __name__ == '__main__':
    main()
