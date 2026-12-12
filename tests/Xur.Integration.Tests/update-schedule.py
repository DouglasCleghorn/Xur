#!/usr/bin/env python3
"""Exercise the shared scheduler and verify both installed compatibility paths."""
import json, os, pathlib, shutil, subprocess, tempfile

repo = pathlib.Path(__file__).resolve().parents[2]
sdk = os.environ.get('XUR_DOTNET') or shutil.which('dotnet') or str(pathlib.Path.home()/'.local/share/xur-build/dotnet/dotnet')
subprocess.run([sdk, 'run', '--project', 'tests/Xur.Util.Tests', '-c', 'Release', '--', '--update-schedule'],cwd=repo,check=True)
evidence = repo/'.build/evidence/update-schedule'
evidence.mkdir(parents=True, exist_ok=True)
with tempfile.TemporaryDirectory(dir=evidence) as temp:
    host = pathlib.Path(temp)
    utility = host/'xurutil'
    utility.write_text('#!/usr/bin/python3\nimport json,sys\nprint(json.dumps(sys.argv[1:]))\n')
    utility.chmod(0o755)
    for launcher, interpreter in [('os-update', 'bash'), ('update-schedule', 'python3')]:
        wrapper = host/launcher
        shutil.copyfile(repo/'os/bootc'/launcher, wrapper)
        for action in ('check','stage','rollback','power-status','auto','status','schedule','skip','initialize','notify','enable','disable'):
            payload = json.dumps(dict(schedule=dict(time='03:00',days=[6],warningMinutes=15)))
            args = [action, payload] if action in ('schedule','skip','enable','disable') else [action,'123','1001'] if action=='notify' else [action]
            assert json.loads(subprocess.check_output([interpreter,str(wrapper),*args],text=True)) == ['os-update',*args]
print('Both compatibility launchers preserve the native scheduler command and its exact arguments.')
