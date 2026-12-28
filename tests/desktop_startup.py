"""Exercise actual bind failure and single-file assets without touching user startup settings."""
import http.client
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time
from urllib.request import urlopen, Request, build_opener, HTTPCookieProcessor, ProxyHandler
from urllib.error import HTTPError

direct = build_opener(ProxyHandler({}))
urlopen = direct.open

root = Path(__file__).resolve().parents[1]
publish = os.environ.get('TEST_PUBLISH_DIR')
command = [str(Path(publish).resolve() / ('Aelora.exe' if os.name == 'nt' else 'Aelora'))] if publish else ['dotnet', str(root / 'src/Aelora/bin/Release/net10.0/Aelora.dll')]
with tempfile.TemporaryDirectory(prefix='aria-desktop-test-') as data, socket.socket() as occupied:
    # Reserve two consecutive ports, leaving the third free for retry.
    while True:
        occupied.bind(('127.0.0.1', 0))
        port = occupied.getsockname()[1]
        second = socket.socket()
        try:
            second.bind(('127.0.0.1', port + 1))
            with socket.socket() as third:
                third.bind(('127.0.0.1', port + 2))
            break
        except OSError:
            second.close()
            occupied.close()
            occupied = socket.socket()
    occupied.listen()
    second.listen()
    env = {**os.environ, 'AELORA_DATA_DIR': data, 'AELORA_LOCAL_ENABLED': 'false',
           'AELORA_DESKTOP': 'false',
           'ASPNETCORE_URLS': f'http://127.0.0.1:{port}'}
    env.pop('AELORA_PASSWORD', None)
    with open(Path(data) / 'startup.log', 'w', encoding='utf-8') as log:
        process = subprocess.Popen(command, env=env, cwd=data if publish else root / 'src/Aelora', stdout=log, stderr=subprocess.STDOUT)
        try:
            base = f'http://127.0.0.1:{port + 2}'
            for attempt in range(150):
                try:
                    if urlopen(base + '/healthz', timeout=.3).status == 200:
                        break
                except (OSError, http.client.HTTPException):
                    if process.poll() is not None:
                        raise AssertionError(Path(data, 'startup.log').read_text(encoding='utf-8'))
                    time.sleep(.1)
            else:
                raise AssertionError(Path(data, 'startup.log').read_text(encoding='utf-8'))
            assert not (Path(data) / 'initial-password.txt').exists()
            assert urlopen(base).status == 200
            assert 'desktopSettings' in urlopen(base + '/js/desktop-settings.js').read().decode()
            client = build_opener(ProxyHandler({}), HTTPCookieProcessor())
            def api(path, method='GET', body=None):
                request = Request(base + '/api' + path, method=method,
                    data=json.dumps(body).encode() if body is not None else None,
                    headers={'Content-Type':'application/json', 'X-Aelora':'1'})
                return json.load(client.open(request))
            assert api('/auth') == {'authenticated': True, 'passwordRequired': False}
            state = api('/state')
            assert state['auth'] == {'passwordRequired': False, 'managedByEnv': False}
            assert state['desktop']['available'] is False
            assert state['desktop']['url'] == base + '/'
            for endpoint, method, body in [
                ('/desktop/autostart', 'PUT', {'enabled': True}),
                ('/desktop/lan', 'GET', None),
                ('/desktop/lan', 'PUT', {'enabled': True}),
                ('/desktop/shortcut', 'POST', None),
                ('/desktop/open-folder', 'POST', {'target': 'downloads'}),
                ('/desktop/quit', 'POST', None),
            ]:
                try:
                    api(endpoint, method, body)
                    raise AssertionError(f'Desktop operation {endpoint} was not rejected')
                except HTTPError as error:
                    assert error.code == 400
            info_path = Path(data) / '.instance.json'
            assert info_path.exists()
            info = json.loads(info_path.read_text(encoding='utf-8'))
            assert info['url'] == base + '/'
            dup = subprocess.run(command, env=env, cwd=data if publish else root / 'src/Aelora', capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=15)
            assert dup.returncode != 0, dup.stdout + dup.stderr
            assert base + '/' in dup.stderr, dup.stderr
            assert urlopen(base + '/healthz', timeout=2).status == 200
            print('PASS actual port +1/+2 retry, single-instance lock, final URL, static assets, desktop API rejection')
        finally:
            process.terminate()
            process.wait(timeout=15)
            second.close()

# A program bound only to 127.0.0.1 does not collide with a wildcard bind on Windows, yet localhost would reach it.
# The app must notice it and move to the next port instead of sharing the port with it.
with tempfile.TemporaryDirectory(prefix='aria-desktop-test-') as data, socket.socket() as loopback:
    while True:
        loopback.bind(('127.0.0.1', 0))
        port = loopback.getsockname()[1]
        try:
            with socket.socket() as probe:
                probe.bind(('0.0.0.0', port + 1))
            break
        except OSError:
            loopback.close()
            loopback = socket.socket()
    loopback.listen()
    env = {**os.environ, 'AELORA_DATA_DIR': data, 'AELORA_LOCAL_ENABLED': 'false', 'AELORA_DESKTOP': 'false',
           'AELORA_UPDATE_CHECK': 'false', 'ASPNETCORE_URLS': f'http://0.0.0.0:{port}'}
    env.pop('AELORA_PASSWORD', None)
    with open(Path(data) / 'startup.log', 'w', encoding='utf-8') as log:
        process = subprocess.Popen(command, env=env, cwd=data if publish else root / 'src/Aelora', stdout=log, stderr=subprocess.STDOUT)
        try:
            base = f'http://127.0.0.1:{port + 1}'
            for attempt in range(150):
                try:
                    if urlopen(base + '/healthz', timeout=.3).status == 200:
                        break
                except (OSError, http.client.HTTPException):
                    if process.poll() is not None:
                        raise AssertionError(Path(data, 'startup.log').read_text(encoding='utf-8'))
                    time.sleep(.1)
            else:
                raise AssertionError(Path(data, 'startup.log').read_text(encoding='utf-8'))
            info = json.loads((Path(data) / '.instance.json').read_text(encoding='utf-8'))
            assert info['url'] == f'http://localhost:{port + 1}/', info
            print('PASS port taken only on loopback is skipped before binding the wildcard address')
        finally:
            process.terminate()
            process.wait(timeout=15)
