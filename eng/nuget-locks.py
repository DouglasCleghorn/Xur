#!/usr/bin/env python3
"""Check every committed NuGet lock, or refresh it for review."""
import argparse
import os
from pathlib import Path
import subprocess

from source_files import source_files

ROOT = Path(__file__).resolve().parents[1]


def projects(root):
    files = source_files(root)
    # T3 deliberately resolves its own dependencies on each MCP installation.
    targets = [p for p in files if p.suffix == '.csproj' and p != root/'tools/Xur.Mcp/Xur.Mcp.csproj']
    targets.append(root/'tools/Xur.Robotics/print_markers.cs')
    locks = {p.with_name('packages.lock.json') for p in targets}
    for path in files:
        if path.name == 'packages.lock.json' and path not in locks:
            raise ValueError(f'No restore target for {path.relative_to(root)}')
    return targets


def restore(root, refresh):
    sdk = os.environ.get('XUR_DOTNET') or 'dotnet'
    targets = projects(root)
    for target in targets:
        if not refresh and not target.with_name('packages.lock.json').is_file():
            raise SystemExit(f'Missing lock for {target.relative_to(root)}. Run python3 eng/nuget-locks.py --refresh')
    if refresh:
        for target in targets:
            subprocess.run([sdk, 'restore', target, '--force-evaluate', '-p:RestoreLockedMode=false',
                            '--verbosity', 'quiet'], cwd=root, check=True)
    # Recheck the final graph after all parent projects have restored shared references.
    for target in targets:
        subprocess.run([sdk, 'restore', target, '--locked-mode', '--force', '--verbosity', 'quiet'],
                       cwd=root, check=True)
    print(f'Verified {len(targets)} NuGet lockfiles.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--refresh', action='store_true', help='Reevaluate floating versions and rewrite locks')
    restore(ROOT, parser.parse_args().refresh)
