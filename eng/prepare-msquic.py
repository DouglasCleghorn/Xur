#!/usr/bin/env python3
"""Stage Microsoft's stable Linux x64 QUIC transport beside the self-contained manager."""
from email.parser import Parser
import gzip
import hashlib
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import urllib.request

REPO = 'https://packages.microsoft.com/ubuntu/26.04/prod'
DIST = REPO + '/dists/resolute'
SIGNER = 'AA86F75E427A19DD33346403EE4D7792F748182B'


def fetch(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        data = response.read()
    if not data:
        raise ValueError(f'Empty download for {url}')
    return data


def verified(url, digest):
    if not re.fullmatch(r'[a-f0-9]{64}', digest or ''):
        raise ValueError(f'Missing or invalid SHA-256 for {url}')
    data = fetch(url)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f'SHA-256 mismatch for {url}')
    return data


def latest(index):
    candidates = []
    for record in index.split('\n\n'):
        if not record.startswith('Package: libmsquic\n'):
            continue
        package = Parser().parsestr(record)
        if package['Architecture'] == 'amd64' and re.fullmatch(r'2\.\d+\.\d+', package['Version']):
            candidates.append(package)
    return max(candidates, key=lambda p: tuple(map(int, p['Version'].split('.'))))


def stage(output, work):
    key = work/'microsoft.gpg'
    subprocess.run(['gpg', '--dearmor', '--output', key],
                   input=fetch('https://packages.microsoft.com/keys/microsoft-2025.asc'), check=True)
    for name in ('Release', 'Release.gpg'):
        (work/name).write_bytes(fetch(f'{DIST}/{name}'))
    status = subprocess.check_output(['gpgv', '--keyring', key, '--status-fd=1',
                                      work/'Release.gpg', work/'Release'], text=True)
    if f'[GNUPG:] VALIDSIG {SIGNER} ' not in status:
        raise ValueError('Unexpected Microsoft repository signer')
    index = 'main/binary-amd64/Packages.gz'
    release = Parser().parsestr((work/'Release').read_text())
    digest = next(line.split()[0] for line in release['SHA256'].splitlines() if line.endswith(' ' + index))
    package = latest(gzip.decompress(verified(f'{DIST}/{index}', digest)).decode())
    version = package['Version']
    archive = work/'libmsquic.deb'
    archive.write_bytes(verified(f"{REPO}/{package['Filename']}", package['SHA256']))
    subprocess.run(['dpkg-deb', '--extract', archive, work/'root'], check=True)
    library = work/'root/usr/lib/x86_64-linux-gnu'/f'libmsquic.so.{version}'
    notices = output/'licenses/msquic'
    notices.mkdir(parents=True, exist_ok=True)
    for name in ('LICENSE', 'THIRD-PARTY-NOTICES'):
        (notices/name).write_bytes(fetch(f'https://raw.githubusercontent.com/microsoft/msquic/v{version}/{name}'))
    (notices/'package.txt').write_text(str(package))
    # Xur bundle entries must be ordinary files. Materialize the SONAME directly.
    shutil.copy2(library, output/'libmsquic.so.2')
    print(f'MsQuic {version} verified and staged in {output}')


if __name__ == '__main__':
    root = Path(__file__).resolve().parents[1]/'.build'
    root.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=root) as temporary:
        stage(Path(sys.argv[1]), Path(temporary))
