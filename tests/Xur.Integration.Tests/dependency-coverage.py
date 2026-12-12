#!/usr/bin/env python3
"""Exercise missing coverage and manifest/artifact drift without network writes."""
import importlib.util
import json
import pathlib
import sys
import tempfile
import yaml

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'eng'))
spec = importlib.util.spec_from_file_location('coverage', ROOT / 'eng/check-dependency-coverage.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
config = yaml.safe_load((ROOT / '.github/dependabot.yml').read_text())
assert not module.check(ROOT, config)
for ecosystem in ('nuget', 'docker', 'npm', 'pip', 'dotnet-sdk', 'github-actions'):
    missing = config | {'updates': [e for e in config['updates'] if e['package-ecosystem'] != ecosystem]}
    assert any(f'missing {ecosystem}' in e for e in module.check(ROOT, missing)), ecosystem
for ignore in ([],
               [{'dependency-name': 'localhost/*', 'versions': ['1.0.0']}],
               [{'dependency-name': 'localhost/*', 'update-types': ['version-update:semver-major']}],
               [{'dependency-name': 'localhost/unrelated'}]):
    incomplete = config | {'updates': [e | {'ignore': ignore} if e['package-ecosystem'] == 'docker' else e
                                      for e in config['updates']]}
    errors = module.check(ROOT, incomplete)
    assert any('local image localhost/xur/vllm-rocm-gfx1103' in e for e in errors), ignore
    assert any('local image localhost/xur/vllm-omni-xpu' in e for e in errors), ignore
with tempfile.TemporaryDirectory(dir=ROOT / '.build') as temporary:
    root = pathlib.Path(temporary)
    def write(name, text):
        path = root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text)
    write('docs/development/dependencies.md', 'Manual checks')
    write('global.json', json.dumps({'sdk': {'version': '11.0.100', 'rollForward': 'latestFeature', 'allowPrerelease': False}}))
    for image in ('sdk', 'runtime-deps'):
        write('containers/robot/Containerfile', f'FROM mcr.microsoft.com/dotnet/{image}:10.0-resolute AS build\n')
        assert any('image channel must match global.json' in e for e in module.check(root, config))
        write('containers/robot/Containerfile', f'FROM mcr.microsoft.com/dotnet/{image}:11.0-resolute AS build\n')
        assert not any('image channel must match global.json' in e for e in module.check(root, config))
    def sdk_step(inputs):
        write('.github/workflows/checks.yml', yaml.safe_dump({'jobs': {'build': {'steps': [
            {'uses': 'actions/setup-dotnet@v6', 'with': inputs}
        ]}}}))
        return any('setup-dotnet must use global.json' in e for e in module.check(root, config))
    assert sdk_step({'dotnet-version': '11.0.x'})
    assert sdk_step({'global-json-file': 'global.json', 'dotnet-version': '11.0.x'})
    assert not sdk_step({'global-json-file': 'global.json'})
    write('Directory.Build.props', '<Project><TargetFramework>net10.0</TargetFramework></Project>')
    errors = module.check(root, config)
    assert any('target framework must match global.json' in e for e in errors)
    write('eng/new-project/package.json', '{"dependencies":{"example":"1.0.0"}}')
    write('eng/new-project/package-lock.json', '{"packages":{"":{"dependencies":{"example":"2.0.0"}}}}')
    write('eng/new-lock.json', '{}')
    write('src/New.Web/libman.json', '{"version":"1.0","libraries":[]}')
    write('src/New.Core/New.Core.csproj', '<Project><ItemGroup><ProjectReference Include="../Other.csproj"/></ItemGroup></Project>')
    write('src/New.Core/packages.lock.json', '{}')
    write('catalog/engines/Containerfile', 'FROM mirror.gcr.io/vllm/vllm-openai:v0.29.0 AS vllm\nFROM mirror.gcr.io/vllm/vllm-omni:v0.28.0 AS omni\n')
    errors = module.check(root, config)
    assert any('new-project' in e and 'missing npm' in e for e in errors)
    assert any('New.Core.csproj' in e and 'missing nuget' in e for e in errors)
    assert any('npm lock does not match' in e for e in errors)
    assert any('new-lock.json' in e for e in errors)
    assert any('libman.json' in e and 'manual LibMan' in e for e in errors)
    assert len([e for e in errors if 'mirrored latest channel' in e]) == 4
    write('eng/local/Containerfile', 'FROM localhost/xur/tagged:1.0.0 AS tagged\n'
          'FROM localhost/xur/pinned@sha256:' + 'a' * 64 + ' AS pinned\n')
    assert not any('eng/local/Containerfile' in e for e in module.check(root, config))
    local_entry = {'package-ecosystem': 'docker', 'directory': '/eng/local'}
    scanned = config | {'updates': [*config['updates'], local_entry]}
    errors = module.check(root, scanned)
    assert len([e for e in errors if 'eng/local/Containerfile: local image' in e]) == 2
    ignored = config | {'updates': [*config['updates'], local_entry | {'ignore': [{'dependency-name': 'localhost/*'}]}]}
    assert not any('eng/local/Containerfile' in e for e in module.check(root, ignored))

print('Dependency coverage and SDK channel checks passed.')
