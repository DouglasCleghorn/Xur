#!/usr/bin/env python3
"""Exercise NuGet's locked restore and audit policy with isolated advisory data."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading

repo = Path(__file__).resolve().parents[2]
sdk = os.environ.get('XUR_DOTNET', 'dotnet')
(repo/'.build').mkdir(exist_ok=True)


class Advisories(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        response = json.dumps(pages[self.path]).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(response)))
        self.end_headers()
        self.wfile.write(response)


with tempfile.TemporaryDirectory(dir=repo/'.build') as work, ThreadingHTTPServer(('127.0.0.1', 0), Advisories) as server:
    root = Path(work)
    project = repo/'src/Xur.IO'
    for file in ['Xur.IO.csproj', 'packages.lock.json']:
        shutil.copyfile(project/file, root/file)
    lock = root/'packages.lock.json'
    original = lock.read_bytes()
    graph = json.loads(original)
    packages = next(iter(graph['dependencies'].values()))
    transitive = next(name for name, entry in packages.items() if entry['type'] == 'Transitive')
    url = f'http://127.0.0.1:{server.server_port}'
    pages = {
        '/index.json': {'version': '3.0.0', 'resources': [
            {'@id': url+'/index', '@type': 'VulnerabilityInfo/6.7.0'}]},
        '/index': [{'@name': 'fixture', '@id': url+'/data', '@updated': '2026-01-01T00:00:00Z'}],
        '/data': {},
    }
    (root/'NuGet.Config').write_text(f'''<configuration><auditSources><clear/>
      <add key="fixture" value="{url}/index.json" allowInsecureConnections="true" />
    </auditSources></configuration>''')
    threading.Thread(target=server.serve_forever, daemon=True).start()

    def restore(*options, error=None):
        # NuGet caches advisory data independently of ordinary package requests.
        cache = tempfile.mkdtemp(dir=root)
        result = subprocess.run([sdk, 'restore', '--force', '--disable-build-servers', *options],
                                cwd=root, env=dict(os.environ, GITHUB_ACTIONS='true', NUGET_HTTP_CACHE_PATH=cache),
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=90)
        if error:
            assert result.returncode and 'error '+error in result.stdout, result.stdout
        else:
            assert not result.returncode, result.stdout

    try:
        restore()
        packages.pop(next(name for name, entry in packages.items() if entry['type'] == 'Direct'))
        lock.write_text(json.dumps(graph))
        restore(error='NU1004')
        restore('--force-evaluate', '-p:RestoreLockedMode=false')
        assert lock.read_bytes() == original
        for severity in (1, 2, 3):
            pages['/data'] = {transitive.lower(): [
                {'url': 'https://example.invalid/advisory', 'severity': severity, 'versions': '[0.0.0,)'}]}
            restore(error='NU190'+str(severity+1) if severity >= 2 else None)
        assert lock.read_bytes() == original
    finally:
        server.shutdown()
print('Locked restore rejected stale inputs. Refresh restored the original lock. High and critical transitive findings failed CI.')
