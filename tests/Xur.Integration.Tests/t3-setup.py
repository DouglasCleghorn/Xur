"""No real accounts: exercise the constrained container helper with isolated CLIs."""
import importlib.util
import io
import json
from email.message import Message
import os
from pathlib import Path
import select
import subprocess
import sys
import tempfile
import time
import unittest
import urllib.error
import urllib.parse
from unittest.mock import patch

SOURCE = Path("src/Xur.Agent/t3-setup.py").resolve()
sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("t3_setup", SOURCE)
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
ROOT = Path(".build/evidence/t3-helper").resolve()
ROOT.mkdir(parents=True, exist_ok=True)


def stream(events):
    response = io.BytesIO(b''.join(b'data: ' + json.dumps(e).encode() + b'\n\n' for e in events))
    response.headers = Message()
    response.headers['Content-Type'] = 'text/event-stream'
    return response


class SetupTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT)
        self.home = Path(self.temp.name)
        self.bin = self.home / ".local/bin"
        self.bin.mkdir(parents=True)
        self.settings = self.home / ".t3/userdata/settings.json"
        self.path_patch = patch.object(helper, "paths", return_value=(self.home, self.bin, self.settings))
        self.path_patch.start()

    def tearDown(self):
        self.path_patch.stop()
        self.temp.cleanup()

    def test_local_status_batch_isolates_failures_and_excludes_github(self):
        def account(name):
            if name == "claude":
                raise RuntimeError("private CLI output")
            return "Installed", "Installed"
        payload = json.dumps(dict(action="statuses", providers=["opencode", "claude", "codex"])).encode()
        with patch.object(helper, "account", account), patch.object(sys, "stdin", io.TextIOWrapper(io.BytesIO(payload))), patch.object(sys, "stdout", io.StringIO()) as output:
            helper.main()
        states = json.loads(output.getvalue())
        self.assertEqual([s["state"] for s in states], ["Installed", "Failed", "Installed"])
        self.assertNotIn("private CLI output", output.getvalue())
        with self.assertRaises(helper.SetupError):
            helper.local_status("gh")

    def test_opencode_sync_replaces_only_managed_models_and_preserves_subscriptions(self):
        (self.bin / "opencode").touch()
        directory = self.home / ".config/xur-t3/xur_opencode"
        script = self.home / ".local/share/xur-mcp/server"
        script.parent.mkdir(parents=True)
        script.touch()
        legacy = "xur_" + "b" * 24
        original = {"codex": {"driver": "codex", "config": {"setupMode": "managed"}},
                    "personal": {"driver": "opencode", "config": {"customModels": ["keep"]}}}
        old = dict(driver="opencode", enabled=True, environment=[
            dict(name="OPENCODE_CONFIG_DIR", value=str(directory.parent / legacy))])
        helper.atomic(self.settings, json.dumps({"providerInstances": {**original, legacy: old}, "unrelated": "keep"}))
        first = dict(id="xur_" + "a" * 24, name="DeepSeek", contextTokens=16384)
        second = dict(id="xur_" + "d" * 24, name="Remote {file:private}", contextTokens=0)
        token = "xur_" + "a" * 32 + "_" + "b" * 64
        catalog = dict(baseUrl="https://xur.test/api/v1", certificate="fixture-cert",
                       keyId="a" * 32, apiKey=None, models=[first, second], legacyIds=[legacy])
        self.assertEqual(helper.sync_opencode(catalog)[0], "MissingKey")
        self.assertEqual(helper.sync_opencode(dict(catalog, apiKey=token))[0], "Succeeded")
        data = json.loads(self.settings.read_text())
        for identifier in original:
            self.assertEqual(data["providerInstances"][identifier], original[identifier])
        self.assertFalse(data["providerInstances"][legacy]["enabled"])
        self.assertEqual(data["unrelated"], "keep")
        entry = data["providerInstances"]["xur_opencode"]
        self.assertEqual([m["slug"] for m in entry["config"]["customModels"]], ["xur/" + first["id"], "xur/" + second["id"]])
        self.assertIn(dict(name="OPENCODE_CONFIG_DIR", value=str(directory)), entry["environment"])
        native = directory / "opencode.json"
        config = json.loads(native.read_text())
        self.assertEqual(config["policies"], [dict(action="provider.use", resource="*", effect="deny"),
                                              dict(action="provider.use", resource="xur", effect="allow")])
        self.assertEqual(list(config["providers"]), ["xur"])
        self.assertEqual(config["mcp"]["xur"]["command"], [str(script)])
        roots = helper.ssl.get_default_verify_paths().cafile
        if roots:
            self.assertIn(Path(roots).read_text(), (directory / "ca-bundle.crt").read_text())
        self.assertIn(catalog["certificate"], (directory / "ca-bundle.crt").read_text())
        self.assertEqual(config["providers"]["xur"]["models"][first["id"]]["limit"]["context"], 16384)
        self.assertNotIn("limit", config["providers"]["xur"]["models"][second["id"]])
        self.assertNotIn("{file:private}", native.read_text())
        self.assertNotIn(token, self.settings.read_text() + native.read_text())
        self.assertEqual((directory / "api-key").stat().st_mode & 0o777, 0o600)
        self.assertEqual(self.settings.stat().st_mode & 0o777, 0o600)
        with patch.object(helper, "atomic", side_effect=AssertionError("Unchanged settings were rewritten")):
            self.assertEqual(helper.sync_opencode(catalog)[0], "Succeeded")
        self.assertEqual(helper.sync_opencode(dict(catalog, models=[dict(first, contextTokens=8192)]))[0], "Succeeded")
        updated = json.loads(self.settings.read_text())["providerInstances"]["xur_opencode"]
        self.assertNotEqual(updated["environment"], entry["environment"])
        self.assertEqual(list(json.loads(native.read_text())["providers"]["xur"]["models"]), [first["id"]])
        self.assertEqual(len(updated["config"]["customModels"]), 1)
        self.assertEqual(helper.sync_opencode(dict(catalog, models=[]))[0], "Succeeded")
        empty = json.loads(self.settings.read_text())["providerInstances"]["xur_opencode"]
        self.assertFalse(empty["enabled"])
        self.assertEqual(empty["config"]["customModels"], [])
        self.assertEqual(json.loads(native.read_text())["providers"], {})
        self.assertEqual(json.loads(native.read_text())["policies"], [dict(action="provider.use", resource="*", effect="deny")])
        (directory / "api-key").unlink()
        self.assertEqual(helper.sync_opencode(catalog)[0], "MissingKey")

    def test_t3os_opencode_uses_native_binary_and_disables_stale_models(self):
        executable = self.home / ".opencode/bin/opencode"
        executable.parent.mkdir(parents=True)
        executable.touch(mode=0o700)
        catalog = dict(baseUrl="https://xur.test/api/t3-code/inference/xur_t3os_opencode/v1",
                       certificate="fixture-cert", keyId="a" * 32, apiKey=None, legacyIds=[],
                       models=[dict(id="xur_" + "b" * 24, name="Local code", contextTokens=8192)])

        def sync(**changes):
            payload = json.dumps(dict(action="sync-models", catalog=dict(catalog, **changes)))
            reply = subprocess.run([sys.executable, "-I", "-c", SOURCE.read_text()],
                                   input=payload + "\n", text=True, capture_output=True, check=True,
                                   env={"HOME": str(self.home), "PATH": os.defpath}, cwd=self.home)
            return json.loads(reply.stdout)["state"]

        self.assertEqual(sync(), "MissingKey")
        self.assertEqual(sync(apiKey="xur_" + catalog["keyId"] + "_" + "c" * 64), "Succeeded")
        self.assertEqual(sync(), "Succeeded")
        instance = json.loads(self.settings.read_text())["providerInstances"]["xur_opencode"]
        self.assertEqual(instance["config"]["binaryPath"], str(executable))
        self.assertTrue(instance["enabled"])
        self.assertFalse((self.bin / "opencode").exists())
        executable.unlink()
        self.assertEqual(sync(), "Missing")
        self.assertEqual(sync(models=[]), "Succeeded")
        self.assertFalse(json.loads(self.settings.read_text())["providerInstances"]["xur_opencode"]["enabled"])

    def test_codex_configuration_is_separate_from_subscription(self):
        model = dict(id="xur_" + "b" * 24, name="DeepSeek", modelId="model", baseUrl="https://xur.test/api/v1", apiKey="fixture-key", certificate="fixture-cert", contextTokens=8192)
        helper.configure(model, "codex")
        entry = json.loads(self.settings.read_text())["providerInstances"][model["id"]]
        import tomllib
        config = tomllib.loads((Path(entry["config"]["homePath"]) / "config.toml").read_text())
        self.assertEqual(config["model_providers"]["xur"]["wire_api"], "responses")
        self.assertFalse(config["model_providers"]["xur"]["requires_openai_auth"])
        self.assertFalse((self.home / ".codex").exists())

    def test_official_auth_links_only(self):
        self.assertIsNone(helper.auth_interaction("claude", "https://claude.ai.evil.test/code")['url'])
        self.assertIsNone(helper.auth_interaction("claude", "https://claude.com.evil.test/code")['url'])
        self.assertIsNone(helper.auth_interaction("claude", "https://user@claude.com/code")['url'])
        self.assertIsNone(helper.auth_interaction("claude", "https://claude.com:8443/code")['url'])
        for host in ("claude.com", "claude.ai", "platform.claude.com", "console.anthropic.com"):
            url = "https://" + host + "/oauth/authorize?state=fixture-only"
            # Native Claude prints OSC 8 hyperlinks, including the new domain.
            value = helper.auth_interaction("claude", "\x1b]8;;" + url + "\x07" + url + "\x1b]8;;\x07")
            self.assertEqual(value['url'], url)
            self.assertTrue(value['needsCode'])
        self.assertIsNone(helper.auth_interaction("codex", "https://user:secret@auth.openai.com/device")['url'])
        value = helper.auth_interaction("codex", "\x1b[32mhttps://auth.openai.com/codex/device\x1b[0m\nABCD-EFGHJ\n")
        self.assertEqual(value['deviceCode'], 'ABCD-EFGHJ')
        self.assertEqual(value['url'], 'https://auth.openai.com/codex/device')

    def test_github_device_login_and_persistent_status(self):
        binary = self.bin / "gh"
        binary.write_text("""#!/usr/bin/env python3
import os, sys, time
from pathlib import Path
marker = Path.home() / "connected"
if sys.argv[1:] == ["auth", "status", "--hostname", "github.com", "--active"]:
    print("NEVER-EXPOSE")
    sys.exit(0 if marker.exists() else 1)
assert sys.argv[1:] == ["auth", "login", "--hostname", "github.com", "--git-protocol", "https", "--web"]
assert not sys.stdin.isatty()
assert os.environ["GH_PROMPT_DISABLED"] == "1"
print("! First copy your one-time code: ABCD-1234", file=sys.stderr, flush=True)
while not marker.exists():
    time.sleep(0.05)
""")
        binary.chmod(0o700)
        self.assertEqual(helper.account("gh")[0], "Unverified")
        with self.start() as process:
            process.stdin.write('{"action":"login","provider":"gh"}\n')
            process.stdin.flush()
            state = self.read(process)
            self.assertEqual(state["state"], "Waiting")
            self.assertEqual(state["url"], "https://github.com/login/device")
            self.assertEqual(state["deviceCode"], "ABCD-1234")
            (self.home / "connected").touch()
            self.assertEqual(self.read(process)["state"], "Signed in")
            process.wait(timeout=5)
        with self.start() as process:
            process.stdin.write('{"action":"status","provider":"gh"}\n')
            process.stdin.flush()
            self.assertEqual(self.read(process)["state"], "Signed in")
        self.assertFalse(self.settings.exists())

    def fake_claude(self):
        binary = self.bin / "claude"
        binary.write_text('''#!/usr/bin/env python3
import json,sys
if sys.argv[1:]==['auth','status']:
 print(json.dumps({'authMethod':'claude.ai','accessToken':'NEVER-EXPOSE'}));sys.exit(0)
assert sys.argv[1:]==['auth','login','--claudeai']
print('private diagnostic NEVER-EXPOSE',flush=True)
print('https://claude.com/oauth/authorize?state=fixture-only',flush=True)
value=input('Paste code here if prompted: ')
sys.exit(0 if value=='fixture-code#state' else 1)
''')
        binary.chmod(0o700)

    def start(self):
        env = dict(os.environ)
        env["HOME"] = str(self.home)
        env["PATH"] = str(self.bin) + os.pathsep + env["PATH"]
        script = SOURCE.read_text().replace('"__XUR_T3_LAUNCHER__"', json.dumps(Path("src/Xur.Domain/t3-launcher.sh").read_text()))
        return subprocess.Popen([sys.executable, "-u", "-c", script], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, env=env)

    def read(self, process):
        self.assertTrue(select.select([process.stdout], [], [], 10)[0], "helper response timed out")
        line = process.stdout.readline()
        self.assertNotIn("NEVER-EXPOSE", line)
        return json.loads(line)

    def test_login_pty_code_return_and_subscription_registration(self):
        self.fake_claude()
        with self.start() as process:
            process.stdin.write(json.dumps(dict(action="login", provider="claude")) + "\n");process.stdin.flush()
            state = self.read(process)
            self.assertEqual(state["state"], "Waiting");self.assertTrue(state["needsCode"])
            process.stdin.write(json.dumps(dict(code="fixture-code#state")) + "\n");process.stdin.flush()
            self.assertEqual(self.read(process)["state"], "Succeeded")
            process.wait(timeout=5)
            self.assertEqual(process.stderr.read(), "")
        entry = json.loads(self.settings.read_text())["providerInstances"]["xur_claude_subscription"]
        self.assertEqual(entry["driver"], "claudeAgent")
        self.assertEqual(entry["config"]["homePath"], str(self.home / ".claude"))

    def test_login_cancel_and_eof_stop_cli(self):
        for cancel in (True, False):
            self.fake_claude()
            with self.start() as process:
                process.stdin.write('{"action":"login","provider":"claude"}\n');process.stdin.flush();self.read(process)
                if cancel:
                    process.stdin.write('{"action":"cancel"}\n');process.stdin.flush()
                else:
                    process.stdin.close()
                state = self.read(process)
                self.assertEqual(state["state"], "Cancelled" if cancel else "Failed")
                process.wait(timeout=5)
            self.assertFalse(self.settings.exists())

    def test_codex_device_login_registers_native_subscription(self):
        binary = self.bin / "codex"
        binary.write_text('''#!/usr/bin/env python3
from pathlib import Path
import sys,time
if sys.argv[1:]==['login','status']:
 print('Logged in using ChatGPT',file=sys.stderr);sys.exit(0)
assert sys.argv[1:]==['login','--device-auth']
print('https://auth.openai.com/codex/device\\nABCD-EFGHJ',flush=True)
while not (Path.home()/'authorized').exists(): time.sleep(.02)
''')
        binary.chmod(0o700)
        with self.start() as process:
            process.stdin.write('{"action":"login","provider":"codex"}\n');process.stdin.flush()
            state = self.read(process)
            self.assertEqual(state["deviceCode"], "ABCD-EFGHJ");self.assertFalse(state["needsCode"])
            (self.home / "authorized").touch()
            self.assertEqual(self.read(process)["state"], "Succeeded")
            process.wait(timeout=5)
        instances = json.loads(self.settings.read_text())["providerInstances"]
        self.assertEqual(list(instances), ["codex"])
        config = instances["codex"]["config"]
        self.assertEqual(config["homePath"], str(self.home / ".codex"))
        self.assertEqual(config["setupMode"], "existing")

    def native_codex(self, **config):
        return dict(driver="codex", enabled=True, config=dict(setupMode="existing",
            binaryPath=str(self.bin / "codex"), homePath=str(self.home / ".codex"), **config))

    def test_codex_reuses_default_without_resetting_preferences_or_legacy_threads(self):
        entry = self.native_codex(customModels=[dict(id="custom", name="Keep")])
        entry.update(displayName="My Codex", accentColor="blue")
        data = dict(providerInstances=dict(codex=entry, xur_codex_subscription=self.native_codex()),
                    favorites=[dict(provider="codex", model="fixture")], unrelated="keep")
        helper.atomic(self.settings, json.dumps(data))
        before = self.settings.read_bytes()
        self.assertEqual(helper.codex_subscription(register=True), "codex")
        self.assertEqual(self.settings.read_bytes(), before)

    def test_codex_matches_default_paths_and_symlinked_binary(self):
        real = self.bin / "real-codex"; real.touch()
        (self.bin / "codex").symlink_to(real)
        for config in ({}, dict(binaryPath=str(real), homePath="~/.codex")):
            with self.subTest(config=config), patch.object(helper.shutil, "which", return_value=str(self.bin / "codex")):
                helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=dict(driver="codex", config=config)))))
                before = self.settings.read_bytes()
                self.assertEqual(helper.codex_subscription(register=True), "codex")
                self.assertEqual(self.settings.read_bytes(), before)

    def test_codex_creates_only_default_for_fresh_setup_and_status_is_read_only(self):
        self.assertEqual(helper.codex_subscription(), "codex")
        self.assertFalse(self.settings.exists())
        self.assertEqual(helper.codex_subscription(register=True), "codex")
        self.assertEqual(helper.codex_subscription(register=True), "codex")
        self.assertEqual(list(json.loads(self.settings.read_text())["providerInstances"]), ["codex"])

    def test_codex_preserves_different_accounts_routing_and_disabled_instances(self):
        for change in (dict(setupMode="managed"), dict(homePath=str(self.home / "other-account")),
                       dict(binaryPath="/another/codex"), dict(shadowHomePath="~/.codex-other"),
                       dict(launchArgs="--config model_provider=other"), dict(enabled=False)):
            with self.subTest(change=change):
                entry = self.native_codex(); entry["config"].update(change)
                helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=entry))))
                before = self.settings.read_bytes()
                with self.assertRaises(helper.SetupError): helper.codex_subscription(register=True)
                self.assertEqual(self.settings.read_bytes(), before)
        for field, value in (("environment", {"OPENAI_BASE_URL": "https://example.invalid"}), ("enabled", False), ("driver", "opencode")):
            entry = self.native_codex(); entry[field] = value
            helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=entry))))
            before = self.settings.read_bytes()
            with self.assertRaises(helper.SetupError): helper.codex_subscription(register=True)
            self.assertEqual(self.settings.read_bytes(), before)

    def test_codex_reuses_existing_matching_instance_when_default_is_separate(self):
        managed = dict(driver="codex", config=dict(setupMode="managed"))
        helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=managed, personal=self.native_codex()))))
        before = self.settings.read_bytes()
        self.assertEqual(helper.codex_subscription(register=True), "personal")
        self.assertEqual(self.settings.read_bytes(), before)

    def test_codex_rechecks_configuration_after_login(self):
        self.assertEqual(helper.codex_subscription(), "codex")
        helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=dict(driver="codex", config=dict(setupMode="managed"))))))
        before = self.settings.read_bytes()
        with self.assertRaises(helper.SetupError): helper.codex_subscription(register=True)
        self.assertEqual(self.settings.read_bytes(), before)

    def test_codex_incompatible_setup_is_rejected_before_starting_login(self):
        (self.bin / "codex").touch()
        helper.atomic(self.settings, json.dumps(dict(providerInstances=dict(codex=dict(driver="codex", config=dict(setupMode="managed"))))))
        with patch.object(helper.subprocess, "Popen") as start:
            with self.assertRaises(helper.SetupError): helper.authenticate("codex")
            start.assert_not_called()

    def test_browser_callback_rejects_other_destinations_and_attempts(self):
        callback = "http://localhost:1455/auth/callback?code=fixture-code&state=fixture-state"
        authorization = "https://auth.openai.com/oauth/authorize?" + urllib.parse.urlencode(dict(redirect_uri="http://localhost:1455/auth/callback", state="fixture-state"))
        self.assertEqual(helper.callback_target(callback, authorization), (1455, "/auth/callback?code=fixture-code&state=fixture-state"))
        invalid = [
            callback.replace("localhost", "remote.test"), callback.replace("localhost", "localhost.evil.test"),
            callback.replace("localhost", "user@localhost"), callback.replace("localhost", "127.0.0.1"),
            callback.replace("1455", "8080"), callback.replace("http:", "https:"),
            callback.replace("/auth/callback", "/cancel"), callback + "#fragment", callback + "\n",
            callback.replace("fixture-state", "another-attempt"), callback + "&state=fixture-state",
            callback + "&code=other-code", callback.replace("code=fixture-code", "code="),
            callback + "&error=access_denied", "curl " + callback, callback + "&x=" + "x" * 8192,
        ]
        for value in invalid:
            with self.subTest(value=value[:100]), self.assertRaises(helper.SetupError):
                helper.callback_target(value, authorization)
        for url in (authorization.replace("auth.openai.com", "evil.test"), authorization + "&state=other", authorization.replace("localhost", "remote.test")):
            with self.assertRaises(helper.SetupError):
                helper.callback_target(callback, url)

    def fake_browser_codex(self):
        binary = self.bin / "codex"
        binary.write_text('''#!/usr/bin/env python3
from http.server import HTTPServer,BaseHTTPRequestHandler
from pathlib import Path
from urllib.parse import urlencode,urlsplit,parse_qs
import json,sys
home=Path.home()
if sys.argv[1:]==['login','status']:
 print('Logged in using ChatGPT' if (home/'authorized').exists() else 'Signed out',file=sys.stderr)
 sys.exit(0 if (home/'authorized').exists() else 1)
assert sys.argv[1:]==['login']
class Handler(BaseHTTPRequestHandler):
 def log_message(self,*args): pass
 def do_GET(self):
  path=urlsplit(self.path)
  with (home/'requests').open('a') as out: out.write(path.path+'\\n')
  if path.path=='/auth/callback' and parse_qs(path.query)=={'code':['fixture-code'],'state':['fixture-state']}:
   (home/'authorized').touch()
   self.send_response(302)
   self.send_header('Location','http://localhost:'+str(self.server.server_port)+'/success?token=NEVER-EXPOSE')
  elif self.path=='/success':
   self.server.finished=True
   self.send_response(200)
  else: self.send_response(400)
  self.send_header('Content-Length','0');self.end_headers()
server=HTTPServer(('127.0.0.1',0),Handler);server.finished=False
callback='http://localhost:'+str(server.server_port)+'/auth/callback'
(home/'callback').write_text(callback+'?code=fixture-code&state=fixture-state')
print('https://auth.openai.com/oauth/authorize?'+urlencode({'redirect_uri':callback,'state':'fixture-state'}),flush=True)
while not server.finished: server.handle_request()
''')
        binary.chmod(0o700)

    def test_browser_login_relays_callback_and_preserves_native_account(self):
        self.fake_browser_codex()
        with self.start() as process:
            process.stdin.write('{"action":"login-browser","provider":"codex"}\n');process.stdin.flush()
            state = self.read(process)
            self.assertTrue(state["needsCallback"])
            self.assertFalse(state["needsCode"])
            self.assertIsNone(state["deviceCode"])
            callback = (self.home / "callback").read_text()
            # A wrong attempt remains retryable and never reaches the listener.
            process.stdin.write(json.dumps(dict(code=callback.replace("fixture-state", "wrong-state"))) + "\n");process.stdin.flush()
            rejected = self.read(process)
            self.assertEqual(rejected["state"], "Waiting")
            self.assertTrue(rejected["needsCallback"])
            self.assertFalse((self.home / "requests").exists())
            process.stdin.write(json.dumps(dict(code=callback)) + "\n");process.stdin.flush()
            completed = self.read(process)
            self.assertEqual(completed["state"], "Succeeded")
            self.assertNotIn("fixture-code", json.dumps(completed))
            process.wait(timeout=5)
            self.assertEqual(process.stderr.read(), "")
        self.assertEqual((self.home / "requests").read_text().splitlines(), ["/auth/callback", "/success"])
        self.assertEqual(completed["providerInstanceId"], "codex")
        entry = json.loads(self.settings.read_text())["providerInstances"]["codex"]
        self.assertEqual(entry["config"]["homePath"], str(self.home / ".codex"))
        self.assertNotIn("fixture-code", self.settings.read_text())
        self.assertNotIn("NEVER-EXPOSE", self.settings.read_text())

    def test_browser_login_cancel_and_disconnect_stop_listener(self):
        for cancel in (True, False):
            self.fake_browser_codex()
            with self.start() as process:
                process.stdin.write('{"action":"login-browser","provider":"codex"}\n');process.stdin.flush();self.read(process)
                port = urllib.parse.urlsplit((self.home / "callback").read_text()).port
                if cancel:
                    process.stdin.write('{"action":"cancel"}\n');process.stdin.flush()
                else:
                    process.stdin.close()
                self.assertEqual(self.read(process)["state"], "Cancelled" if cancel else "Failed")
                process.wait(timeout=5)
            import socket
            with socket.socket() as sock:
                self.assertNotEqual(sock.connect_ex(("127.0.0.1", port)), 0)
            self.assertFalse(self.settings.exists())

    def test_relay_does_not_follow_remote_or_wrong_port_redirects(self):
        from http.server import BaseHTTPRequestHandler, HTTPServer
        from threading import Thread
        for destination in ("https://remote.test/steal?token=NEVER-EXPOSE", "http://127.0.0.1:1/success?token=NEVER-EXPOSE", "http://127.0.0.1:{port}/cancel"):
            class Handler(BaseHTTPRequestHandler):
                def log_message(self, *_): pass
                def do_GET(self):
                    self.send_response(302)
                    self.send_header("Location", destination.format(port=self.server.server_port))
                    self.send_header("Content-Length", "0")
                    self.end_headers()
            with HTTPServer(("127.0.0.1", 0), Handler) as server:
                thread = Thread(target=server.handle_request);thread.start()
                helper.relay_callback(server.server_port, "/auth/callback?code=fixture&state=fixture")
                thread.join(timeout=5)
                self.assertFalse(thread.is_alive())

    def test_install_stops_if_controller_disconnects(self):
        binary = self.bin / "curl"
        binary.write_text('''#!/usr/bin/env python3
from pathlib import Path
import os,time
(Path.home()/'install-pid').write_text(str(os.getpid()))
time.sleep(600)
''')
        binary.chmod(0o700)
        with self.start() as process:
            process.stdin.write('{"action":"install","provider":"codex"}\n');process.stdin.flush()
            self.assertEqual(self.read(process)["state"], "Installing")
            for _ in range(200):
                if (self.home / "install-pid").exists(): break
                time.sleep(.01)
            pid = int((self.home / "install-pid").read_text())
            process.stdin.close()
            self.assertEqual(self.read(process)["state"], "Failed")
            process.wait(timeout=5)
            with self.assertRaises(ProcessLookupError):
                os.kill(pid, 0)

    def test_subscription_environment_excludes_api_routing(self):
        forbidden = {"ANTHROPIC_AUTH_TOKEN": "fixture", "ANTHROPIC_BASE_URL": "https://fixture.test", "CLAUDE_CODE_USE_BEDROCK": "1", "OPENAI_API_KEY": "fixture", "OPENAI_BASE_URL": "https://fixture.test", "CODEX_HOME": "/fixture", "CLAUDE_CONFIG_DIR": "/fixture"}
        with patch.dict(os.environ, forbidden):
            self.assertFalse(set(forbidden) & set(helper.subscription_environment()))

    def test_chat_stream_tool_round_trip(self):
        calls = []
        def request(model, path, body):
            calls.append(path)
            if len(calls) == 1:
                nonce = body["messages"][0]["content"].split("'")[1]
                arguments = json.dumps(dict(value=nonce))
                events = [{"choices": [{"delta": {"tool_calls": [{"index": 0, "id": "call-1", "function": {"name": "xur_check", "arguments": arguments[:5]}}]}}]}, {"choices": [{"delta": {"tool_calls": [{"index": 0, "function": {"arguments": arguments[5:]}}]}, "finish_reason": "tool_calls"}]}]
            else:
                self.assertEqual(body["messages"][-1]["tool_call_id"], "call-1")
                events = [{"choices": [{"delta": {"content": body["messages"][-1]["content"]}, "finish_reason": "stop"}]}]
            return stream(events)
        with patch.object(helper, "request", side_effect=request):
            helper.probe(dict(modelId="deepseek-1017"), "opencode")
        self.assertEqual(calls, ["/chat/completions", "/chat/completions"])

    def test_responses_tool_round_trip_and_incomplete_streams(self):
        for complete in (True, False):
            calls = []
            def request(model, path, body):
                calls.append(path)
                nonce = body["input"][0]["content"].split("'")[1]
                if len(calls) == 1:
                    events = [dict(type="response.output_item.done", item=dict(type="function_call", name="xur_check", call_id="call-1", arguments=json.dumps(dict(value=nonce))))]
                else:
                    self.assertEqual(body["input"][-1], dict(type="function_call_output", call_id="call-1", output=nonce))
                    events = [dict(type="response.output_text.delta", delta=nonce)]
                if complete:
                    events.append(dict(type="response.completed"))
                return stream(events)
            with patch.object(helper, "request", side_effect=request):
                if complete:
                    helper.probe(dict(modelId="deepseek-1017"), "codex")
                    self.assertEqual(calls, ["/responses", "/responses"])
                else:
                    with self.assertRaises(helper.SetupError):
                        helper.probe(dict(modelId="deepseek-1017"), "codex")
                    self.assertEqual(len(calls), 1)

    def test_model_probe_errors_are_actionable_and_do_not_echo_private_data(self):
        private = "NEVER-EXPOSE"
        def http_error(status):
            return urllib.error.HTTPError("https://xur.test/" + private, status, private, {}, io.BytesIO(private.encode()))
        for provider, error, hint in [
            ("codex", http_error(404), "Responses API required by Codex. Try OpenCode"),
            ("opencode", http_error(405), "Chat Completions"),
            ("opencode", http_error(403), "denied access"),
            ("opencode", http_error(400), "tool parser"),
            ("opencode", http_error(503), "workload logs"),
            ("opencode", urllib.error.URLError(helper.ssl.SSLCertVerificationError(private)), "certificate"),
            ("opencode", urllib.error.URLError(ConnectionRefusedError(private)), "network access"),
            ("codex", TimeoutError(private), "timed out"),
        ]:
            with self.subTest(provider=provider, hint=hint), patch.object(helper, "request", side_effect=error):
                with self.assertRaises(helper.SetupError) as rejected:
                    helper.probe(dict(modelId="model"), provider)
                self.assertIn(hint, str(rejected.exception))
                self.assertNotIn(private, str(rejected.exception))

    def test_invalid_tool_arguments_do_not_expose_model_output(self):
        call = dict(id="call-1", function=dict(name="xur_check", arguments="NEVER-EXPOSE"))
        events = [dict(choices=[dict(delta=dict(tool_calls=[call]), finish_reason="tool_calls")])]
        with patch.object(helper, "request", return_value=stream(events)):
            with self.assertRaisesRegex(helper.SetupError, "invalid tool-call stream") as rejected:
                helper.probe(dict(modelId="model"), "opencode")
            self.assertNotIn("NEVER-EXPOSE", str(rejected.exception))

    def test_rejects_non_streaming_success_and_foreign_tool_result(self):
        response = stream([])
        response.headers.replace_header("Content-Type", "application/json")
        with self.assertRaises(helper.SetupError):
            list(helper.events(response))
        events = [dict(choices=[dict(delta=dict(tool_calls=[dict(id="call-1", function=dict(name="xur_check", arguments='{"value":"wrong"}'))]), finish_reason="tool_calls")])]
        with patch.object(helper, "request", return_value=stream(events)):
            with self.assertRaises(helper.SetupError):
                helper.probe(dict(modelId="model"), "opencode")


if __name__ == "__main__":
    unittest.main()
