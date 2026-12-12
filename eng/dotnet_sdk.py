"""Resolve Xur's stable SDK channel and verify the Linux x64 archive before use."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]


def select():
    settings = json.loads((ROOT / 'global.json').read_text())['sdk']
    channel = settings['version'].rsplit('.', 1)[0]

    def verify(executable):
        version = subprocess.check_output([executable, '--version'], cwd=ROOT, text=True).strip()
        if not re.fullmatch(re.escape(channel) + r'\.\d+', version):
            raise ValueError(f'Expected a stable .NET {channel} SDK, found {version}')
        return version

    if os.environ.get('XUR_DOTNET'):
        executable = shutil.which(os.environ['XUR_DOTNET'])
        if not executable:
            raise ValueError('XUR_DOTNET must name an executable .NET SDK')
        sdk = Path(executable).absolute()
        verify(sdk)
        return sdk

    url = f'https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json'
    with urllib.request.urlopen(url, timeout=30) as response:
        releases = json.load(response)
    version = releases['latest-sdk']
    if not re.fullmatch(re.escape(channel) + r'\.\d+', version):
        raise ValueError(f'Invalid stable SDK version {version}')
    root = Path(os.environ.get('XUR_BUILD_ROOT', Path.home()/'.local/share/xur-build')).absolute() / 'sdks'
    root.mkdir(parents=True, exist_ok=True)
    target = root / version
    if not target.exists():
        sdk = next(s for release in releases['releases'] for s in (release.get('sdks') or [release['sdk']])
                   if s['version'] == version)
        asset = next(f for f in sdk['files'] if f['rid'] == 'linux-x64' and f['url'].endswith('.tar.gz'))
        if not asset['url'].startswith('https://'):
            raise ValueError('Expected HTTPS for the SDK download')
        with tempfile.TemporaryDirectory(dir=root) as work:
            archive = Path(work)/'sdk.tar.gz'
            with urllib.request.urlopen(asset['url'], timeout=120) as source, archive.open('wb') as output:
                shutil.copyfileobj(source, output)
            with archive.open('rb') as source:
                if hashlib.file_digest(source, 'sha512').hexdigest() != asset['hash'].lower():
                    raise ValueError('SDK SHA-512 mismatch')
            stage = Path(work)/'sdk'
            with tarfile.open(archive) as tar:
                tar.extractall(stage, filter='data')
            if verify(stage/'dotnet') != version:
                raise ValueError('Unexpected SDK archive contents')
            try:
                stage.rename(target)
            except OSError:
                # A concurrent build may have installed the same SDK first.
                if not target.is_dir():
                    raise
    if verify(target/'dotnet') != version:
        raise ValueError(f'Unexpected SDK in {target}')
    return target/'dotnet'


if __name__ == '__main__':
    print(select())
