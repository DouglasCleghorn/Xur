"""Xur's constrained setup helper, executed as the user running T3 Code.

stdin/stdout carry JSON, never CLI transcripts. Provider credentials remain in
their native stores in the persistent home. No provider token is returned to Xur.
"""
import codecs
import fcntl
import hashlib
import http.client
import json
import os
from pathlib import Path
import pty
import re
import secrets
import select
import shutil
import signal
import ssl
import subprocess
import sys
import termios
import time
import urllib.error
import urllib.parse
import urllib.request

PROVIDERS = {"codex", "claude", "opencode", "gh"}
LAUNCHER = "__XUR_T3_LAUNCHER__"
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07]*(?:\x07|\x1b\\)")


class SetupError(Exception):
    """A fixed, safe message that may be shown to the browser."""


def emit(state, message, **extra):
    print(json.dumps(dict(state=state, message=message, **extra)), flush=True)


def paths():
    home = Path.home()
    return home, home / ".local/bin", home / ".t3/userdata/settings.json"


def binary(provider):
    if provider not in PROVIDERS:
        raise SetupError("Choose Codex, Claude, OpenCode or GitHub CLI.")
    return str(paths()[1] / provider)


def atomic(path, content):
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    temporary = path.with_name(path.name + "." + secrets.token_hex(8) + ".tmp")
    try:
        fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        with os.fdopen(fd, "w") as stream:
            stream.write(content)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def provider_entry(identifier, entry):
    settings = paths()[2]
    settings.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    # Serialize our helpers; also detect concurrent edits made by T3 itself.
    with os.fdopen(os.open(settings.with_suffix(".xur-lock"), os.O_RDWR | os.O_CREAT, 0o600), "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        merge_provider(settings, identifier, entry)


def merge_provider(settings, identifier, entry):
    old = settings.read_text() if settings.exists() else "{}"
    data = json.loads(old)
    instances = data.setdefault("providerInstances", {})
    existing = instances.get(identifier)
    if existing and existing.get("driver") != entry["driver"]:
        raise SetupError("This provider entry was changed in T3. Remove that connection before reconnecting.")
    instances[identifier] = entry
    if (settings.read_text() if settings.exists() else "{}") != old:
        raise SetupError("T3 settings changed during setup. Retry the connection.")
    atomic(settings, json.dumps(data, indent=2) + "\n")


def codex_subscription_id(data):
    """Match native credential/runtime identity, never a display name or plan."""
    home = paths()[0]
    def resolved(value):
        return Path(str(value).replace("~/", str(home) + "/", 1)).resolve()
    def matches(entry):
        config = entry.get("config", {})
        if (entry.get("driver") != "codex" or entry.get("enabled") is False or
                config.get("enabled") is False or entry.get("environment") or
                config.get("setupMode") not in (None, "existing") or
                config.get("shadowHomePath", "").strip() or config.get("launchArgs", "").strip()):
            return False
        executable = config.get("binaryPath", "").strip() or "codex"
        if "/" not in executable:
            executable = shutil.which(executable)
        return (executable is not None and resolved(executable) == resolved(binary("codex")) and
                resolved(config.get("homePath", "").strip() or home / ".codex") == resolved(home / ".codex"))
    instances = data.get("providerInstances", {})
    # Prefer the normal T3 identity. Preserve any explicitly different account,
    # managed runtime, disabled entry, routing environment or launch arguments.
    if "codex" not in instances or matches(instances["codex"]):
        return "codex"
    for identifier, entry in instances.items():
        if matches(entry):
            return identifier
    raise SetupError("Codex in T3 uses another account or configuration. Sign in from that provider's T3 settings.")


def codex_subscription(register=False):
    settings = paths()[2]
    def select():
        old = settings.read_text() if settings.exists() else "{}"
        data = json.loads(old)
        identifier = codex_subscription_id(data)
        if register and identifier not in data.get("providerInstances", {}):
            data.setdefault("providerInstances", {})[identifier] = dict(driver="codex", enabled=True,
                config=dict(setupMode="existing", binaryPath=binary("codex"), homePath=str(paths()[0] / ".codex")))
            if (settings.read_text() if settings.exists() else "{}") != old:
                raise SetupError("T3 settings changed during setup. Retry the connection.")
            atomic(settings, json.dumps(data, indent=2) + "\n")
        return identifier
    if not register:
        return select()
    settings.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with os.fdopen(os.open(settings.with_suffix(".xur-lock"), os.O_RDWR | os.O_CREAT, 0o600), "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        return select()


def subscription_environment():
    env = dict(os.environ, BROWSER="/bin/true", TERM="dumb", NO_COLOR="1")
    # This login always targets the native subscription, never a router/API key.
    for key in list(env):
        if key.startswith(("ANTHROPIC_", "CLAUDE_CODE_USE_")) or key in ("CLAUDE_CODE_OAUTH_TOKEN", "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_HOME", "CLAUDE_CONFIG_DIR"):
            env.pop(key)
    return env


def github_environment():
    env = dict(os.environ, GH_PROMPT_DISABLED="1", GH_NO_UPDATE_NOTIFIER="1", NO_COLOR="1")
    for key in ("GITHUB_TOKEN", "GH_TOKEN"):
        env.pop(key, None)
    return env


def account(provider):
    exe = binary(provider)
    if not Path(exe).is_file():
        return "Missing", "Automatic setup has not finished. Retry setup if it remains unavailable."
    if provider == "gh":
        result = subprocess.run([exe, "auth", "status", "--hostname", "github.com", "--active"],
                                stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=20, env=github_environment())
        if result.returncode and b"not logged into" in result.stderr:
            return "Signed out", "Sign in to connect GitHub CLI."
        if result.returncode:
            return "Unverified", "Could not verify a GitHub.com account. Check connectivity or sign in."
        return "Signed in", "GitHub CLI is connected to GitHub.com."
    if provider == "opencode":
        return "Installed", "Running Xur models are added automatically."
    args = [exe, "login", "status"] if provider == "codex" else [exe, "auth", "status"]
    result = subprocess.run(args, capture_output=True, timeout=20, env=subscription_environment())
    if result.returncode:
        return "Signed out", "Sign in with your subscription."
    if provider == "claude":
        try:
            data = json.loads(result.stdout)
            if data.get("authMethod") != "claude.ai":
                return "Other credentials", "Claude is using another authentication method. Sign in with your Claude subscription."
        except (ValueError, TypeError):
            return "Unknown", "Could not verify Claude's account mode. Check Providers in T3."
    elif "chatgpt" not in (result.stdout + result.stderr).decode(errors="replace").lower():
        return "Other credentials", "Codex is using another authentication method. Sign in with ChatGPT."
    return "Signed in", "Subscription login saved in T3's persistent home."


def stop_process(process):
    if process.poll() is None:
        os.killpg(process.pid, signal.SIGTERM)
        try:
            process.wait(timeout=3)
        except subprocess.TimeoutExpired:
            os.killpg(process.pid, signal.SIGKILL)
            process.wait()


def install(provider):
    binary(provider)
    emit("Installing", "Installing the latest harness in T3's persistent home…")
    process = subprocess.Popen(["sh", "-c", LAUNCHER, "t3-launcher", "xur-install-harness", provider], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    try:
        deadline = time.monotonic() + 600
        while process.poll() is None and time.monotonic() < deadline:
            if select.select([sys.stdin.fileno()], [], [], 0.25)[0]:
                raise SetupError("Installation interrupted. Retry installation.")
        if process.poll() != 0 or not Path(binary(provider)).is_file():
            raise SetupError("Installation failed or timed out. Check internet access and free space, then retry.")
    finally:
        stop_process(process)
    emit("Succeeded", "Harness installed in persistent storage.")


def auth_interaction(provider, output):
    clean = ANSI.sub("", output).replace("\r", "")
    if provider == "gh":
        code = re.search(r"one-time code:\s*([A-Z0-9]{4}-[A-Z0-9]{4})\b", clean)
        return dict(url="https://github.com/login/device" if code else None,
                    deviceCode=code.group(1) if code else None, needsCode=False)
    allowed = {"auth.openai.com"} if provider == "codex" else {"claude.com", "claude.ai", "platform.claude.com", "console.anthropic.com"}
    url = None
    for candidate in re.findall(r'https://[^\s<>"\x1b]+', clean):
        parsed = urllib.parse.urlsplit(candidate)
        if parsed.hostname in allowed and not parsed.username and not parsed.password and parsed.port in (None, 443):
            url = candidate
    code = re.search(r"\b[A-Z0-9]{4,5}-[A-Z0-9]{4,5}\b", clean) if provider == "codex" else None
    return dict(url=url, deviceCode=code.group() if code else None, needsCode=provider == "claude" and bool(url))


def callback_target(callback, authorization):
    """Validate against the CLI's pending OAuth attempt before making any request."""
    try:
        if not isinstance(callback, str) or not 0 < len(callback) <= 8192 or any(ord(c) <= 32 or ord(c) >= 127 for c in callback):
            raise ValueError()
        auth = urllib.parse.urlsplit(authorization)
        if auth.scheme != "https" or auth.hostname != "auth.openai.com" or auth.username or auth.password or auth.port not in (None, 443):
            raise ValueError()
        params = urllib.parse.parse_qs(auth.query, keep_blank_values=True, max_num_fields=32)
        if len(params.get("redirect_uri", [])) != 1 or len(params.get("state", [])) != 1 or not params["state"][0]:
            raise ValueError()
        expected = urllib.parse.urlsplit(params["redirect_uri"][0])
        actual = urllib.parse.urlsplit(callback)
        for url in (expected, actual):
            if url.scheme != "http" or url.hostname not in ("localhost", "127.0.0.1") or not url.port or url.username or url.password or url.fragment or url.path != "/auth/callback":
                raise ValueError()
        if expected.query or (actual.hostname, actual.port) != (expected.hostname, expected.port):
            raise ValueError()
        values = urllib.parse.parse_qs(actual.query, keep_blank_values=True, max_num_fields=32)
        if any(len(value) != 1 for value in values.values()) or not values.get("code", [""])[0] or "error" in values:
            raise ValueError()
        if values.get("state") != params["state"]:
            raise ValueError()
        return actual.port, "/auth/callback?" + actual.query
    except (ValueError, TypeError):
        raise SetupError("Paste the complete localhost URL from this sign-in attempt.") from None


def relay_callback(port, target):
    # Never execute the pasted text, resolve its hostname, use a proxy, or follow
    # arbitrary redirects. The only network destination is this container's CLI.
    def get(path):
        connection = http.client.HTTPConnection("127.0.0.1", port, timeout=30)
        try:
            connection.request("GET", path, headers={"Connection": "close"})
            response = connection.getresponse()
            return response.status, response.getheader("Location")
        finally:
            connection.close()
    try:
        status, location = get(target)
        if not 200 <= status < 400:
            raise SetupError("Codex could not complete this browser sign-in. Start again.")
        if location:
            success = urllib.parse.urlsplit(location)
            if (success.scheme == "http" and success.hostname in ("localhost", "127.0.0.1") and success.port == port
                    and success.path == "/success" and not success.username and not success.password and not success.fragment):
                # Older Codex releases exit only after /success. Its query may
                # contain credentials; discard it and never return it to Xur.
                status, _ = get("/success")
                if not 200 <= status < 300:
                    raise SetupError("Codex could not finish sign-in. Check its account status.")
            # Newer CLI versions exit after redirecting to a hosted success page.
            # Leave that redirect unfollowed; the CLI's exit/status verifies login.
    except (OSError, ValueError, http.client.HTTPException):
        raise SetupError("Could not reach the waiting Codex login. Check account status or start again.") from None


def authenticate(provider, browser=False):
    if provider not in ("codex", "claude", "gh"):
        raise SetupError("Choose Codex, Claude or GitHub CLI to sign in.")
    exe = binary(provider)
    if not Path(exe).is_file():
        raise SetupError("Install this harness first.")
    if browser and provider != "codex":
        raise SetupError("Browser callback sign-in is available for Codex only.")
    env = subscription_environment()
    if provider == "codex":
        codex_subscription()  # Refuse incompatible setups before changing native credentials.
        args = [exe, "login"] + ([] if browser else ["--device-auth"])
    elif provider == "claude":
        args = [exe, "auth", "login", "--claudeai"]
    else:
        args = [exe, "auth", "login", "--hostname", "github.com", "--git-protocol", "https", "--web"]
        env = github_environment()
    master, slave = pty.openpty()
    attributes = termios.tcgetattr(slave)
    attributes[3] &= ~termios.ECHO
    termios.tcsetattr(slave, termios.TCSANOW, attributes)
    process = subprocess.Popen(args, stdin=subprocess.DEVNULL if provider == "gh" else slave, stdout=slave, stderr=slave, start_new_session=True, env=env)
    os.close(slave)
    decoder = codecs.getincrementaldecoder("utf-8")("replace")
    output, last, pending, callback_sent = "", None, b"", False
    deadline = time.monotonic() + 900
    try:
        while process.poll() is None and time.monotonic() < deadline:
            ready, _, _ = select.select([master, sys.stdin.fileno()], [], [], 0.25)
            if sys.stdin.fileno() in ready:
                chunk = os.read(sys.stdin.fileno(), 4096)
                if not chunk:
                    raise SetupError("Sign-in interrupted. Start a new sign-in.")
                pending += chunk
                if len(pending) > 16384:
                    raise SetupError("Invalid sign-in response.")
                while b"\n" in pending:
                    line, pending = pending.split(b"\n", 1)
                    response = json.loads(line)
                    if response.get("action") == "cancel":
                        emit("Cancelled", "Sign-in cancelled.")
                        return
                    code = response.get("code", "")
                    if browser:
                        if callback_sent:
                            raise SetupError("This callback was already submitted. Check account status or start again.")
                        try:
                            if last is None:
                                raise SetupError("Wait for Codex's browser sign-in link.")
                            port, target = callback_target(code, last["url"])
                        except SetupError as error:
                            emit("Waiting", str(error), **(last or {}))
                            continue
                        callback_sent = True
                        relay_callback(port, target)
                        # A callback can be submitted only once. Keep its query
                        # out of subsequent events, errors and provider settings.
                        pending = b""
                        break
                    if provider != "claude" or not re.fullmatch(r"[A-Za-z0-9_#.-]{1,2048}", code):
                        raise SetupError("Paste the one-time code from Claude's sign-in page.")
                    os.write(master, code.encode() + b"\n")
            if master in ready:
                try:
                    chunk = os.read(master, 8192)
                except OSError:
                    break
                output = (output + decoder.decode(chunk))[-32768:]
                interaction = auth_interaction(provider, output)
                if browser:
                    interaction.update(deviceCode=None, needsCallback=bool(interaction["url"]))
                if interaction != last and interaction["url"]:
                    emit("Waiting", "Finish signing in on the provider's site.", **interaction)
                    last = interaction
        try:
            result = process.wait(timeout=3)
        except subprocess.TimeoutExpired:
            raise SetupError("Sign-in expired. Start again.")
        if result:
            raise SetupError("Sign-in did not complete. Retry, or use the provider's login in T3's terminal.")
        state, message = account(provider)
        if state != "Signed in":
            raise SetupError(message)
        if provider == "gh":
            emit(state, message)
            return
        if provider == "codex":
            identifier = codex_subscription(register=True)
        else:
            identifier = "xur_claude_subscription"
            config = dict(binaryPath=exe, homePath=str(paths()[0] / ".claude"))
            provider_entry(identifier, dict(driver="claudeAgent", displayName="Claude subscription", enabled=True, config=config))
        emit("Succeeded", message, providerInstanceId=identifier)
    finally:
        stop_process(process)
        os.close(master)


def request(model, path, body=None):
    context = ssl.create_default_context()
    if model.get("certificate"):
        context.load_verify_locations(cadata=model["certificate"])
    headers = {"Authorization": "Bearer " + model["apiKey"], "Content-Type": "application/json"}
    # No redirects: never forward the credential to a different origin.
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, hdrs, newurl):
            return None
    opener = urllib.request.build_opener(urllib.request.HTTPSHandler(context=context), NoRedirect())
    req = urllib.request.Request(model["baseUrl"] + path, headers=headers, data=json.dumps(body).encode() if body is not None else None)
    return opener.open(req, timeout=90)


def events(response):
    if response.headers.get_content_type() != "text/event-stream":
        raise SetupError("The endpoint did not return an event stream.")
    total = 0
    deadline = time.monotonic() + 120
    for raw in response:
        total += len(raw)
        if total > 1024 * 1024 or time.monotonic() > deadline:
            raise SetupError("The model compatibility check exceeded its limit.")
        if raw.startswith(b"data:") and raw[5:].strip() != b"[DONE]":
            yield json.loads(raw[5:])


def probe(model, provider):
    # Only describe the failure category. URLs, exception text and response
    # bodies can contain credentials or private model output.
    try:
        probe_tools(model, provider)
    except urllib.error.HTTPError as error:
        error.close()
        if error.code in (404, 405, 501):
            if provider == "codex":
                raise SetupError("This endpoint does not offer the Responses API required by Codex. Try OpenCode for Chat Completions.") from None
            raise SetupError("OpenCode requires a Chat Completions endpoint. Check the model server's API support.") from None
        if error.code in (401, 403):
            raise SetupError("Xur denied access to the model. Reconnect it to refresh the inference key.") from None
        if error.code in (400, 422):
            raise SetupError("The model server rejected the tool-call check. Check its tool parser and chat template.") from None
        raise SetupError("The model endpoint could not complete the request. Check the workload logs and retry.") from None
    except (OSError, http.client.HTTPException) as error:
        reason = error.reason if isinstance(error, urllib.error.URLError) else error
        if isinstance(reason, ssl.SSLError):
            raise SetupError("T3 could not establish a secure connection to Xur. Check the manager certificate and system clock.") from None
        if isinstance(reason, TimeoutError):
            raise SetupError("The model compatibility check timed out. Check the workload and retry.") from None
        raise SetupError("T3 could not reach Xur's HTTPS listener. Check network access from the T3 runtime to the host.") from None
    except (ValueError, TypeError, AttributeError):
        raise SetupError("The model returned an invalid tool-call stream. Check its tool parser and chat template.") from None


def probe_tools(model, provider):
    nonce = secrets.token_hex(6)
    prompt = "Call xur_check with value '" + nonce + "'. After the tool result, repeat its value."
    function = dict(name="xur_check", description="Return the supplied value.", parameters={"type": "object", "properties": {"value": {"type": "string"}}, "required": ["value"], "additionalProperties": False})
    if provider == "opencode":
        messages = [{"role": "user", "content": prompt}]
        body = dict(model=model["modelId"], messages=messages, tools=[dict(type="function", function=function)], tool_choice={"type": "function", "function": {"name": "xur_check"}}, stream=True, max_tokens=512)
        call_id, name, arguments, finished = "", "", "", False
        with request(model, "/chat/completions", body) as response:
            for event in events(response):
                for choice in event.get("choices", []):
                    finished = finished or choice.get("finish_reason") == "tool_calls"
                    for call in choice.get("delta", {}).get("tool_calls", []):
                        if call.get("index", 0) != 0:
                            raise SetupError("The model returned unexpected parallel tool calls.")
                        call_id += call.get("id", "")
                        name += call.get("function", {}).get("name", "")
                        arguments += call.get("function", {}).get("arguments", "")
        if not finished or not call_id or name != "xur_check" or json.loads(arguments).get("value") != nonce:
            raise SetupError("The model did not complete the tool-call check. Check its serving tool parser and chat template.")
        messages.extend([dict(role="assistant", content=None, tool_calls=[dict(id=call_id, type="function", function=dict(name=name, arguments=arguments))]), dict(role="tool", tool_call_id=call_id, content=nonce)])
        body.pop("tool_choice")
        text, finished = "", False
        with request(model, "/chat/completions", body) as response:
            for event in events(response):
                for choice in event.get("choices", []):
                    finished = finished or choice.get("finish_reason") == "stop"
                    text += choice.get("delta", {}).get("content") or ""
    else:
        body = dict(model=model["modelId"], input=[dict(role="user", content=prompt)], tools=[dict(type="function", **function)], tool_choice=dict(type="function", name="xur_check"), stream=True, store=False)
        call, finished = None, False
        with request(model, "/responses", body) as response:
            for event in events(response):
                finished = finished or event.get("type") == "response.completed"
                if event.get("type") == "response.output_item.done" and event.get("item", {}).get("type") == "function_call":
                    call = event["item"]
        if not finished or not call or not call.get("call_id") or call.get("name") != "xur_check" or json.loads(call.get("arguments", "{}")).get("value") != nonce:
            raise SetupError("Codex requires streaming Responses API tool calls. This endpoint did not pass that check.")
        body["input"].extend([call, dict(type="function_call_output", call_id=call["call_id"], output=nonce)])
        body.pop("tool_choice")
        text, finished = "", False
        with request(model, "/responses", body) as response:
            for event in events(response):
                finished = finished or event.get("type") == "response.completed"
                if event.get("type") == "response.output_text.delta":
                    text += event.get("delta", "")
    if not finished or nonce not in text:
        raise SetupError("The model did not use the tool result. The connection was not enabled.")


def connection_directory(model, provider):
    if provider != "codex" or not re.fullmatch(r"xur_[a-f0-9]{24}", model["id"]):
        raise SetupError("Invalid model connection.")
    return paths()[0] / ".config/xur-t3" / model["id"]


def connection_metadata(model):
    return {key: value for key, value in model.items() if key != "apiKey"}


def connection_status(model, provider):
    directory = connection_directory(model, provider)
    try:
        manifest = json.loads((directory / "connection.json").read_text())
        entry = json.loads(paths()[2].read_text())["providerInstances"][model["id"]]
        return (Path(binary(provider)).is_file() and manifest["model"] == connection_metadata(model) and entry == manifest["entry"]
                and all(hashlib.sha256((directory / name).read_bytes()).hexdigest() == digest for name, digest in manifest["files"].items()))
    except (OSError, ValueError, KeyError, TypeError):
        return False


def changed(path, content):
    if not path.exists() or path.read_text() != content:
        atomic(path, content)


def connection_files(directory, certificate, token):
    directory.mkdir(mode=0o700, parents=True, exist_ok=True)
    cert = directory / "xur.crt"
    changed(cert, certificate)
    bundle = directory / "ca-bundle.crt"
    roots = ssl.get_default_verify_paths().cafile
    changed(bundle, (Path(roots).read_text() if roots else "") + "\n" + certificate)
    key = directory / "api-key"
    if token:
        changed(key, token)
    environment = [{"name": "NODE_EXTRA_CA_CERTS", "value": str(cert)}, {"name": "SSL_CERT_FILE", "value": str(bundle)}]
    return key, cert, bundle, environment


def configure(model, provider):
    directory = connection_directory(model, provider)
    key, cert, bundle, environment = connection_files(directory, model["certificate"], model["apiKey"])
    custom = dict(slug=model["modelId"], name=model["name"], capabilities=dict(optionDescriptors=[]))
    config = dict(binaryPath=binary(provider), customModels=[custom])
    native = directory / "codex"
    # JSON string quoting is also valid for TOML basic string values here.
    atomic(native / "config.toml", "model_provider = \"xur\"\nmodel = " + json.dumps(model["modelId"], ensure_ascii=False) + "\nmodel_context_window = " + str(model["contextTokens"]) + "\n[model_providers.xur]\nname = \"Xur\"\nbase_url = " + json.dumps(model["baseUrl"]) + "\nwire_api = \"responses\"\nexperimental_bearer_token = " + json.dumps(model["apiKey"]) + "\nrequires_openai_auth = false\n")
    config.update(setupMode="existing", homePath=str(native))
    environment.append({"name": "CODEX_CA_CERTIFICATE", "value": str(cert)})
    entry = dict(driver=provider, displayName=model["name"] + " · Xur", enabled=True, environment=environment, config=config)
    provider_entry(model["id"], entry)
    native_file = native / "config.toml"
    mcp_script = paths()[0] / ".local/share/xur-mcp/server"
    if mcp_script.exists():
        mcp_registration(native_file, provider, mcp_script)
    hashes = {str(file.relative_to(directory)): hashlib.sha256(file.read_bytes()).hexdigest() for file in (key, cert, bundle, native_file)}
    atomic(directory / "connection.json", json.dumps(dict(model=connection_metadata(model), entry=entry, files=hashes)))


def sync_opencode(catalog):
    home, _, settings = paths()
    # t3os uses OpenCode's native install directory without Xur's launcher symlink.
    executable = Path(binary("opencode"))
    if not executable.is_file():
        executable = home / ".opencode/bin/opencode"
    if catalog["models"] and not executable.is_file():
        return "Missing", "Waiting for OpenCode installation."
    identifier = "xur_opencode"
    directory = home / ".config/xur-t3" / identifier
    native = directory / "opencode.json"
    key = directory / "api-key"
    models = catalog["models"]

    def managed(entry, instance):
        return entry.get("driver") == "opencode" and any(
            item.get("name") == "OPENCODE_CONFIG_DIR" and item.get("value") == str(directory.parent / instance)
            for item in entry.get("environment", []))

    settings.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with os.fdopen(os.open(settings.with_suffix(".xur-lock"), os.O_RDWR | os.O_CREAT, 0o600), "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        old = settings.read_text() if settings.exists() else "{}"
        data = json.loads(old)
        instances = data.setdefault("providerInstances", {})
        if identifier in instances and not managed(instances[identifier], identifier):
            raise SetupError("The Xur OpenCode provider ID is already in use in T3.")
        config = json.loads(native.read_text()) if native.exists() else {}
        if models and not catalog["apiKey"]:
            token = key.read_text() if key.is_file() else ""
            if not catalog["keyId"] or not re.fullmatch("xur_" + catalog["keyId"] + "_[a-f0-9]{64}", token):
                return "MissingKey", "OpenCode needs an inference key."
        for legacy in catalog["legacyIds"]:
            if legacy in instances and managed(instances[legacy], legacy):
                instances[legacy]["enabled"] = False

        if models or identifier in instances:
            environment = []
            if models:
                _, _, _, environment = connection_files(directory, catalog["certificate"], catalog["apiKey"])
            custom, entries = [], {}
            for model in models:
                alias = model["id"]
                # Peer-supplied labels are text, never OpenCode {file:...} or {env:...} expressions.
                name = model["name"].replace("{", "(").replace("}", ")")
                custom.append(dict(slug="xur/" + alias, name=name, capabilities=dict(optionDescriptors=[])))
                entries[alias] = dict(name=name, capabilities=dict(tools=True, input=["text"], output=["text"]))
                limit = model["contextTokens"]
                if limit:
                    entries[alias]["limit"] = dict(context=limit, output=min(8192, limit // 4))
            config["policies"] = [dict(action="provider.use", resource="*", effect="deny")]
            config["providers"] = {}
            if entries:
                config["policies"].append(dict(action="provider.use", resource="xur", effect="allow"))
                config["providers"]["xur"] = dict(name="Xur", package="@opencode/ai/providers/openai-compatible",
                    settings=dict(baseURL=catalog["baseUrl"], apiKey="{file:" + str(key) + "}"), models=entries)
            script = home / ".local/share/xur-mcp/server"
            if script.is_file():
                config.setdefault("mcp", {}).setdefault("xur", dict(type="local", command=[str(script)], enabled=True))
            content = json.dumps(config, indent=2) + "\n"
            changed(native, content)
            # T3 watches instance settings. Invalidate its helper even for a context-only change.
            revision = hashlib.sha256((content + catalog["certificate"] + (catalog["keyId"] or "")).encode()).hexdigest()
            environment.extend([dict(name="OPENCODE_CONFIG_DIR", value=str(directory)),
                                dict(name="XUR_MODEL_REVISION", value=revision)])
            instances.setdefault(identifier, {}).update(driver="opencode", displayName="OpenCode · Xur", enabled=bool(entries),
                environment=environment, config=dict(binaryPath=str(executable), customModels=custom))
        if instances and data != json.loads(old):
            if (settings.read_text() if settings.exists() else "{}") != old:
                raise SetupError("T3 settings changed during setup. Retrying.")
            atomic(settings, json.dumps(data, indent=2) + "\n")
    return "Succeeded", "OpenCode model list updated."


def mcp_registration(path, provider, script):
    """Preserve unrelated native configuration; never overwrite another xur MCP."""
    old = path.read_text() if path.exists() else ""
    legacy_script = str(script.with_name("server.py"))
    if provider == "codex":
        import tomllib
        previous = dict(command=str(script), args=[])
        entry = dict(command=str(script), args=[], env=dict(CODEX_MCP_PROTOCOL_VERSION="2026-07-28"))
        existing = tomllib.loads(old).get("mcp_servers", {}).get("xur")
        section = '[mcp_servers.xur]\ncommand = ' + json.dumps(str(script)) + '\nargs = []\nenv = { CODEX_MCP_PROTOCOL_VERSION = "2026-07-28" }\n'
        if existing == entry:
            content = old
        elif existing in (previous, dict(command="python3", args=[legacy_script])):
            content, count = re.subn(r"(?ms)^\[mcp_servers\.xur\]\s*\n.*?(?=^\[|\Z)", lambda _: section, old, count=1)
            if count != 1:
                raise SetupError("Rename the old xur MCP entry before reconnecting.")
        elif existing is not None:
            raise SetupError("The xur MCP entry was changed. Remove or rename it before reconnecting.")
        else:
            content = old + '\n' + section
        tomllib.loads(content)
    else:
        data = json.loads(old or "{}")
        group = "mcpServers" if provider == "claude" else "mcp"
        entry = (dict(type="stdio", command=str(script), args=[]) if provider == "claude"
                 else dict(type="local", command=[str(script)], enabled=True))
        entries = data.setdefault(group, {})
        legacy = (dict(type="stdio", command="python3", args=[legacy_script]) if provider == "claude"
                  else dict(type="local", command=["python3", legacy_script], enabled=True))
        if "xur" in entries and entries["xur"] not in (entry, legacy):
            raise SetupError("The xur MCP entry was changed. Remove or rename it before reconnecting.")
        entries["xur"] = entry
        content = json.dumps(data, indent=2) + "\n"
    if (path.read_text() if path.exists() else "") != old:
        raise SetupError("Harness settings changed during setup. Retry.")
    atomic(path, content)
    if provider == "codex":
        # Codex gates modern stdio discovery on both this feature and the server env.
        # Its native config editor preserves arbitrary existing TOML layouts.
        result = subprocess.run([binary("codex"), "features", "enable", "mcp_2026_07_28"],
                                env=dict(os.environ, CODEX_HOME=str(path.parent.resolve())),
                                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=20)
        if result.returncode != 0:
            raise SetupError("Codex could not enable stateless MCP. Update Codex and reconnect.")


def configure_mcp(connection):
    home = paths()[0]
    directory = home / ".local/share/xur-mcp"
    script = directory / "server"
    # Verify reachability and trust before publishing credentials.
    context = ssl.create_default_context(cadata=connection["certificate"])
    origin = urllib.parse.urlsplit(connection["origin"])
    if origin.scheme != "https" or origin.username or origin.path not in ("", "/") or origin.query or origin.fragment:
        raise SetupError("Open Xur at its HTTPS LAN or Tailscale address.")
    client = http.client.HTTPSConnection(origin.hostname, origin.port or 443, context=context, timeout=10)
    try:
        client.request("GET", "/api/status", headers={"Authorization": "Bearer " + connection["apiKey"]})
        response = client.getresponse()
        # Disabled permissions deliberately deny this key; connectivity is still verified.
        if response.status not in (200, 403):
            raise SetupError("Xur MCP connection could not be verified.")
    finally:
        client.close()
    if not script.is_file():
        raise SetupError("The .NET and MCP installation is not ready. Check T3 workload update logs and retry.")
    mcp_registration(home / ".codex/config.toml", "codex", script)
    mcp_registration(home / ".claude.json", "claude", script)
    opencode = home / ".config/opencode/opencode.json"
    if opencode.with_suffix(".jsonc").exists():
        raise SetupError("Merge the Xur MCP into your OpenCode JSONC configuration before reconnecting.")
    mcp_registration(opencode, "opencode", script)
    # Xur local-model providers have isolated native configurations.
    managed = home / ".config/xur-t3/xur_opencode/opencode.json"
    if managed.is_file():
        mcp_registration(managed, "opencode", script)
    for manifest in (home / ".config/xur-t3").glob("*/connection.json"):
        if manifest == directory / "connection.json":
            continue
        for native, provider in ((manifest.parent / "codex/config.toml", "codex"), (manifest.parent / "opencode.json", "opencode")):
            if native.exists():
                mcp_registration(native, provider, script)
                data = json.loads(manifest.read_text())
                if "files" in data:
                    data["files"][str(native.relative_to(manifest.parent))] = hashlib.sha256(native.read_bytes()).hexdigest()
                    atomic(manifest, json.dumps(data))
    atomic(directory / "connection.json", json.dumps(connection))


def account_status(provider):
    state, message = account(provider)
    identifier = None
    if provider == "codex":
        try:
            identifier = codex_subscription()
        except SetupError as error:
            message += " " + str(error)
    return dict(state=state, message=message, provider=provider, providerInstanceId=identifier)


def local_status(provider):
    if provider not in ("codex", "claude", "opencode"):
        raise SetupError("Unknown local provider.")
    try:
        return account_status(provider)
    except Exception:
        return dict(state="Failed", message="Could not check the local harness.", provider=provider)


def main():
    # The internal catalog may contain every model on several linked hosts.
    payload = json.loads(sys.stdin.buffer.readline(16 * 1024 * 1024 + 1))
    action, provider = payload["action"], payload.get("provider", "")
    if action == "mcp-connect":
        configure_mcp(payload["mcp"])
        emit("Succeeded", "Xur MCP connected. Start a new T3 thread to load its tools.")
    elif action == "statuses":
        from concurrent.futures import ThreadPoolExecutor
        with ThreadPoolExecutor(max_workers=3) as pool:
            print(json.dumps(list(pool.map(local_status, payload["providers"]))), flush=True)
    elif action == "status":
        emit(**account_status(provider))
    elif action == "install":
        install(provider)
    elif action in ("login", "login-browser"):
        authenticate(provider, browser=action == "login-browser")
    elif action == "sync-models":
        emit(*sync_opencode(payload["catalog"]))
    elif action == "connection-status":
        configured = connection_status(payload["model"], provider)
        emit("Configured" if configured else "Missing", "Connection saved." if configured else "Reconnect this model to repair its configuration.")
    elif action == "connect":
        if not Path(binary(provider)).is_file():
            raise SetupError("Install the selected harness first.")
        # Finish before the agent/controller deadline; a timed-out probe must
        # never later install a credential that the controller has revoked.
        def expired(*_):
            raise SetupError("The model compatibility check timed out. Check the workload and retry.")
        signal.signal(signal.SIGALRM, expired)
        signal.alarm(240)
        try:
            emit("Checking", "Checking streaming and a tool-call round trip from T3…")
            probe(payload["model"], provider)
            if select.select([sys.stdin.fileno()], [], [], 0)[0]:
                raise SetupError("Model setup interrupted. Reconnect the model.")
            configure(payload["model"], provider)
        finally:
            signal.alarm(0)
        emit("Succeeded", "Model connected. Refresh provider status in T3 to load the model.")
    else:
        raise SetupError("Unsupported setup action.")


if __name__ == "__main__":
    try:
        main()
    except SetupError as error:
        # Only our own fixed validation messages may reach the browser.
        emit("Failed", str(error))
    except Exception:
        emit("Failed", "Setup could not complete. Check the workload, server address, certificate and network access, then retry.")
