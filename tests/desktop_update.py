"""Install an update end to end with a published Windows build: check, download, verify, replace the program and restart.

The installed copy is TEST_PUBLISH_DIR copied to a temporary folder. The release served by a local fixture is built from
TEST_UPDATE_SOURCE (another published version, default: the same build) plus a marker file, so the test can prove the files
were replaced, the data folder kept and the program started again. It runs in desktop mode with --autostart, so no browser opens.
"""
import hashlib
import http.client
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.request import Request, build_opener, ProxyHandler
import zipfile
import socket

if os.name != 'nt':
    print('SKIP desktop update: the end-to-end install test currently covers Windows packages only')
    sys.exit(0)

publish = Path(os.environ['TEST_PUBLISH_DIR']).resolve()
source = Path(os.environ.get('TEST_UPDATE_SOURCE') or publish).resolve()
expected_version = os.environ.get('TEST_UPDATE_EXPECTED_VERSION')
opener = build_opener(ProxyHandler({}))
PACKAGE = 'Aria2Fast.Web-win-x64.zip'


def free_port():
    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        return s.getsockname()[1]


def api(base, path, method='GET'):
    request = Request(base + '/api' + path, method=method, data=b'' if method == 'POST' else None,
                      headers={'X-Aria2Fast': '1', 'Content-Type': 'application/json'})
    with opener.open(request, timeout=10) as response:
        return json.load(response)


def eventually(check, description, timeout=120):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = check()
            if result:
                return result
        except (OSError, http.client.HTTPException, json.JSONDecodeError):
            pass
        time.sleep(.5)
    raise AssertionError(description)


with tempfile.TemporaryDirectory(prefix='aria2fast-update-') as folder:
    root = Path(folder)
    app = root / 'Aria2Fast Web'
    shutil.copytree(publish, app, ignore=shutil.ignore_patterns('data'))
    package = root / 'server' / PACKAGE
    package.parent.mkdir()
    with zipfile.ZipFile(package, 'w', zipfile.ZIP_DEFLATED) as archive:
        for file in source.rglob('*'):
            if file.is_file() and 'data' not in file.relative_to(source).parts:
                archive.write(file, file.relative_to(source))
        archive.writestr('update-marker.txt', 'installed by update')
    digest = hashlib.sha256(package.read_bytes()).hexdigest()

    class Release(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            base = f'http://127.0.0.1:{self.server.server_port}'
            if self.path == '/releases/latest':
                body = json.dumps({'tag_name': 'v99.0.0', 'html_url': base + '/releases/tag/v99.0.0', 'draft': False, 'prerelease': False,
                                   'published_at': '2026-12-02T00:00:00Z', 'body': 'fixture',
                                   'assets': [{'name': PACKAGE, 'browser_download_url': base + '/download/' + PACKAGE,
                                               'size': package.stat().st_size, 'digest': 'sha256:' + digest}]}).encode()
                content_type = 'application/json'
            elif self.path == '/download/' + PACKAGE:
                body, content_type = package.read_bytes(), 'application/zip'
            else:
                self.send_error(404)
                return
            self.send_response(200)
            self.send_header('Content-Type', content_type)
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    server = ThreadingHTTPServer(('127.0.0.1', 0), Release)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    port = free_port()
    base = f'http://127.0.0.1:{port}'
    env = {**os.environ, 'ARIA2FAST_DESKTOP': 'true', 'ARIA2FAST_LOCAL_ENABLED': 'false', 'ARIA2FAST_UPDATE_CHECK': 'false',
           'ARIA2FAST_UPDATE_URL': f'http://127.0.0.1:{server.server_port}/releases/latest', 'ASPNETCORE_URLS': base}
    env.pop('ARIA2FAST_PASSWORD', None)
    env.pop('ARIA2FAST_DATA_DIR', None)
    first = subprocess.Popen([str(app / 'Aria2Fast.Web.exe'), '--autostart'], cwd=root, env=env)
    data = app / 'data'
    current_pid = first.pid
    try:
        status = eventually(lambda: api(base, '/update'), 'The installed copy did not start')
        before = status['instance']
        if status['development']:
            print('SKIP desktop update: development builds (tags without a version number) do not update themselves')
            sys.exit(0)
        (data / 'kept.txt').write_text('user data', encoding='utf-8')
        status = api(base, '/update/check', 'POST')
        assert status['hasUpdate'] and status['canInstall'], status
        assert status['package']['name'] == PACKAGE, status
        api(base, '/update/download', 'POST')
        status = eventually(lambda: (s := api(base, '/update'))['download']['state'] in ('ready', 'failed') and s,
                            'The package was not downloaded')
        assert status['download']['state'] == 'ready', status
        api(base, '/update/install', 'POST')
        assert first.wait(timeout=60) == 0, 'The installed version did not exit for the update'
        after = eventually(lambda: (s := api(base, '/update'))['instance'] != before and s, 'The updated program did not start again')
        current_pid = json.loads((data / '.instance.json').read_text(encoding='utf-8'))['processId']
        assert (app / 'update-marker.txt').read_text(encoding='utf-8') == 'installed by update'
        assert (data / 'kept.txt').read_text(encoding='utf-8') == 'user data'
        assert (data / 'state.json').exists() and not (app / '.update-backup').exists()
        if expected_version:
            assert after['current'] == expected_version, after
        notices = eventually(lambda: [n['message'] for n in api(base, '/state')['notices'] if n['message'].startswith('已更新到')],
                             'The restarted version did not report the finished update', timeout=20)
        assert notices == ['已更新到 ' + after['current']], notices
        assert not (data / 'update' / 'last-result.json').exists()
        log = (data / 'update' / 'update.log').read_text(encoding='utf-8')
        assert '更新完成' in log, log
        print(f"PASS desktop update: {status['current']} -> {after['current']}, files replaced, data kept, restarted (PID {current_pid})")
    except Exception:
        log = data / 'update' / 'update.log'
        if log.exists():
            print(log.read_text(encoding='utf-8'), file=sys.stderr)
        raise
    finally:
        try:
            api(base, '/desktop/quit', 'POST')
            time.sleep(3)
        except (OSError, http.client.HTTPException):
            pass
        for pid in {first.pid, current_pid}:
            subprocess.run(['taskkill', '/PID', str(pid), '/T', '/F'], capture_output=True)
        server.shutdown()
        time.sleep(1)
