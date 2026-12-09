"""Assemble, sign, and optionally package a macOS desktop publish directory."""

import argparse
import base64
from contextlib import contextmanager, ExitStack
import json
import os
from pathlib import Path
import plistlib
import re
import secrets
import shutil
import subprocess
import sys
import tempfile
import time

from macos_macho import minimum_macos, version_key


NAME = 'Aelora'
EXECUTABLE = 'Aelora'
BUNDLE_IDENTIFIER = 'com.aelora.app'
ICON = Path(__file__).resolve().parents[1] / 'assets/AppIcon.png'
SIGNING_SECRETS = (
    'MACOS_CERT_P12', 'MACOS_CERT_PASSWORD', 'APPLE_TEAM_ID',
    'APPLE_NOTARY_KEY', 'APPLE_NOTARY_KEY_ID', 'APPLE_NOTARY_ISSUER_ID',
)


def command(*args, **kwargs):
    return subprocess.run(args, check=True, **kwargs)


def make_icon(work, destination):
    iconset = work / 'AppIcon.iconset'
    iconset.mkdir()
    for size in (16, 32, 128, 256, 512):
        for scale, suffix in ((1, ''), (2, '@2x')):
            pixels = str(size * scale)
            filename = iconset / f'icon_{size}x{size}{suffix}.png'
            command('sips', '-z', pixels, pixels, ICON, '--out', filename, stdout=subprocess.DEVNULL)
    command('iconutil', '-c', 'icns', iconset, '-o', destination)


def bundle_version(tag):
    """Return the one-to-three integer version Info.plist requires for any release tag.

    The release workflow runs for every tag and publishes Windows assets only when both macOS jobs succeed,
    so tags such as v1.2 or nightly must not fail the build.
    """
    match = re.match(r'v?(\d+)(?:\.(\d+))?(?:\.(\d+))?', tag)
    if match is None:
        print(f'Release tag {tag!r} has no numeric version; using 0.0.0 for the application bundle', flush=True)
        return '0.0.0'
    return '.'.join(str(int(part or 0)) for part in match.groups())


def prepare_app(publish, app, work, tag):
    contents = app / 'Contents'
    macos = contents / 'MacOS'
    frameworks = contents / 'Frameworks'
    helpers = contents / 'Helpers'
    resources = contents / 'Resources'
    for folder in (macos, frameworks, helpers, resources):
        folder.mkdir(parents=True)

    runtime = [macos / EXECUTABLE]
    shutil.copy2(publish / EXECUTABLE, runtime[0])
    native_files = sorted(publish.glob('*.dylib'))
    if (publish / 'createdump').is_file():
        native_files.append(publish / 'createdump')
    for source in native_files:
        runtime.append(macos / source.name)
        shutil.copy2(source, runtime[-1])

    aria_source = publish / 'aria2'
    aria2 = helpers / 'aria2c'
    shutil.copy2(aria_source / 'aria2c', aria2)
    libraries = sorted(aria_source.glob('*.dylib'))
    for source in libraries:
        shutil.copy2(source, frameworks / source.name)
    # Libraries stay together and keep their existing @loader_path references.
    # Only the launcher's executable crosses from Helpers to Frameworks.
    dependencies = subprocess.check_output(('otool', '-L', str(aria2)), text=True)
    changes = []
    for source in libraries:
        relative = f'@loader_path/{source.name}'
        if re.search(r'^\s*' + re.escape(relative) + r' \(', dependencies, re.MULTILINE):
            changes.extend(('-change', relative, f'@loader_path/../Frameworks/{source.name}'))
    if changes:
        command('install_name_tool', *changes, aria2)

    for filename in (
        'appsettings.json', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md', 'README.md',
    ):
        shutil.copy2(publish / filename, resources / filename)
    for filename in ('appsettings.Development.json', f'{EXECUTABLE}.staticwebassets.endpoints.json'):
        if (publish / filename).is_file():
            shutil.copy2(publish / filename, resources / filename)
    shutil.copytree(publish / 'wwwroot', resources / 'wwwroot')
    aria_resources = resources / 'aria2'
    shutil.copytree(aria_source / 'licenses', aria_resources / 'licenses')
    shutil.copy2(aria_source / 'bundle-manifest.json', aria_resources / 'bundle-manifest.json')
    make_icon(work, resources / 'AppIcon.icns')

    nested_code = [*(frameworks / source.name for source in libraries), aria2, *runtime[1:]]
    version = bundle_version(tag)
    minimums = ['15.0']  # The minimum macOS version supported by .NET 10.
    for binary in [*nested_code, runtime[0]]:
        minimum = minimum_macos(binary)
        print(f'{binary.relative_to(contents)}: macOS deployment target {minimum}', flush=True)
        minimums.append(minimum)
    minimum = max(minimums, key=version_key)
    with (contents / 'Info.plist').open('wb') as output:
        plistlib.dump({
            'CFBundleIdentifier': BUNDLE_IDENTIFIER,
            'CFBundleName': NAME,
            'CFBundleDisplayName': NAME,
            'CFBundleExecutable': EXECUTABLE,
            'CFBundleIconFile': 'AppIcon',
            'CFBundlePackageType': 'APPL',
            'CFBundleShortVersionString': version,
            'CFBundleVersion': version,
            'LSMinimumSystemVersion': minimum,
            'LSUIElement': True,
        }, output)

    print(f'{NAME} requires macOS {minimum} or later', flush=True)
    return nested_code


def security(*args, **kwargs):
    try:
        return command('security', *args, **kwargs)
    except subprocess.CalledProcessError:
        raise RuntimeError(f'Failed to run security {args[0]} for the temporary signing keychain') from None


@contextmanager
def signing_identity(work, values):
    if not values:
        yield ('--sign', '-'), None
        return

    keychain = work / 'signing.keychain-db'
    certificate = work / 'certificate.p12'
    notary_key = work / 'notary-key.p8'
    for path, variable in ((certificate, 'MACOS_CERT_P12'), (notary_key, 'APPLE_NOTARY_KEY')):
        path.write_bytes(base64.b64decode(''.join(values[variable].split()), validate=True))
        path.chmod(0o600)

    password = secrets.token_urlsafe()
    security('create-keychain', '-p', password, keychain)
    try:
        security('set-keychain-settings', '-lut', '7200', keychain)
        security('unlock-keychain', '-p', password, keychain)
        security('import', certificate, '-k', keychain, '-f', 'pkcs12',
                 '-P', values['MACOS_CERT_PASSWORD'], '-T', '/usr/bin/codesign')
        security('set-key-partition-list', '-S', 'apple-tool:,apple:,codesign:', '-s', '-k', password, keychain)
        identities = security('find-identity', '-v', '-p', 'codesigning', keychain,
                              capture_output=True, text=True).stdout
        team = re.escape(values['APPLE_TEAM_ID'])
        match = re.search(r'\b([0-9A-F]{40}) "Developer ID Application: [^"\n]+ \(' + team + r'\)"', identities)
        if match is None:
            raise RuntimeError('The imported certificate has no valid Developer ID Application identity for APPLE_TEAM_ID')
        signing = ('--sign', match[1], '--keychain', keychain, '--timestamp')
        notary = ('--key', notary_key, '--key-id', values['APPLE_NOTARY_KEY_ID'],
                  '--issuer', values['APPLE_NOTARY_ISSUER_ID'])
        yield signing, notary
    finally:
        subprocess.run(('security', 'delete-keychain', keychain), check=False)


def sign_app(app, nested_code, work, signing, hardened):
    runtime_options = ('--options', 'runtime') if hardened else ()
    for binary in nested_code:
        command('codesign', '--force', *signing, *runtime_options, binary)

    entitlements_option = ()
    if hardened:
        entitlements = work / 'app-entitlements.plist'
        with entitlements.open('wb') as output:
            plistlib.dump({
                'com.apple.security.cs.allow-jit': True,
                'com.apple.security.cs.allow-unsigned-executable-memory': True,
            }, output)
        entitlements_option = ('--entitlements', entitlements)
    command('codesign', '--force', *signing, *runtime_options, *entitlements_option, app)
    command('codesign', '--verify', '--deep', '--strict', '--verbose=2', app)


def notarize(path, notary):
    result = subprocess.run(('xcrun', 'notarytool', 'submit', path, *notary, '--wait',
                             '--timeout', '45m', '--output-format', 'json'), capture_output=True, text=True)
    print(result.stdout, flush=True)
    response = json.loads(result.stdout) if result.stdout.strip() else {}
    if result.returncode or response.get('status') != 'Accepted':
        if response.get('id'):
            subprocess.run(('xcrun', 'notarytool', 'log', response['id'], *notary), check=False)
        raise RuntimeError(f'Apple notarization failed for {path.name}: {result.stderr.strip()}')


def staple(path):
    command('xcrun', 'stapler', 'staple', path)
    command('xcrun', 'stapler', 'validate', path)


def diagnose_dmg(path):
    """Best-effort evidence of disk-image and file usage; never changes mounts or system services."""
    for args in (('hdiutil', 'info'), ('df', '-h', str(path.parent)), ('lsof', '-nP', '+D', str(path.parent))):
        print('$ ' + ' '.join(args), file=sys.stderr, flush=True)
        try:
            result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                    text=True, errors='replace', timeout=10, check=False)
            print('\n'.join(result.stdout.splitlines()[:100]), file=sys.stderr, flush=True)
        except (OSError, subprocess.TimeoutExpired) as error:
            print(f'Diagnostic unavailable: {error}', file=sys.stderr, flush=True)


def image_from_folder(stage, path):
    # hdiutil can fail transiently on hosted macOS runners while a background process holds a disk resource.
    # Keep each failed image separate: it may be partial or still in use, so never overwrite it on retry.
    if path.exists():
        raise FileExistsError(f'Output already exists: {path}')
    environment = {**os.environ, 'LC_ALL': 'C'}
    attempts = 4
    for attempt in range(1, attempts + 1):
        destination = path.parent / f'create-{attempt}'
        destination.mkdir()
        candidate = destination / path.name
        print(f'Creating DMG (attempt {attempt}/{attempts}): {candidate}', flush=True)
        try:
            result = command('hdiutil', 'create', '-format', 'UDZO', '-fs', 'HFS+', '-volname', NAME,
                             '-srcfolder', stage, candidate, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                             text=True, errors='replace', env=environment)
        except subprocess.CalledProcessError as error:
            output = error.stdout or ''
            print(output, end='' if output.endswith('\n') else '\n', flush=True)
            if 'resource busy' not in output.lower() or attempt == attempts:
                diagnose_dmg(path)
                raise
            delay = 2 ** attempt
            print(f'Disk-image resource is busy; retrying in {delay} seconds.', flush=True)
            time.sleep(delay)
            continue
        print(result.stdout, end='' if result.stdout.endswith('\n') else '\n', flush=True)
        # Only publish a fully created, checksum-verified image. Signing and notarization run once afterward.
        command('hdiutil', 'verify', candidate)
        candidate.rename(path)
        return


def create_dmg(app, path, signing, notary):
    if notary is not None:
        # Staple the application itself before imaging it. A ticket stapled only to the disk image does not
        # travel with the app copied to /Applications, so an offline first launch could not verify it.
        archive = path.parent / f'{app.stem}.zip'
        command('ditto', '-c', '-k', '--keepParent', app, archive)
        notarize(archive, notary)
        archive.unlink()
        staple(app)

    stage = path.parent / 'image'
    stage.mkdir()
    command('ditto', app, stage / app.name)
    (stage / 'Applications').symlink_to('/Applications')
    image_from_folder(stage, path)
    if notary is None:
        return

    command('codesign', *signing, path)
    command('codesign', '--verify', '--verbose=2', path)
    notarize(path, notary)
    staple(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('publish', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('tag')
    parser.add_argument('--dmg', type=Path)
    args = parser.parse_args()

    values = {name: value for name in SIGNING_SECRETS if (value := os.environ.pop(name, ''))}
    missing = set(SIGNING_SECRETS).difference(values)
    if values and missing:
        parser.error('Incomplete macOS signing credentials. Missing ' + ', '.join(sorted(missing)))
    if values and args.dmg is None:
        parser.error('Supply --dmg when using Developer ID signing and notarization')

    output = args.output.resolve()
    app_path = output / f'{NAME}.app'
    dmg = args.dmg.resolve() if args.dmg is not None else None
    for path in (app_path, dmg):
        if path is not None and path.exists():
            parser.error(f'Output already exists: {path}')
    output.mkdir(parents=True, exist_ok=True)
    with ExitStack() as temporary:
        work = Path(temporary.enter_context(tempfile.TemporaryDirectory(prefix='.macos-app-', dir=output)))
        app = work / app_path.name
        image = None
        if dmg is not None:
            dmg.parent.mkdir(parents=True, exist_ok=True)
            image_work = Path(temporary.enter_context(tempfile.TemporaryDirectory(prefix='.macos-dmg-', dir=dmg.parent)))
            image = image_work / dmg.name
        nested_code = prepare_app(args.publish.resolve(), app, work, args.tag)
        if not values:
            print('Signing macOS application ad hoc', flush=True)
        with tempfile.TemporaryDirectory(prefix='credentials-', dir=work) as credentials:
            with signing_identity(Path(credentials), values) as (signing, notary):
                sign_app(app, nested_code, work, signing, hardened=bool(values))
                if image is not None:
                    create_dmg(app, image, signing, notary)
        environment = {name: value for name, value in os.environ.items() if not name.startswith('DYLD_')}
        command(app / 'Contents/Helpers/aria2c', '--version', cwd=work, env=environment)
        app.rename(app_path)
        if image is not None:
            image.rename(dmg)


if __name__ == '__main__':
    main()
