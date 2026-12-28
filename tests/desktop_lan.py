"""Opt-in desktop integration check using a temporary profile, random password and this machine's private IPs."""
from contextlib import contextmanager
import ipaddress
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import time
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPCookieProcessor, ProxyHandler, Request

root = Path(__file__).resolve().parents[1]
password = secrets.token_urlsafe(24)


def client(base):
    opener = build_opener(ProxyHandler({}), HTTPCookieProcessor())

    def call(path, method='GET', body=None, expected=200):
        request = Request(base + path, method=method,
                          data=json.dumps(body).encode() if body is not None else None,
                          headers={'X-Aelora': '1', 'Content-Type': 'application/json'})
        try:
            with opener.open(request, timeout=10) as response:
                assert response.status == expected, (path, response.status)
                return json.load(response)
        except HTTPError as error:
            if error.code != expected:
                raise AssertionError((path, error.code, error.read())) from error

    call('/api/state', expected=401)
    call('/api/auth/login', 'POST', {'password': password})
    return call


@contextmanager
def desktop(data, *args):
    env = {**os.environ, 'AELORA_DATA_DIR': data, 'AELORA_DOWNLOAD_DIR': str(Path(data, 'downloads')),
           'AELORA_DESKTOP': 'true', 'AELORA_LOCAL_ENABLED': 'false', 'AELORA_UPDATE_CHECK': 'false',
           'AELORA_PASSWORD': password}
    for key in ('ASPNETCORE_URLS', 'DOTNET_URLS', 'URLS'):
        env.pop(key, None)
    log = Path(data, 'test.log')
    with log.open('w', encoding='utf-8') as output:
        process = subprocess.Popen(['dotnet', 'bin/Release/net10.0/Aelora.dll', '--autostart', *args],
                                   cwd=root / 'src/Aelora', env=env, stdout=output, stderr=subprocess.STDOUT,
                                   creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        local = None
        try:
            for _ in range(200):
                info = Path(data, '.instance.json')
                if info.exists():
                    instance = json.loads(info.read_text(encoding='utf-8'))
                    if instance['processId'] == process.pid:
                        break
                assert process.poll() is None, 'desktop exited during startup'
                time.sleep(.1)
            else:
                raise AssertionError('desktop did not start')
            base = instance['url'].rstrip('/')
            local = client(base)
            yield local, urlsplit(base)
        except Exception:
            print(log.read_text(encoding='utf-8', errors='replace'))
            raise
        finally:
            try:
                if local is not None:
                    local('/api/desktop/quit', 'POST')
                    assert process.wait(timeout=15) == 0
            finally:
                if process.poll() is None:
                    process.terminate()
                    process.wait(timeout=15)


def verify_lan(local, base):
    status = local('/api/desktop/lan')
    assert status['enabled'] and status['urls'], status
    for url in status['urls']:
        address = urlsplit(url)
        assert address.port == base.port and ipaddress.IPv4Address(address.hostname).is_private
        remote = client(url)
        assert remote('/healthz')['status'] == 'ok'
        assert not remote('/api/state')['desktop']['available']
        remote('/api/desktop/lan', 'PUT', {'enabled': False}, expected=403)
        remote('/api/desktop/quit', 'POST', expected=403)
    print(f"PASS local and authenticated LAN on port {base.port}, desktop operations stay local")
    return status['urls']


if __name__ == '__main__':
    if sys.platform not in ('win32', 'darwin'):
        sys.exit('This check needs Windows or macOS.')
    with tempfile.TemporaryDirectory(prefix='aelora-lan-') as data, socket.socket() as occupied:
        try:
            occupied.bind(('127.0.0.1', 8080))
            occupied.listen()
        except OSError:
            pass  # Already occupied.
        with desktop(data) as (local, base):
            assert base.hostname == 'localhost' and base.port > 8080, base
            current = local('/api/state')['desktop']
            assert current['available'] and not current['lan']['enabled'] and not current['lan']['urls']
            assert local('/api/desktop/lan', 'PUT', {'enabled': True})['enabled']
            verify_lan(local, base)
        occupied.close()
        for option in ('--urls', '--Kestrel:Endpoints:Custom:Url'):
            with desktop(data, option, 'http://127.0.0.1:0') as (local, base):
                assert base.hostname == '127.0.0.1'
                assert 'lan' not in local('/api/state')['desktop']
                local('/api/desktop/lan', 'PUT', {'enabled': True}, expected=400)
                print(f'PASS {option} overrides saved LAN preference')
        with desktop(data) as (local, base):
            urls = verify_lan(local, base)
            status = local('/api/desktop/lan', 'PUT', {'enabled': False})
            assert not status['enabled'] and not status['urls']
            for url in urls:
                address = urlsplit(url)
                for _ in range(50):
                    with socket.socket() as probe:
                        probe.settimeout(.5)
                        if probe.connect_ex((address.hostname, address.port)) != 0:
                            break
                    time.sleep(.1)
                else:
                    raise AssertionError('LAN socket still open')
            assert local('/healthz')['status'] == 'ok'
            print('PASS persisted across restart, LAN listener removed, loopback still usable')
            # Simulate another local service owning one LAN binding without taking the loopback port.
            url = urls[0]
            address = urlsplit(url)
            with socket.socket() as busy:
                if os.name == 'nt':
                    busy.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
                else:
                    busy.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                busy.bind((address.hostname, address.port))
                busy.listen()
                status = local('/api/desktop/lan', 'PUT', {'enabled': True})
                assert url not in status['urls'] and status['warning'], status
                assert local('/healthz')['status'] == 'ok'
            assert url in local('/api/desktop/lan')['urls']
            print('PASS unavailable LAN address omitted, refresh retries after port is free')
            local('/api/desktop/lan', 'PUT', {'enabled': False})
        with desktop(data) as (local, base):
            status = local('/api/desktop/lan')
            assert not status['enabled'] and not status['urls']
            print('PASS disabled preference persists')
