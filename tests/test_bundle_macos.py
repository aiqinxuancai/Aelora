"""Portable regression tests for the macOS bundler's Mach-O command sequence.

Real Mach-O editing and execution are additionally tested on both macOS CI runners.
"""
from pathlib import Path
from contextlib import redirect_stdout
import io
import json
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).resolve().parents[1] / 'scripts/bundle-macos.py'
APP_SCRIPT = SCRIPT.with_name('bundle-macos-app.py')
sys.path.insert(0, str(SCRIPT.parent))

from macos_macho import minimum_macos


class BundleTests(unittest.TestCase):
    def test_app_bundle_uses_aelora_identity(self):
        bundle = runpy.run_path(str(APP_SCRIPT))
        self.assertEqual(bundle['NAME'], 'Aelora')
        self.assertEqual(bundle['EXECUTABLE'], 'Aelora')
        self.assertEqual(bundle['BUNDLE_IDENTIFIER'], 'com.aelora.app')

    def exercise(self, fail_edit=False):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            prefix = root / 'brew'
            source = prefix / 'bin/aria2c'
            crypto = prefix / 'lib/libcrypto.3.dylib'
            ssh = prefix / 'lib/libssh2.1.dylib'
            for path in (source, crypto, ssh):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b'signed Mach-O fixture')
            destination = root / 'bundle'
            dependencies = {source: [str(ssh)], ssh: [str(ssh), str(crypto)], crypto: [str(crypto)]}
            calls = []

            def output(args, **kwargs):
                if args[:2] == ('brew', '--prefix'):
                    return str(prefix)
                if args[:2] == ('brew', 'deps'):
                    return ''
                if args[:2] == ('brew', 'info'):
                    return '{}'
                if args[:2] == ('otool', '-l'):
                    return (
                        'cmd LC_RPATH\ncmdsize 48\npath /opt/homebrew/lib (offset 12)\n'
                        'cmd LC_BUILD_VERSION\ncmdsize 32\nplatform 1\nminos 15.2\nsdk 15.5\n'
                    )
                if args[:2] == ('otool', '-L'):
                    path = Path(args[2])
                    deps = dependencies.get(path, ['@loader_path/libcrypto.3.dylib'])
                    return str(path) + ':\n' + '\n'.join('\t' + dep + ' (compatibility version 1.0.0)' for dep in deps) + '\n\t/usr/lib/libSystem.B.dylib (compatibility version 1.0.0)'
                raise AssertionError(args)

            def run(args, **kwargs):
                calls.append(args)
                self.assertNotIn('--remove-signature', args)
                self.assertTrue(kwargs.get('check'), args)
                if fail_edit and args[0] == 'install_name_tool':
                    raise subprocess.CalledProcessError(1, args)
                return subprocess.CompletedProcess(args, 0)

            with patch.object(sys, 'argv', [str(SCRIPT), str(destination)]), patch('subprocess.check_output', side_effect=output), patch('subprocess.run', side_effect=run):
                if fail_edit:
                    with self.assertRaises(subprocess.CalledProcessError):
                        runpy.run_path(str(SCRIPT), run_name='__main__')
                    self.assertFalse(any('--sign' in call for call in calls))
                    self.assertFalse((destination / 'bundle-manifest.json').exists())
                    return
                runpy.run_path(str(SCRIPT), run_name='__main__')

            edits = [call for call in calls if call[0] == 'install_name_tool']
            self.assertEqual(len(edits), 3)
            self.assertEqual(len({call[-1] for call in edits}), 3)
            ssh_edit = next(call for call in edits if call[-1].endswith('libssh2.1.dylib'))
            self.assertIn('-change', ssh_edit)
            self.assertIn('-id', ssh_edit)
            self.assertIn('-delete_rpath', ssh_edit)
            last_edit = max(i for i, call in enumerate(calls) if call[0] == 'install_name_tool')
            for target in destination.glob('*'):
                if target.is_file() and target.name != 'bundle-manifest.json':
                    sign = ['codesign', '--force', '--sign', '-', str(target)]
                    verify = ['codesign', '--verify', '--strict', str(target)]
                    self.assertGreater(calls.index(sign), last_edit)
                    self.assertGreater(calls.index(verify), calls.index(sign))
            self.assertEqual(calls[-1], [str(destination / 'aria2c'), '--version'])
            manifest = json.loads((destination / 'bundle-manifest.json').read_text(encoding='utf-8'))
            self.assertEqual(manifest['minimum_macos'], '15.2')
            self.assertEqual({item['name'] for item in manifest['files']}, {source.name, crypto.name, ssh.name})
            self.assertEqual({item['minimum_macos'] for item in manifest['files']}, {'15.2'})
            self.assertEqual({item['source'] for item in manifest['files']},
                             {str(path.resolve()) for path in (source, crypto, ssh)})

    def test_edit_before_resign_and_verify(self):
        self.exercise()

    def test_edit_failure_aborts_bundle(self):
        self.exercise(fail_edit=True)

    def test_minimum_macos_uses_latest_slice_with_numeric_sort(self):
        commands = (
            'cmd LC_VERSION_MIN_MACOSX\ncmdsize 16\nversion 15.10\nsdk 15.11\n'
            'cmd LC_BUILD_VERSION\ncmdsize 32\nplatform MACOS\nminos 15.2\nsdk 15.5\n'
        )
        with patch('subprocess.check_output', return_value=commands):
            self.assertEqual(minimum_macos(Path('universal')), '15.10')
        with patch('subprocess.check_output', return_value='cmd LC_RPATH\n'):
            with self.assertRaisesRegex(RuntimeError, 'Missing macOS deployment target'):
                minimum_macos(Path('invalid'))


    def test_bundle_version_accepts_every_release_tag(self):
        bundle_version = runpy.run_path(str(APP_SCRIPT))['bundle_version']
        cases = {
            'v1.2.3': '1.2.3', '1.2.3-beta.1+build.5': '1.2.3', 'v1.2': '1.2.0', 'v7': '7.0.0',
            'v2026.12.02': '2026.12.2', 'nightly': '0.0.0', 'release-1.2.3': '0.0.0',
        }
        for tag, expected in cases.items():
            with self.subTest(tag=tag):
                self.assertEqual(bundle_version(tag), expected)


class DmgTests(unittest.TestCase):
    @unittest.skipUnless(sys.platform == 'darwin', 'Real hdiutil requires macOS')
    def test_real_dmg_creation(self):
        create_dmg = runpy.run_path(str(APP_SCRIPT))['create_dmg']
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            app = root / 'Fixture App.app'
            app.mkdir()
            (app / 'payload.txt').write_text('DMG packaging fixture', encoding='utf-8')
            path = root / 'Fixture Image.dmg'
            create_dmg(app, path, ('--sign', '-'), None)
            self.assertGreater(path.stat().st_size, 0)
            command = subprocess.run(('hdiutil', 'imageinfo', '-format', str(path)),
                                     check=True, capture_output=True, text=True)
            self.assertIn('UDZO', command.stdout)

    def exercise(self, failures=(), verify_failure=False, notary=False):
        functions = runpy.run_path(str(APP_SCRIPT))
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            stage = root / 'source with spaces'
            stage.mkdir()
            (stage / 'signed-app').write_bytes(b'signed app stays intact')
            path = root / 'release.dmg'
            calls, images, observations = [], [], []
            events = []
            sleeps = []
            output = io.StringIO()

            def run(args, **kwargs):
                calls.append(args)
                if args[:2] == ('hdiutil', 'create'):
                    candidate = Path(args[-1])
                    self.assertFalse(candidate.exists(), 'Every attempt needs a fresh output')
                    self.assertFalse(path.exists(), 'A partial image cannot become the output')
                    self.assertEqual(Path(args[args.index('-srcfolder') + 1]), stage if not notary else root / 'image')
                    self.assertEqual(kwargs['env']['LC_ALL'], 'C')
                    for previous in images:
                        self.assertEqual(previous.read_bytes(), b'partial image', 'Do not reuse or remove a failed image')
                    images.append(candidate)
                    if len(images) <= len(failures):
                        candidate.write_bytes(b'partial image')
                        raise subprocess.CalledProcessError(1, args, output=failures[len(images) - 1])
                    candidate.write_bytes(b'complete image')
                    return subprocess.CompletedProcess(args, 0, stdout='created: ' + str(candidate) + '\n')
                if args[:2] == ('hdiutil', 'verify'):
                    events.append('verify-image')
                    self.assertEqual(Path(args[-1]).read_bytes(), b'complete image')
                    if verify_failure:
                        raise subprocess.CalledProcessError(1, args)
                elif args[0] == 'ditto' and '-c' in args:
                    events.append('archive-app')
                    Path(args[-1]).write_bytes(b'zip')
                elif args[0] == 'codesign':
                    events.append('verify-dmg-signature' if '--verify' in args else 'sign-dmg')
                return subprocess.CompletedProcess(args, 0, stdout='diagnostic output\n')

            def sleep(delay):
                sleeps.append(delay)

            def notarize(target, _credentials):
                events.append('notarize-dmg' if target == path else 'notarize-app')

            def staple(target):
                events.append('staple-dmg' if target == path else 'staple-app')

            def invoke():
                if notary:
                    app = stage / 'Example.app'
                    app.mkdir()
                    functions['create_dmg'](app, path, ('--sign', 'fixture'), ('--key', 'fixture'))
                else:
                    functions['image_from_folder'](stage, path)

            with patch('subprocess.run', side_effect=run), patch('time.sleep', side_effect=sleep), \
                    patch.object(Path, 'symlink_to'), redirect_stdout(output), \
                    patch.dict(functions['create_dmg'].__globals__, {'notarize': notarize, 'staple': staple}):
                if verify_failure or len(failures) >= 4 or any('resource busy' not in text.lower() for text in failures):
                    with self.assertRaises(subprocess.CalledProcessError) as raised:
                        invoke()
                    observations.append(raised.exception)
                    self.assertFalse(path.exists(), 'A failed or corrupt image cannot be published')
                else:
                    invoke()
                    self.assertEqual(path.read_bytes(), b'complete image')
                self.assertEqual((stage / 'signed-app').read_bytes(), b'signed app stays intact')
            return calls, sleeps, output.getvalue(), observations, events

    def test_resource_busy_retries_partial_images_and_verifies_success(self):
        calls, sleeps, output, _, _ = self.exercise(failures=(
            'hdiutil: create failed - Resource busy\n', 'hdiutil: create failed - Resource busy\n'))
        creates = [args for args in calls if args[:2] == ('hdiutil', 'create')]
        self.assertEqual(len(creates), 3)
        self.assertEqual(len({args[-1] for args in creates}), 3)
        self.assertEqual(sleeps, [2, 4])
        self.assertEqual(calls[-1][:2], ('hdiutil', 'verify'))
        self.assertIn('attempt 3/4', output)
        self.assertIn('Resource busy', output)

    def test_first_attempt_success_does_not_wait(self):
        calls, sleeps, _, _, events = self.exercise()
        self.assertEqual(sum(args[:2] == ('hdiutil', 'create') for args in calls), 1)
        self.assertEqual(events, ['verify-image'])
        self.assertFalse(sleeps)

    def test_resource_busy_is_bounded_and_keeps_failure_details(self):
        calls, sleeps, _, errors, _ = self.exercise(failures=('hdiutil: create failed - Resource busy\n',) * 4)
        self.assertEqual(sum(args[:2] == ('hdiutil', 'create') for args in calls), 4)
        self.assertEqual(sleeps, [2, 4, 8])
        self.assertIn(('hdiutil', 'info'), calls)
        self.assertIn('Resource busy', errors[0].stdout)

    def test_non_busy_error_fails_without_retry(self):
        calls, sleeps, _, errors, _ = self.exercise(failures=('hdiutil: create failed - No space left on device\n',))
        self.assertEqual(sum(args[:2] == ('hdiutil', 'create') for args in calls), 1)
        self.assertFalse(sleeps)
        self.assertIn('No space left', errors[0].stdout)

    def test_corrupt_image_is_never_published_or_retried(self):
        calls, sleeps, _, _, _ = self.exercise(verify_failure=True)
        self.assertEqual(sum(args[:2] == ('hdiutil', 'create') for args in calls), 1)
        self.assertFalse(sleeps)

    def test_retry_preserves_app_notarization_and_signs_dmg_once_after_verification(self):
        _, sleeps, _, _, events = self.exercise(failures=('hdiutil: create failed - Resource busy\n',), notary=True)
        self.assertEqual(sleeps, [2])
        self.assertEqual(events, ['archive-app', 'notarize-app', 'staple-app', 'verify-image',
                                  'sign-dmg', 'verify-dmg-signature', 'notarize-dmg', 'staple-dmg'])

    def test_existing_output_is_not_overwritten(self):
        create_image = runpy.run_path(str(APP_SCRIPT))['image_from_folder']
        with tempfile.TemporaryDirectory() as folder, patch('subprocess.run') as run:
            root = Path(folder)
            path = root / 'existing.dmg'
            path.write_bytes(b'existing release')
            with self.assertRaises(FileExistsError):
                create_image(root / 'source', path)
            run.assert_not_called()
            self.assertEqual(path.read_bytes(), b'existing release')

    def test_diagnostic_failures_do_not_hide_packaging_failure(self):
        diagnose = runpy.run_path(str(APP_SCRIPT))['diagnose_dmg']
        with patch('subprocess.run', side_effect=OSError('diagnostic unavailable')) as run:
            diagnose(Path('release') / 'output.dmg')
            self.assertEqual(run.call_count, 3)


if __name__ == '__main__':
    unittest.main()
