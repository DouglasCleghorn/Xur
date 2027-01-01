# Diagnostics

## Check NVIDIA peer access and GPU Unlock

In the installed manager, open **Settings → P2P and GPU Unlock → Open GPU
checks** and select **Run checks**. Opening the page only reads the GPU
inventory. The tests use temporary CUDA memory and can briefly slow GPU work.
They leave drivers, profiles and boot settings unchanged.

- **Peer access (P2P)** requires two or more NVIDIA GPUs. Choose a cell to
  inspect how the GPU in that row accessed memory on the GPU in that column.
  Each direction must pass four 1 MiB reads and four 1 MiB writes with
  byte-for-byte verification. For four GPUs there are 12 directions. A pair
  can pass over NVLink even when other pairs lack direct access.
- **GPU Unlock** checks BF16 tensor calculations on supported GeForce RTX 30
  and 40 series cards. The marker shows the stock limit of 512 operations per
  streaming multiprocessor per clock cycle. Verification requires correct math
  and a median rate more than 10% above that limit. This measures the effect
  on tensor throughput. It cannot identify which driver or patch produced it.

**Inconclusive** means the test could not establish the result. If GPU
memory is full, retry once workloads finish or unload the active profile
when it is safe to interrupt it. **Unsupported** indicates a direction CUDA
cannot access or a card without a supported BF16 reference. **Failed**
means the data or the calculation was incorrect. Check the driver and
hardware before relying on the affected result.

## Trace a slow page

Open **Diagnostics → OpenTelemetry traces** in the installed manager and choose
**Start capture**. Visit the slow page, then return to Diagnostics and choose
**Stop capture**. You can also leave Diagnostics open in a second tab. Recording
stops automatically after one minute.

The summary lists the eight slowest manager requests, their HTTP status,
the longest related agent or gateway request and time spent waiting to retry.
It also counts commands and native calls for each request and shows the slowest
of each. For example, `nvidia-smi` is a command and `nvmlDeviceGetPowerUsage`
is a native driver call. The download includes background work during capture.
Calls can overlap. If the server time is much shorter than the page load,
check the browser's Network panel for connection setup, transfers and scripts.
For longer-term trends, use **Monitoring → HTTP performance**.

Choose **Download OTLP JSON** to save the trace locally. Capture is off by
default. One capture covers all users on the appliance and stays in memory
until you discard it, restart the manager or reach ten minutes from the start.
Each service keeps up to 2,048 completed spans, including up to 1,536 native
calls. Diagnostics flags missing
services and dropped spans. Review the file before sharing it. It contains
route templates, timings, trace IDs, response codes, native function names and
selected command names. It excludes raw URLs, headers, cookies, bodies, call
arguments and output. Unrecognized commands appear as **Run command**.

In the download, look for **D-Bus** spans for systemd, NetworkManager and
timezone reads, and **Tailscale LocalAPI status** for the local daemon.
If the direct read is unavailable, a command such as `systemctl`, `nmcli`
or `tailscale` can follow it. A command span covers the process and the
time it spends waiting for children. It does not list the commands a
provider runs inside its own container.

Repeated page views can share recent results. The workload display keeps
results for one second, mounted storage for two seconds, and the service
list for up to three seconds. Systemd changes invalidate that list. Updates
and local T3 provider status can reuse results for 15 seconds. Use the
T3 setup refresh button to request a new check. Workload changes, device
release and storage operations verify current state independently.

### Optional collector

To enable **Send to collector**, use `sudo systemctl edit xur-control.service`
and configure an OTLP/HTTP JSON receiver. For a collector on the same machine,
the drop-in can use the following settings.

```ini
[Service]
Environment="OTEL_EXPORTER_OTLP_TRACES_ENDPOINT=http://127.0.0.1:4318/v1/traces"
```

Restart the manager with `sudo systemctl restart xur-control.service` before
starting a capture. The traces endpoint is the full URL. If you set only
`OTEL_EXPORTER_OTLP_ENDPOINT`, Xur appends `/v1/traces`. Use HTTPS for remote
collectors. URLs with credentials, query parameters or fragments are rejected.

Xur sends a completed capture only when you choose **Send to collector**.
The manager sends the same JSON as the download, without browser credentials,
redirects or automatic retries. A failed send leaves the capture available
until it expires. The collector controls retention of its copy.

## Display report

Open **Diagnostics** in the web manager and choose **Download report** (JSON) or **Copy report**. The report
includes the running control/agent bundle IDs, kernel, DRM cards and connectors,
framebuffer devices, display PCI devices, VMBus bindings, and Hyper-V module
availability, device owners, and NVLink topology. The report also includes the
exact output and exit status of these fixed read-only commands:

```text
nvidia-smi --query-gpu=index,pci.bus_id --format=csv,noheader,nounits
nvidia-smi topo -m
nvidia-smi nvlink --status
```

For streaming failures it also records the NVIDIA driver version, UUID/PCI
mapping, and each GPU's `/proc/driver/nvidia/gpus/<PCI>/information` record,
including its actual device minor. GPU index and device minor may differ.
Device owners include the executable path, cgroup, all four process UIDs and
the service, executable and account checks used to exempt NVIDIA's persistence
daemon. A compute context still blocks GPU assignment. These fields explain a
failed exemption without changing ownership policy.

No SSH login is needed. Run collection on the affected machine after updating,
then share the downloaded JSON. A failed command remains visible as a failure;
it is never treated as proof that an NVLink bridge is absent. Each inventoried GPU has the exact card/output checks that decide
whether it appears in the workstation picker.

This distinguishes a missing driver, framebuffer-only display, disconnected
connector, discovery failure, and a client running an older app version. The
report uses fixed read-only probes and includes no login token, kernel command
line, network configuration, user files, or general journal dump. The page does
not reload itself while text is selected. The manager uses HTTPS, including on the LAN; manual selection remains available
when the browser blocks clipboard access.

Authenticated automation can retrieve the same JSON at
`GET /api/diagnostics/display`. Anonymous requests are denied.

Choosing **Workstation** in the profile editor automatically selects the gaming
desktop and shows the GPU field. Choose an existing named workstation to retain
its user and pairing, or **New workstation** to supply a new identity. Manage
those identities on Workstations. If no GPU passes the picker checks, the editor
links directly to Diagnostics.

## System report

Choose **Download system report** in Diagnostics, or request
`GET /api/diagnostics/system` with a manager session or Diagnostics API key.
There is no setting to enable read-only reports, and SSH can remain disabled.

The JSON includes the agent bundle ID, capture time, GPU owners with process
identity checks, and these fixed read-only probes:

```text
journalctl --boot --no-pager --output=short-monotonic --lines=2000
journalctl --boot --dmesg --no-pager --priority=warning --lines=200
systemctl --failed --type=service --output=json --no-pager
systemctl show nvidia-persistenced.service --property=MainPID,ExecStart,User,Group,ActiveState,Result,FragmentPath
```

Each command has a ten-second deadline; output is limited to 256 KiB and marked
when truncated. Exit codes, unavailable probes and GPU observation failures
remain visible. Only one system report collects at a time. Collection may take
about a minute, depending on GPU probes. Arbitrary commands and paths are not
accepted through this API.

System journals may include account names, paths and details from other services.
Recognized credentials are redacted, but review the report before sharing it.

## Diagnostic SSH

Basic installs leave SSH disabled. For troubleshooting that needs an interactive
shell, open **Settings → Diagnostic SSH**, choose **Enabled for troubleshooting**,
paste one to eight distinct Ed25519 public keys and save. This is discouraged for
normal use: anyone with an authorized private key receives unrestricted root
access. Use it temporarily with someone you trust.

Connect to the server as `root` on port `22` using the matching private key, for
example `ssh -i /path/to/key root@xur-host.your-tailnet.ts.net`. Verify the host key
through a trusted channel first. Paste only public keys in Settings; passwords,
private keys, key options and other key types are rejected. Password login,
forwarding and alternative authorized-key sources are disabled.
The diagnostic listener uses an isolated configuration, so ordinary SSH `Match`
rules cannot grant additional access. The server's existing host keys are used.

Saving Enabled replaces the authorized keys. Choose **Disabled** and save to
revoke new logins and stop existing diagnostic sessions. Authorization and the
service override live under `/run`; an agent restart or reboot disables access.
Xur opens a runtime firewall port when needed and removes its own opening when
disabled. Existing firewall openings remain in place. Network and tailnet access
rules still apply.

An already active ordinary SSH service or socket is preserved; Xur refuses to
replace it with diagnostic SSH. Check Settings and application logs if a change
fails. The read-only status endpoint is `GET /api/diagnostics/ssh`. API keys of
every scope are prevented from changing this setting; it requires a manager's
Settings form with its CSRF token.

## Game rendering

A running workstation has a **Graphics report** link. It runs `vulkaninfo --summary`
and, when Xwayland publishes DISPLAY, `glxinfo -B` as the workstation user inside
that user's device-restricted slice. It also reports graphics package versions and
architectures, device policy, and an allowlisted set of graphics environment
variables. No full environment, game files or authentication tokens are collected.
The authenticated read-only endpoint is `/api/workstations/<id>/graphics`.
A failed or timed-out probe remains visible in the report; it is not a passing
rendering test. A successful 64-bit host probe does not verify the 32-bit Steam
runtime or game compatibility.

For a game that exits or renders a blank screen, use the Steam Launch Option
`PROTON_LOG=1 %command%`, reproduce once, then remove it. Review and share the
`steam-<appid>.log` in the workstation user's home alongside the graphics report.
See [Valve's Proton logging instructions](https://github.com/ValveSoftware/Proton/wiki/Proton-FAQ).

Workstation launch configuration explicitly selects NVIDIA's GLX vendor. Mesa
workstations select their GPU by PCI identity using DRI_PRIME. Device restrictions
continue to enforce assigned GPU access. No NVIDIA Vulkan selection is guessed
from card names or runtime indices; several cards can have identical names.
The owner subsequently confirmed that game rendering, Moonlight input and sound
worked on the RTX 3090. This does not establish compatibility for every game or
multi-workstation configuration. For a new regression, collect fresh reports and
download the Proton log through **Storage manager → Files → Workstation files**; see [Files](files.md).
