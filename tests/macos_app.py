"""Test the signed macOS distribution in an isolated data directory."""
import argparse
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import plistlib
import signal
import subprocess
import sys
import tempfile
import threading
import time
from urllib.error import HTTPError
from urllib.request import build_opener, ProxyHandler, Request

from integration import free_port, PAYLOAD


REOPENED = '重新打开已有实例：'
CLIENT = build_opener(ProxyHandler({}))


def run(*args, **options):
    return subprocess.run(args, check=True, timeout=30, **options)


def eventually(check, description, timeout=25):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if result := check():
            return result
        time.sleep(.1)
    raise AssertionError(description)


def api(base, endpoint, body=None, *, method=None):
    payload = json.dumps(body).encode() if body is not None else None
    request = Request(base + '/api' + endpoint, data=payload, method=method,
                      headers={'Content-Type': 'application/json', 'X-Aelora': '1'})
    with CLIENT.open(request, timeout=15) as response:
        return json.load(response)


def first_page(base, attempts):
    """The first request JITs the whole pipeline of a cold, non-ReadyToRun build; slow runners need more than one try."""
    try:
        with CLIENT.open(base + '/', timeout=10) as page:
            return page.read()
    except (OSError, http.client.HTTPException) as error:
        attempts.append(f'{time.strftime("%H:%M:%S")} {type(error).__name__}: {error}')
        return None


def diagnose(port, attempts):
    """Shows who holds the web port and what the servers are doing, so an unanswered request explains itself."""
    print('Page request attempts:', *(attempts or ['(none)']), sep='\n', file=sys.stderr)
    for command in (['/usr/sbin/lsof', '-nP', f'-iTCP:{port}'], ['/bin/ps', '-axo', 'pid,ppid,stat,%cpu,etime,command']):
        lines = subprocess.run(command, capture_output=True, text=True).stdout.splitlines()
        if command[0] == '/bin/ps':
            lines = lines[:1] + [line for line in lines[1:] if any(name in line for name in ('Aelora', 'aria2c', 'Safari'))]
        print('$ ' + ' '.join(command), *lines, sep='\n', file=sys.stderr)


def instance(data):
    try:
        return json.loads((data / '.instance.json').read_text(encoding='utf-8'))
    except FileNotFoundError:
        return None


def content(path):
    return path.read_text(encoding='utf-8', errors='replace') if path.exists() else ''


def verify_bundle(app):
    contents = app / 'Contents'
    info = plistlib.loads((contents / 'Info.plist').read_bytes())
    assert info['CFBundleIdentifier'] == 'com.aelora.app', info
    assert info['CFBundleName'] == info['CFBundleDisplayName'] == 'Aelora', info
    assert info['LSUIElement'] is True, info
    assert int(info['LSMinimumSystemVersion'].split('.')[0]) >= 15, info
    assert (contents / 'Resources/AppIcon.icns').is_file()
    assert (contents / 'Helpers/aria2c').is_file()
    run('/usr/bin/codesign', '--verify', '--deep', '--strict', str(app))


def copy_app(source, dmg, root):
    app = root / source.name
    verify_bundle(source)
    if dmg is None:
        run('/usr/bin/ditto', str(source), str(app))
        return app

    mount = root / 'Install Aelora'
    mount.mkdir()
    run('/usr/bin/hdiutil', 'verify', str(dmg), stdout=subprocess.DEVNULL)
    run('/usr/bin/hdiutil', 'attach', '-readonly', '-nobrowse', '-mountpoint', str(mount), str(dmg))
    try:
        assert (mount / 'Applications').readlink() == Path('/Applications')
        mounted_app = mount / app.name
        verify_bundle(mounted_app)
        run('/usr/bin/ditto', str(mounted_app), str(app))
    finally:
        run('/usr/bin/hdiutil', 'detach', str(mount))
    return app


class Download(BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header('Content-Length', str(len(PAYLOAD)))
        self.end_headers()
        self.wfile.write(PAYLOAD)

    def log_message(self, *_):
        pass


def live_processes(command_prefix):
    output = run('/bin/ps', '-axo', 'pid=,command=', capture_output=True, text=True).stdout
    return [int(pid) for pid, command in (line.split(None, 1) for line in output.splitlines() if line.strip())
            if command == str(command_prefix) or command.startswith(str(command_prefix) + ' ')]


def quit_server(data, current, executable):
    assert api(current['url'].rstrip('/'), '/desktop/quit', {}) == {'ok': True}
    eventually(lambda: instance(data) is None and current['processId'] not in live_processes(executable),
               'The instance and its background process should exit after a graceful quit')


def launch_services(app, base, data, output):
    run('/usr/bin/open', '--stdout', str(output), '--stderr', str(output), str(app), '--args',
        '--urls', base, '--AELORA_DATA_DIR', str(data), '--AELORA_LOCAL_ENABLED', 'true',
        '--AELORA_DESKTOP', 'true')


def verify_runtime(app, root):
    executable = app / 'Contents/MacOS/Aelora'
    aria2 = app / 'Contents/Helpers/aria2c'
    data = root / 'Data with spaces'
    data.mkdir()
    (data / 'state.json').write_text(json.dumps({'settings': {
        'localRpcPort': free_port(), 'localBtPort': free_port(), 'localDhtPort': free_port(),
        'trackerAutoUpdate': False,
    }}), encoding='utf-8')
    env = dict(os.environ, AELORA_DATA_DIR=str(data), AELORA_DESKTOP='true',
               AELORA_LOCAL_ENABLED='true', ASPNETCORE_ENVIRONMENT='Production')
    env.pop('AELORA_PASSWORD', None)
    url = f'http://127.0.0.1:{free_port()}'
    aqua = run('/bin/launchctl', 'managername', capture_output=True, text=True).stdout.strip() == 'Aqua'
    launcher = [str(executable), '--urls', url]
    logs = [data / 'desktop.log', data / 'desktop-error.log', root / 'ls-start.log', root / 'ls-reopen.log']
    attempts = []

    try:
        first = subprocess.Popen(launcher, cwd=root, env=env,
                                 stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        try:
            run(*launcher, cwd=root, env=env, stdin=subprocess.DEVNULL, capture_output=True, text=True)
            output, _ = first.communicate(timeout=25)
            assert first.returncode == 0, output
        finally:
            if first.poll() is None:
                first.kill()
                first.communicate(timeout=5)
        current = eventually(lambda: instance(data), 'Launcher did not publish a running server')
        base = current['url'].rstrip('/')
        assert base == url and current['processId'] != first.pid, current
        assert current['openedBrowser'] is True, current
        eventually(lambda: live_processes(executable) == [current['processId']], 'Expected exactly one server')
        page = eventually(lambda: first_page(base, attempts), 'The server did not answer its first page request', timeout=60)
        assert b'Aelora' in page
        with CLIENT.open(base + '/js/desktop-settings.js', timeout=5) as script:
            assert b'desktopSettings' in script.read()
        state = api(base, '/state')
        assert state['desktop']['bundle'] and state['desktop']['platform'] == 'macos', state['desktop']
        assert Path(state['desktop']['dataDirectory']).resolve() == data
        assert Path(state['desktop']['downloadDirectory']).resolve() == data / 'downloads'
        assert state['local']['running'], state['local']
        assert live_processes(aria2), 'aria2 must start from the bundle'
        if aqua:
            eventually(lambda: api(base, '/state')['desktop']['tray'], 'The AppKit status item did not attach')
            reopened = run(*launcher, cwd=root, env=env, capture_output=True, text=True)
            assert REOPENED in reopened.stdout, reopened.stdout
            assert instance(data)['processId'] == current['processId']

        try:
            api(base, '/desktop/shortcut', {})
            raise AssertionError('A DMG installation should not create a secondary shortcut')
        except HTTPError as error:
            assert error.code == 400, error

        with ThreadingHTTPServer(('127.0.0.1', 0), Download) as server:
            fixture = f'http://127.0.0.1:{server.server_port}'
            threading.Thread(target=server.serve_forever, daemon=True).start()
            try:
                def add(name, options):
                    result, = api(base, '/tasks', {'urls': [fixture + '/' + name], 'nodeId': 'local',
                                                 'options': options})
                    assert not result['error'], result
                    return result['gid']

                downloaded = add('bundle.bin', {})
                eventually(lambda: api(base, f'/tasks/{downloaded}?node=local')['status'] == 'complete',
                           'Bundled aria2 did not complete the HTTP download')
                assert (data / 'downloads/bundle.bin').read_bytes() == PAYLOAD
                paused = add('restore.bin', {'pause': 'true'})
                eventually(lambda: api(base, f'/tasks/{paused}?node=local')['status'] == 'paused',
                           'Expected a paused task to test graceful session saving')
                quit_server(data, current, executable)
                assert not live_processes(aria2)
                assert 'restore.bin' in content(data / 'aria2.session')
            finally:
                server.shutdown()

        home = root / 'Test Home'
        agent = home / 'Library/LaunchAgents/com.aelora.app.plist'
        legacy_agent = home / 'Library/LaunchAgents/com.aria2fast.web.plist'
        agent.parent.mkdir(parents=True)
        auto_log = data / 'autostart.log'
        logs.append(auto_log)
        with auto_log.open('w', encoding='utf-8') as output:
            auto = subprocess.Popen([*launcher, '--server', '--autostart'], cwd=root, env=dict(env, HOME=str(home)),
                                    stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT)
            try:
                current = eventually(lambda: instance(data), 'Direct login start did not publish its address')
                assert current['processId'] == auto.pid and current['openedBrowser'] is False, current

                def auto_start_status():
                    return api(url, '/state')['desktop']

                legacy_agent.write_bytes(b'')
                status = auto_start_status()
                assert not status['autoStart'] and not status['legacyAutoStart'], status

                legacy_agent.write_text('<plist><dict><key>ProgramArguments</key>', encoding='utf-8')
                status = auto_start_status()
                assert not status['autoStart'] and not status['legacyAutoStart'], status

                legacy_agent.write_bytes(plistlib.dumps({'ProgramArguments': [str(root / 'missing' / 'Aelora')]}))
                status = auto_start_status()
                assert not status['autoStart'] and not status['legacyAutoStart'], status

                def write_legacy_agent(target):
                    with legacy_agent.open('wb') as output:
                        plistlib.dump({'Label': 'com.aria2fast.web',
                                       'ProgramArguments': [str(target), '--server', '--autostart']}, output)

                write_legacy_agent(executable)
                status = auto_start_status()
                assert not status['autoStart'] and status['legacyAutoStart'], status
                assert not api(url, '/desktop/autostart', {'enabled': False}, method='PUT')['autoStart']
                assert not agent.exists() and not legacy_agent.exists()
                status = auto_start_status()
                assert not status['autoStart'] and not status['legacyAutoStart'], status

                write_legacy_agent(executable)
                assert auto_start_status()['legacyAutoStart']
                status = api(url, '/desktop/autostart', {'enabled': True}, method='PUT')
                assert status['autoStart'] and not status['legacyAutoStart'], status
                assert agent.exists() and not legacy_agent.exists()
                plist = plistlib.loads(agent.read_bytes())
                assert plist['ProgramArguments'] == [str(executable), '--server', '--autostart',
                                                      '--urls', url, '--AELORA_DATA_DIR', str(data)], plist
                assert plist['RunAtLoad'] and plist['StandardOutPath'] == str(data / 'desktop.log'), plist
                status = api(url, '/desktop/autostart', {'enabled': False}, method='PUT')
                assert not status['autoStart'] and not status['legacyAutoStart'], status
                assert not agent.exists() and not legacy_agent.exists()
                quit_server(data, current, executable)
                assert auto.wait(timeout=5) == 0
            finally:
                if auto.poll() is None:
                    auto.terminate()
                    auto.wait(timeout=10)

        # A replacement application sees the same external state and aria2 session.
        saved = root / 'Previous application.app'
        app.rename(saved)
        run('/usr/bin/ditto', str(saved), str(app))
        if aqua:
            launch_services(app, url, data, logs[2])
        else:
            print('SKIP LaunchServices and status item interactions: no Aqua login session')
            run(*launcher, cwd=root, env=env, stdin=subprocess.DEVNULL)
        current = eventually(lambda: instance(data), 'Replacement application did not start')
        base = current['url'].rstrip('/')
        assert api(base, f'/tasks/{paused}?node=local')['status'] == 'paused'
        assert (data / 'downloads/bundle.bin').read_bytes() == PAYLOAD
        if aqua:
            eventually(lambda: api(base, '/state')['desktop']['tray'], 'The replacement status item did not attach')
            prior = content(logs[0]).count(REOPENED)
            launch_services(app, url, data, logs[3])
            eventually(lambda: REOPENED in content(logs[3]) or content(logs[0]).count(REOPENED) > prior,
                       'A second ordinary LaunchServices open did not reopen the workspace')
            assert instance(data)['processId'] == current['processId']
        quit_server(data, current, executable)
        verify_bundle(app)
        print('PASS signed bundle, detached and concurrent launch, bundled download, graceful quit and upgrade recovery')
    except Exception:
        for log in logs:
            if log.exists():
                print(f'{log.name}\n{content(log)[-6000:]}', file=sys.stderr)
        diagnose(url.rsplit(':', 1)[1], attempts)
        raise
    finally:
        for binary in (executable, aria2):
            for pid in live_processes(binary):
                try:
                    os.kill(pid, signal.SIGTERM)
                except ProcessLookupError:
                    pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('dmg', nargs='?', type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='aelora-macos-') as folder:
        root = Path(folder).resolve()
        app = copy_app(args.app.resolve(), args.dmg.resolve() if args.dmg else None, root)
        verify_runtime(app, root)


if __name__ == '__main__':
    main()
