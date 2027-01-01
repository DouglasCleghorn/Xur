"""Exercise the actual launcher with gated upstream installers; no network/accounts."""
import os
import json
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import unittest

LAUNCHER = Path(sys.argv.pop(1)).resolve() if len(sys.argv) > 1 else Path('src/Xur.Domain/t3-launcher.sh').resolve()
NATIVE_LAUNCHER = Path(sys.argv.pop(1)).resolve() if len(sys.argv) > 1 else None
EVIDENCE = Path('.build/evidence/t3-startup').resolve()
EVIDENCE.mkdir(parents=True, exist_ok=True)
FAKE = r'''#!/usr/bin/env python3
import gzip, hashlib, io, json, os, pathlib, platform, shutil, sys, tarfile, time
root=pathlib.Path(os.environ['FIXTURE'])
home=pathlib.Path.home()
def install(tool, version='0.0.1'):
    target=home/'.opencode/bin/opencode' if tool=='opencode' else home/'.local/bin'/tool
    if tool=='t3':
        target=pathlib.Path(os.environ['T3CODE_INSTALL_BIN_DIR'])/'t3'
        actual=pathlib.Path(os.environ['T3CODE_HOME'])/'runtime/versions'/version/'t3'
        actual.parent.mkdir(parents=True,exist_ok=True)
        (actual.parent/'.install-complete').write_text(version)
        shutil.copyfile(root/'fake.py',actual);actual.chmod(0o700)
        target.parent.mkdir(parents=True,exist_ok=True);target.unlink(missing_ok=True);target.symlink_to(actual)
    elif tool=='gh':
        target.parent.mkdir(parents=True,exist_ok=True)
        target.write_text('#!/bin/sh\necho "gh version 0.0.1 (fixture)"\n');target.chmod(0o700)
    else:
        target.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(root/'fake.py',target);target.chmod(0o700)
    if tool=='opencode':
        alias=home/'.local/bin/opencode';alias.parent.mkdir(parents=True,exist_ok=True)
        alias.unlink(missing_ok=True);alias.symlink_to(target)
def gate(tool):
    (root/(tool+'.started')).touch()
    while not (root/(tool+'.release')).exists(): time.sleep(.01)
    if (root/'fail').exists(): sys.exit(22)
tool=pathlib.Path(sys.argv[0]).name
args=sys.argv[1:]
if tool=='fake.py':
    install(args[1],args[2] if len(args)>2 else '0.0.1');sys.exit(0)
if tool=='curl':
    url=next(a for a in args if a.startswith('https://'))
    tool='tools' if 'micro.mamba.pm' in url or '/mamba-org/' in url else 'uv' if 'astral.sh' in url or '/astral-sh/' in url else 'gh' if 'github.com' in url else 't3' if 't3.codes' in url else 'codex' if 'chatgpt.com' in url else 'claude' if 'claude.ai' in url else 'opencode'
    gate(tool)
    output=pathlib.Path(args[args.index('-o')+1])
    if 'raw.githubusercontent.com' in url:
        output.write_text('Fixture upstream license')
    elif tool=='gh':
        # Synthetic release versions, never actual dependency pins.
        version=(root/'gh-version').read_text().strip() if (root/'gh-version').exists() else '0.0.2'
        arch={'x86_64':'amd64','aarch64':'arm64'}[platform.machine()]
        prefix='gh_'+version+'_linux_'+arch
        artifact=prefix+'.tar.gz';sums='gh_'+version+'_checksums.txt'
        data=io.BytesIO()
        with tarfile.open(fileobj=data,mode='w') as archive:
            for name,content in [('bin/gh',('#!/bin/sh\necho "gh version '+version+' (fixture)"\n').encode()),('LICENSE',b'Fixture upstream license')]:
                member=tarfile.TarInfo(prefix+'/'+name);member.size=len(content)
                if name=='bin/gh' and (root/'gh-unsafe').exists():
                    member.type=tarfile.SYMTYPE;member.linkname='/tmp/untrusted';member.size=0
                archive.addfile(member,io.BytesIO(content))
        payload=gzip.compress(data.getvalue(),mtime=0)
        if url.endswith('/latest'):
            output.write_text(json.dumps(dict(tag_name='v'+version,prerelease=False,draft=False,assets=[dict(name=artifact),dict(name=sums)])))
        elif url.endswith('_checksums.txt'):
            digest='0'*64 if (root/'gh-corrupt').exists() else hashlib.sha256(payload).hexdigest()
            output.write_text(digest+'  '+artifact+'\n')
        else:
            (root/'gh-downloaded').touch();output.write_bytes(payload)
    else:
        output.write_text('python3 "$FIXTURE/fake.py" install '+('micromamba' if tool=='tools' else tool)+'\n')
elif tool=='micromamba':
    gate('tools')
    if args[0] in ('create','install'):
        prefix=pathlib.Path(args[args.index('--prefix')+1]);(prefix/'bin').mkdir(parents=True,exist_ok=True)
        (prefix/'conda-meta').mkdir(exist_ok=True);(prefix/'conda-meta/history').touch()
        if prefix.name=='xur-native':
            for name,actual in (('python3',sys.executable),('node',shutil.which('node')),*[(tool,shutil.which(tool)) for tool in ('git','ssh','curl','bash')]):
                if not (prefix/'bin'/name).exists(): (prefix/'bin'/name).symlink_to(actual)
        for command in ('rg','fd','jq','git-lfs','rsync','zip','unzip','sqlite3'):
            shutil.copyfile(root/'fake.py',prefix/'bin'/command);(prefix/'bin'/command).chmod(0o700)
elif tool=='git-lfs' and args==['install','--skip-repo']:
    (root/'lfs-configured').touch()
elif args==['self','update']:
    gate(tool)
elif args==['--version']:
    print(tool+' fixture')
elif tool=='t3' and args[:1]==['update']:
    (root/'update-call').write_text(json.dumps(dict(args=args,home=os.environ['T3CODE_HOME'],
        bin=os.environ['T3CODE_INSTALL_BIN_DIR'],updater=str(pathlib.Path(sys.argv[0]).resolve()))))
    gate(tool)
    if (root/'offer').exists() and not (root/'no-update').exists():
        version=(root/'offer').read_text()
        install(tool,version)
        if (root/'incomplete').exists():
            (pathlib.Path(os.environ['T3CODE_HOME'])/'runtime/versions'/version/'.install-complete').unlink()
        if (root/'bad-download').exists():
            print('secret=fixture',file=sys.stderr);sys.exit(1)
elif args and args[0] in ('update','upgrade'):
    gate(tool)
elif args and args[0]=='__service-preflight':
    executable=pathlib.Path(sys.argv[0]).resolve()
    protocol=int(args[args.index('--launcher-protocol')+1])
    version=executable.parent.name
    if 'xur-launcher' in executable.parts:
        (root/'candidate-db').write_text(args[args.index('--database-path')+1])
        if (root/('wrong-version-'+version)).exists(): version='0.0.99'
    if (root/'preflight-blocked').exists() or (root/('reject-'+version)).exists():
        print(json.dumps(dict(status='blocked',reason='Fixture incompatible database')))
    else:
        print(json.dumps(dict(status='ready',version=version,launcherProtocol=3 if (root/'old-protocol').exists() else protocol)))
elif args and args[0]=='__service-launcher':
    (root/'service-env').write_text(json.dumps({k:os.environ.get(k) for k in ('T3CODE_HOME','T3CODE_HOST','T3CODE_PORT','T3CODE_NO_BROWSER')}))
    (root/'service-cwd').write_text(os.getcwd())
    (root/'launched').write_text(str(pathlib.Path(sys.argv[0]).resolve()))
    while True: time.sleep(.05)
elif args[:2]==['auth','pairing']:
    print('fixture pairing '+str(pathlib.Path(sys.argv[0]).resolve().parent.name))
else: sys.exit(3)
'''


class StartupTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=EVIDENCE)
        self.root = Path(self.temp.name)
        self.home = self.root/'home'
        self.home.mkdir()
        (self.home/'projects').mkdir()
        (self.home/'projects/keep').write_text('saved project')
        (self.root/'bin').mkdir()
        (self.root/'fake.py').write_text(FAKE)
        shutil.copyfile(self.root/'fake.py',self.root/'bin/curl')
        (self.root/'bin/curl').chmod(0o700)
        self.env = dict(os.environ, HOME=str(self.home), FIXTURE=str(self.root),
                        T3CODE_HOME=str(self.home/'.t3'), T3CODE_INSTALL_BIN_DIR=str(self.home/'.local/bin'),
                        PATH=str(self.root/'bin')+os.pathsep+os.environ['PATH'])
        self.processes = []
        self.log = (self.root/'log').open('w')

    def tearDown(self):
        for p in self.processes:
            try: os.killpg(p.pid,signal.SIGKILL)
            except ProcessLookupError: pass
            p.wait(timeout=5)
        self.log.close()
        self.temp.cleanup()

    def install(self, tool, version='0.0.1'):
        subprocess.run([sys.executable,str(self.root/'fake.py'),'install',tool,version],env=self.env,check=True)

    def release(self, *tools):
        for tool in tools: (self.root/(tool+'.release')).touch()

    def wait(self, condition):
        until=time.monotonic()+8
        while not condition() and time.monotonic()<until: time.sleep(.01)
        self.assertTrue(condition(), (self.root/'log').read_text())

    def start(self, launcher=LAUNCHER):
        p=subprocess.Popen(['sh',str(launcher),'start'],env=self.env,stdout=self.log,stderr=self.log,start_new_session=True)
        self.processes.append(p)
        return p

    def stop(self, process):
        os.killpg(process.pid,signal.SIGTERM)
        process.wait(timeout=5)
        (self.root/'launched').unlink()

    def saved_service(self, version='0.0.1', **extra):
        self.install('t3',version)
        state=self.home/'.t3/runtime/service-state.json'
        state.write_text(json.dumps(dict(protocol=4,activeVersion=version,**extra)))
        db=self.home/'.t3/userdata/statev2.sqlite'
        db.parent.mkdir(exist_ok=True);db.write_bytes(b'original database')
        return state

    def launched(self):
        path=self.root/'launched'
        self.wait(lambda:path.exists() and path.stat().st_size>0)
        return Path(path.read_text())

    def test_refresh_updates_only_the_launcher_before_start_and_reuses_it_offline(self):
        state=self.saved_service('0.0.9',update=dict(id='u',status='committed',fromVersion='0.0.8',targetVersion='0.0.9'))
        before=state.read_bytes()
        self.install('t3','0.0.7')  # The standalone CLI can lag behind the selected service.
        cli=(self.home/'.local/bin/t3').resolve()
        (self.root/'offer').write_text('0.0.10')
        process=self.start()
        self.wait(lambda:(self.root/'t3.started').exists())
        self.assertFalse((self.root/'launched').exists())
        call=json.loads((self.root/'update-call').read_text())
        cache=self.home/'.t3/runtime/xur-launcher/stable'
        stage=Path(call['home'])
        self.assertEqual(stage.parent,cache)
        self.assertEqual(call,dict(home=str(stage),bin=str(stage/'bin'),
            updater=str(self.home/'.t3/runtime/versions/0.0.9/t3'),
            args=['update','--channel','stable','--base-dir',str(stage)]))
        self.release('t3')
        fresh=cache/'verified/0.0.10/t3'
        self.assertEqual(self.launched(),fresh)
        self.assertFalse(stage.exists())
        db=self.home/'.t3/userdata/statev2.sqlite'
        self.assertEqual((self.root/'candidate-db').read_text(),str(db))
        self.assertEqual(json.loads((self.root/'service-env').read_text())['T3CODE_HOME'],str(self.home/'.t3'))
        self.stop(process)
        (self.root/'fail').touch()
        process=self.start()
        self.assertEqual(self.launched(),fresh)
        self.assertEqual(state.read_bytes(),before)
        self.assertEqual(db.read_bytes(),b'original database')
        self.assertEqual((self.home/'.local/bin/t3').resolve(),cli)
        (self.root/'update-call').unlink()
        pair=subprocess.run(['sh',str(LAUNCHER),'auth','pairing','create'],env=self.env,
                            capture_output=True,text=True,check=True,timeout=5)
        self.assertIn('fixture pairing 0.0.9',pair.stdout)
        self.assertFalse((self.root/'update-call').exists())
        self.stop(process)
        # Once a native server update catches up, its own launcher takes over.
        self.saved_service('0.0.10')
        self.start()
        self.assertEqual(self.launched(),self.home/'.t3/runtime/versions/0.0.10/t3')

    def test_rejected_refresh_preserves_last_verified_launcher_and_service(self):
        state=self.saved_service()
        before=state.read_bytes()
        self.release('t3')
        (self.root/'offer').write_text('0.0.2')
        process=self.start()
        good=self.launched()
        self.assertEqual(good.parent.name,'0.0.2')
        self.stop(process)
        (self.root/'offer').write_text('0.0.3')
        for failure in ('bad-download','no-update','fail','incomplete','wrong-version-0.0.3','reject-0.0.3'):
            with self.subTest(failure=failure):
                (self.root/failure).touch()
                process=self.start()
                self.assertEqual(self.launched(),good)
                self.assertEqual(state.read_bytes(),before)
                self.stop(process)
                (self.root/failure).unlink()
        self.assertNotIn('secret=fixture',(self.root/'log').read_text())
        (good.parent/'.install-complete').unlink()
        (self.root/'fail').touch()
        process=self.start()
        self.assertEqual(self.launched(),self.home/'.t3/runtime/versions/0.0.1/t3')
        self.stop(process)
        (self.root/'fail').unlink()
        self.start()
        self.assertEqual(self.launched().parent.name,'0.0.3')
        self.assertFalse(good.exists())

    def test_launcher_timeout_falls_back_to_server(self):
        self.saved_service()
        # Shorten only the launcher's update deadline. The fake update stalls.
        wrapper=self.root/'bin/timeout'
        wrapper.write_text('''#!/bin/sh
if [ "$1 $2 ${4:-}" = "--kill-after=5s 45s update" ]; then
    shift 2
    exec "$REAL_TIMEOUT" --kill-after=1s 1s "$@"
fi
exec "$REAL_TIMEOUT" "$@"
''')
        wrapper.chmod(0o700)
        self.env['REAL_TIMEOUT']=shutil.which('timeout')
        self.start()
        self.assertEqual(self.launched(),self.home/'.t3/runtime/versions/0.0.1/t3')
        self.assertIn('T3 launcher update failed (timed out)',(self.root/'log').read_text())

    def test_nightly_uses_its_own_channel_and_never_downgrades(self):
        version='0.0.2-nightly.20260101.9'
        self.saved_service(version);self.release('t3')
        for offer in ('0.0.3','0.0.2-nightly.20260101.8','0.0.2-nightly.20260101.10'):
            (self.root/'offer').write_text(offer)
            process=self.start()
            self.assertEqual(self.launched().parent.name,offer if offer.endswith('.10') else version)
            self.assertIn('nightly',json.loads((self.root/'update-call').read_text())['args'])
            self.stop(process)

    def test_skip_refresh_during_recovery_and_on_legacy_or_preview_servers(self):
        for status in ('pending','rolled-back','failed','unknown','legacy','preview'):
            with self.subTest(status=status):
                version='0.0.1-preview.1' if status=='preview' else '0.0.1'
                extra={} if status in ('legacy','preview') else dict(update=dict(
                    id='u',status=status,fromVersion=version,targetVersion='0.0.2'))
                state=self.saved_service(version,**extra)
                before=state.read_bytes()
                if status=='legacy': (self.root/'old-protocol').touch()
                process=self.start()
                self.assertEqual(self.launched(),self.home/'.t3/runtime/versions'/version/'t3')
                self.assertFalse((self.root/'update-call').exists())
                self.assertEqual(state.read_bytes(),before)
                self.stop(process)
                (self.root/'old-protocol').unlink(missing_ok=True)

    def test_installed_server_uses_service_while_harness_updates_are_blocked(self):
        for tool in ('t3','claude','opencode'): self.install(tool)
        self.start()
        self.wait(lambda:(self.root/'launched').exists())
        self.wait(lambda:all((self.root/(t+'.started')).exists() for t in ('codex','claude','opencode','gh','uv','tools')))
        self.assertIn('/0.0.1/t3',(self.root/'launched').read_text())
        self.assertFalse((self.home/'.local/bin/codex').exists())
        self.release('t3','codex','claude','opencode','gh','uv','tools')
        self.assertFalse((self.root/'t3.started').exists(), 'No competing native updater while the service runs')
        self.wait(lambda:(self.home/'.local/bin/codex').exists())
        self.wait(lambda:(self.home/'.local/bin/gh').exists())
        self.wait(lambda:all((self.home/'.local/share/xur-tools/bin'/t).exists() for t in ('rg','fd','jq','git-lfs','rsync','zip','unzip','sqlite3')))
        self.wait(lambda:(self.home/'.local/bin/uv').exists())
        self.assertEqual((self.home/'projects/keep').read_text(),'saved project')
        # T3 can upgrade a protocol-3 installation to 4 while the CLI still points at the old version.
        state=self.home/'.t3/runtime/service-state.json'
        self.assertEqual(json.loads(state.read_text())['protocol'],3)
        subprocess.run([sys.executable,str(self.root/'fake.py'),'install','t3','0.0.2'],env=self.env,check=True)
        self.install('t3')
        state.write_text(json.dumps(dict(protocol=4,activeVersion='0.0.2',update=dict(
            id='test-update',fromVersion='0.0.1',targetVersion='0.0.2',status='committed'))))
        before=state.read_bytes()
        os.killpg(self.processes[0].pid,signal.SIGTERM);self.processes[0].wait(timeout=5)
        # Replacement containers use upstream's selection, even offline.
        (self.root/'fail').touch()
        replacement=self.root/'replacement';shutil.copyfile(LAUNCHER,replacement)
        (self.root/'launched').unlink()
        p=subprocess.Popen(['sh',str(replacement),'start'],env=self.env,stdout=self.log,stderr=self.log,start_new_session=True)
        self.processes.append(p)
        self.wait(lambda:(self.root/'launched').exists())
        self.assertIn('/0.0.2/t3',(self.root/'launched').read_text())
        self.assertEqual(state.read_bytes(),before)
        pairing=subprocess.run(['sh',str(replacement),'auth','pairing','create'],env=self.env,capture_output=True,text=True,timeout=5)
        self.assertEqual(pairing.returncode,0,pairing.stderr)
        self.assertIn('fixture pairing 0.0.2',pairing.stdout)

    def test_first_install_waits_only_for_t3(self):
        self.start()
        self.wait(lambda:all((self.root/(t+'.started')).exists() for t in ('t3','codex','claude','opencode','gh','uv','tools')))
        self.assertFalse((self.root/'launched').exists())
        self.release('t3')
        self.wait(lambda:(self.root/'launched').exists())
        self.assertFalse((self.home/'.local/bin/codex').exists())
        self.release('codex','claude','opencode','gh','uv','tools')
        self.wait(lambda:all((self.home/'.local/bin'/t).exists() for t in ('codex','claude','opencode','gh')))

    def test_failed_updates_do_not_stop_installed_server(self):
        for tool in ('t3','codex','claude','opencode','gh','uv'): self.install(tool)
        self.install('micromamba')
        prefix=self.home/'.local/share/xur-tools/bin';prefix.mkdir(parents=True)
        shutil.copyfile(self.root/'fake.py',prefix/'rg');(prefix/'rg').chmod(0o700)
        (self.root/'fail').touch();self.release('t3','codex','claude','opencode','gh','uv','tools')
        p=self.start()
        self.wait(lambda:all(t+' update failed' in (self.root/'log').read_text() for t in ('codex','claude','opencode','gh','uv','tools')))
        self.assertIsNone(p.poll())
        self.assertIn('/0.0.1/t3',(self.root/'launched').read_text())

    def test_failed_first_t3_install_is_retryable(self):
        (self.root/'fail').touch();self.release('t3','codex','claude','opencode','gh','uv','tools')
        p=self.start();self.assertNotEqual(p.wait(timeout=8),0)
        self.assertFalse((self.root/'launched').exists())
        (self.root/'fail').unlink()
        self.start();self.wait(lambda:(self.root/'launched').exists())

    def test_pairing_does_not_update(self):
        self.install('t3')
        result=subprocess.run(['sh',str(LAUNCHER),'auth','pairing','create'],env=self.env,capture_output=True,text=True,timeout=5)
        self.assertEqual(result.returncode,0,result.stderr)
        self.assertIn('fixture pairing',result.stdout)
        self.assertEqual(list(self.root.glob('*.started')),[])

    def test_start_options_preserve_listener_data_and_project(self):
        self.install('t3')
        p=subprocess.Popen(['sh',str(LAUNCHER),'start','--host','0.0.0.0','--port','3773',
                            '--base-dir',str(self.home/'.t3'),'--no-browser',str(self.home/'projects')],
                           env=self.env,stdout=self.log,stderr=self.log,start_new_session=True)
        self.processes.append(p)
        self.wait(lambda:(self.root/'launched').exists())
        env=json.loads((self.root/'service-env').read_text())
        self.assertEqual(env,dict(T3CODE_HOME=str(self.home/'.t3'),T3CODE_HOST='0.0.0.0',
                                  T3CODE_PORT='3773',T3CODE_NO_BROWSER='true'))
        self.assertEqual((self.root/'service-cwd').read_text(),str(self.home/'projects'))

    def test_pending_recovery_state_is_preserved_for_upstream(self):
        self.install('t3')
        state=self.home/'.t3/runtime/service-state.json'
        state.write_text(json.dumps(dict(protocol=3,activeVersion='0.0.1',update=dict(
            id='pending',fromVersion='0.0.1',targetVersion='0.0.2',status='pending',dbPath='/fixture/db'))))
        before=state.read_bytes()
        (self.root/'preflight-blocked').touch()
        self.start();self.wait(lambda:(self.root/'launched').exists())
        self.assertEqual(state.read_bytes(),before, 'Only upstream may recover a pending trial')

    def test_invalid_state_and_missing_runtime_fail_without_reset(self):
        self.install('t3')
        state=self.home/'.t3/runtime/service-state.json'
        for value in ('broken', '[]', '{"protocol":2,"activeVersion":"0.0.1"}',
                      '{"protocol":5,"activeVersion":"0.0.1"}', '{"protocol":"4","activeVersion":"0.0.1"}',
                      '{"protocol":4,"activeVersion":"../../outside"}',
                      '{"protocol":3,"activeVersion":"../../outside"}',
                      '{"protocol":3,"activeVersion":"0.0.9"}'):
            with self.subTest(value=value):
                state.write_text(value)
                p=self.start();self.assertNotEqual(p.wait(timeout=8),0)
                self.assertEqual(state.read_text(),value)
                self.assertFalse((self.root/'launched').exists())
                self.assertFalse((self.root/'t3.started').exists())

    def test_preflight_failure_never_creates_service_state(self):
        self.install('t3');(self.root/'preflight-blocked').touch()
        p=self.start();self.assertNotEqual(p.wait(timeout=8),0)
        self.assertFalse((self.home/'.t3/runtime/service-state.json').exists())
        self.assertFalse((self.root/'launched').exists())
        self.assertIn('Fixture incompatible database',(self.root/'log').read_text())

    @unittest.skipUnless(NATIVE_LAUNCHER, 'Requires the expanded native launcher')
    def test_container_native_container_preserves_pairing_home_and_runtime(self):
        self.install('t3');self.install('micromamba');self.release('tools','t3')
        (self.root/'offer').write_text('0.0.2')
        secret=self.home/'.t3/pairing-fixture'
        secret.write_bytes(b'fixture saved environment credential')
        native=self.env | {'XUR_T3_DOCKER':'0'}
        prepared=subprocess.run(['sh',str(NATIVE_LAUNCHER),'xur-native-prepare'],env=native,
                                capture_output=True,text=True,timeout=8)
        self.assertEqual(prepared.returncode,0,prepared.stderr)
        self.assertFalse((self.root/'launched').exists(),'Preflight must not open the T3 database or listener')
        versions=[]
        for launcher in (LAUNCHER,NATIVE_LAUNCHER,LAUNCHER):
            (self.root/'launched').unlink(missing_ok=True)
            process=subprocess.Popen(['sh',str(launcher),'start','--host','0.0.0.0','--port','3773',
                                      '--base-dir',str(self.home/'.t3'),'--no-browser',str(self.home/'projects')],
                                     env=native,stdout=self.log,stderr=self.log,start_new_session=True)
            self.processes.append(process)
            versions.append(self.launched())
            self.assertEqual(secret.read_bytes(),b'fixture saved environment credential')
            self.assertEqual((self.home/'projects/keep').read_text(),'saved project')
            env=json.loads((self.root/'service-env').read_text())
            self.assertEqual(env['T3CODE_HOME'],str(self.home/'.t3'))
            self.assertEqual(env['T3CODE_PORT'],'3773')
            pairing=subprocess.run(['sh',str(launcher),'auth','pairing','create'],env=native,
                                   capture_output=True,text=True,timeout=5)
            self.assertEqual(pairing.returncode,0,pairing.stderr)
            self.assertIn('fixture pairing 0.0.1',pairing.stdout)
            os.killpg(process.pid,signal.SIGTERM);process.wait(timeout=5)
        runtime=self.home/'.t3/runtime'
        refreshed=runtime/'xur-launcher/stable/verified/0.0.2/t3'
        self.assertEqual(versions,[runtime/'versions/0.0.1/t3',refreshed,refreshed])
        self.assertEqual(json.loads((runtime/'service-state.json').read_text())['activeVersion'],'0.0.1')

    def update_gh(self):
        self.release('gh')
        return subprocess.run(['sh',str(LAUNCHER),'xur-install-harness','gh'],env=self.env,capture_output=True,text=True,timeout=8)

    def test_gh_updates_latest_and_keeps_credentials_and_license(self):
        config=self.home/'.config/gh/hosts.yml';config.parent.mkdir(parents=True)
        config.write_text('fixture saved credentials')
        first=self.update_gh();self.assertEqual(first.returncode,0,first.stderr)
        self.assertIn('gh version 0.0.2',first.stdout)
        self.assertEqual((self.home/'.local/share/gh/LICENSE').read_text(),'Fixture upstream license')
        (self.root/'gh-downloaded').unlink()
        second=self.update_gh();self.assertEqual(second.returncode,0,second.stderr)
        self.assertFalse((self.root/'gh-downloaded').exists(),'Current binaries need no archive download')
        (self.root/'gh-version').write_text('0.0.3')
        updated=self.update_gh();self.assertEqual(updated.returncode,0,updated.stderr)
        self.assertIn('gh version 0.0.3',updated.stdout)
        self.assertEqual(config.read_text(),'fixture saved credentials')

    def test_gh_rejects_bad_checksum_and_archive_links_without_replacing_saved_binary(self):
        for failure in ('gh-corrupt','gh-unsafe'):
            with self.subTest(failure=failure):
                self.install('gh');old=(self.home/'.local/bin/gh').read_bytes()
                (self.root/failure).touch()
                result=self.update_gh()
                self.assertIn('gh update failed',result.stderr)
                self.assertEqual((self.home/'.local/bin/gh').read_bytes(),old)
                self.assertIn('gh version 0.0.1',result.stdout)
                (self.root/failure).unlink()


if __name__=='__main__': unittest.main()
