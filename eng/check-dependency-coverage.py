#!/usr/bin/env python3
"""Reject supported manifests missing from Dependabot and stale copied versions."""
import fnmatch
import json
import pathlib
import re
import sys
import xml.etree.ElementTree as ET
import yaml
from source_files import source_files

ROOT = pathlib.Path(__file__).resolve().parents[1]


def check(root, config):
    errors = []
    updates = config.get('updates', [])
    sdk_file = root / 'global.json'
    channel = None
    if sdk_file.exists():
        sdk = json.loads(sdk_file.read_text())['sdk']
        channel = sdk['version'].rsplit('.', 1)[0]
        if sdk.get('rollForward') != 'latestFeature' or sdk.get('allowPrerelease') is not False:
            errors.append('global.json must follow the latest stable SDK in the selected channel')
        for project in ('Directory.Build.props', 'tools/Xur.Mcp/Xur.Mcp.csproj'):
            if (root / project).exists() and ET.parse(root / project).findtext('.//TargetFramework') != 'net' + channel:
                errors.append(f'{project}: target framework must match global.json')
    def matching_updates(ecosystem, directory):
        return [entry for entry in updates if entry['package-ecosystem'] == ecosystem and
                any(fnmatch.fnmatchcase(directory, pattern.rstrip('/') or '/')
                    for pattern in entry.get('directories', [entry.get('directory', '')]))]
    def require(ecosystem, path):
        directory = '/' + str(path.parent.relative_to(root)) if path.parent != root else '/'
        if not matching_updates(ecosystem, directory):
            errors.append(f'{path.relative_to(root)}: missing {ecosystem} Dependabot directory {directory}')
    for path in source_files(root):
        if path.suffix == '.csproj' and (path.with_name('packages.lock.json').exists() or
                                        ET.parse(path).findall('.//PackageReference')):
            require('nuget', path)
        elif path.name == 'package.json':
            require('npm', path)
            lock = path.with_name('package-lock.json')
            if not lock.exists():
                errors.append(f'{path.relative_to(root)}: missing package-lock.json')
            else:
                manifest = json.loads(path.read_text())
                installed = json.loads(lock.read_text())['packages']['']
                for field in ('dependencies', 'devDependencies'):
                    if manifest.get(field, {}) != installed.get(field, {}):
                        errors.append(f'{path.relative_to(root)}: npm lock does not match {field}')
        elif path.name == 'libman.json':
            if str(path.relative_to(root)) not in (root / 'docs/development/dependencies.md').read_text():
                errors.append(f'{path.relative_to(root)}: document manual LibMan dependency checks in docs/development/dependencies.md')
        elif path.name in ('requirements.txt', 'requirements.in', 'pyproject.toml', 'Pipfile'):
            require('pip', path)
        elif re.search(r'dockerfile|containerfile', path.name, re.I):
            images = re.findall(r'^FROM (\S+)', path.read_text(), re.M)
            for image in images:
                if channel and image.startswith(('mcr.microsoft.com/dotnet/sdk:', 'mcr.microsoft.com/dotnet/runtime-deps:')):
                    if image.split(':')[1].split('-')[0] != channel:
                        errors.append(f'{path.relative_to(root)}: .NET image channel must match global.json')
            if any('/' in image and not image.startswith('localhost/') for image in images):
                require('docker', path)
            directory = '/' + str(path.parent.relative_to(root)) if path.parent != root else '/'
            for entry in matching_updates('docker', directory):
                for image in images:
                    if not image.startswith('localhost/'):
                        continue
                    dependency = image.split('@', 1)[0].split(':', 1)[0]
                    if not any(fnmatch.fnmatchcase(dependency, rule.get('dependency-name', '')) and
                               not rule.get('versions') and not rule.get('update-types')
                               for rule in entry.get('ignore', [])):
                        errors.append(f'{path.relative_to(root)}: local image {dependency} needs an unconditional Docker Dependabot ignore')
        elif path.parent.name == 'workflows' and path.suffix in ('.yml', '.yaml'):
            require('github-actions', root / 'workflow.yml')
            workflow = yaml.safe_load(path.read_text())
            for job in workflow.get('jobs', {}).values():
                for step in job.get('steps', []):
                    if step.get('uses', '').startswith('actions/setup-dotnet@'):
                        inputs = step.get('with', {})
                        if inputs.get('global-json-file') != 'global.json' or 'dotnet-version' in inputs:
                            errors.append(f'{path.name}: setup-dotnet must use global.json as its only SDK selector')
    if (root / 'global.json').exists():
        require('dotnet-sdk', root / 'global.json')
    manual = (root / 'docs/development/dependencies.md').read_text()
    for path in source_files(root):
        if (path.name.endswith('lock.json') and path.name not in ('packages.lock.json', 'package-lock.json')) or path.name == 'font-source.json':
            if str(path.relative_to(root)) not in manual:
                errors.append(f'{path.relative_to(root)}: document custom dependency checks in docs/development/dependencies.md')
    engines = root / 'catalog/engines/Containerfile'
    if engines.exists():
        for image, alias in (('vllm-openai', 'vllm'), ('vllm-openai-rocm', 'vllm-rocm'), ('vllm-openai-xpu', 'vllm-xpu'), ('vllm-omni', 'omni')):
            if not re.search(r'^FROM mirror\.gcr\.io/vllm/' + image + r':latest AS ' + alias + r'$', engines.read_text(), re.M):
                errors.append(f'{engines.relative_to(root)}: {image} must use the mirrored latest channel')
    return errors


if __name__ == '__main__':
    errors = check(ROOT, yaml.safe_load((ROOT / '.github/dependabot.yml').read_text()))
    if errors:
        print('\n'.join(errors), file=sys.stderr)
        raise SystemExit(1)
    print('Supported dependency manifests are covered by Dependabot; copied versions agree.')
