"""Read the macOS deployment target from bundled Mach-O files."""

import re
import subprocess


def version_key(value):
    parts = tuple(map(int, value.split('.')))
    return parts + (0,) * (3 - len(parts))


def minimum_macos(path):
    output = subprocess.check_output(('otool', '-l', str(path)), text=True)
    versions = re.findall(
        r'^\s*cmd LC_BUILD_VERSION\s*\n\s*cmdsize \d+\s*\n'
        r'\s*platform (?:1|MACOS)\s*\n\s*minos ([\d.]+)\s*$',
        output, flags=re.MULTILINE,
    )
    versions += re.findall(
        r'^\s*cmd LC_VERSION_MIN_MACOSX\s*\n\s*cmdsize \d+\s*\n'
        r'\s*version ([\d.]+)\s*$',
        output, flags=re.MULTILINE,
    )
    if not versions:
        raise RuntimeError(f'Missing macOS deployment target in {path}')
    return max(versions, key=version_key)
