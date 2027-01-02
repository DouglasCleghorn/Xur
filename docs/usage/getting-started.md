# Getting started with Xur

Xur manages a Bazzite host through HTTPS. Its profiles describe what should run,
which GPUs each workload owns, and which workstation users and peripherals to use.
Home is the control panel; Monitoring contains resource and network details.

## Install and sign in

Follow [Installation](install.md) to create and boot UEFI media. The online
installer requires Internet access and a target disk of at least 64 GiB. Use **Setup and installation** in the console to save the server name, configure
networking, review a disk and confirm **Yes** to erase it. This destroys existing
data on that disk. Reboot when installation completes; saved Wi-Fi persists.

Open the console's `https://<host>:8443` address, accept its self-signed certificate,
after booting the installed system, and enter the console setup code. Create the
required administrator account in your browser. Use Chrome's suggested password
or your password manager and save it. Future logins use this account; the token
is disabled after signup. Web management and Tailscale are unavailable on live media.

Your browser remembers sign-in across browser restarts, machine reboots and
updates. Sign out or clearing site cookies ends that browser's sign-in. Browser
cookie limits can also require login after prolonged inactivity.

If Chrome or Safari does not offer to save your password, check that password
saving is enabled and this address is not excluded. A certificate warning can
disable password saving even after you click through it. Use the trusted Tailscale
HTTPS address or a machine certificate trusted by your browser. You can also add
the address, username and password directly in your browser's password manager.

For remote access, open **Tailscale**, authorize the machine, and finish its setup.
Use the displayed `https://<machine>.<tailnet>.ts.net/` address. Keep credentials
and setup QR codes out of screenshots and issue reports.

Allow **TCP 443** and **UDP 443** from your management devices to Xur in the
tailnet policy. Serve handles the first HTTPS request over TCP. Once the node
certificate is ready, compatible clients can switch to HTTP/3 over UDP at the
same address. No router port forwarding is needed. To check the connection,
reload the page and look for `h3` in the browser's Network protocol column.
If a firewall rejects UDP, some clients report the first upgrade failure.
Retry the page over TCP or select HTTP/2 in your API client.

## Create your first profile

1. Open **Profiles → Create profile**, name it, and add workloads.
2. Choose a workload type, recipe and GPUs. Check VRAM capacity and any NVLink hints
   on the GPU page. Each GPU belongs to one workload at a time.
3. Save, return to **Home**, select the profile preview, and load it. You can also
   use **Switch profile** or **Ctrl + Alt + P** to open the profile picker.
4. Watch each action. Independent workloads start in parallel. Failed actions have
   their own errors; successful siblings remain available. **Resume** retries
   unfinished actions. **Cancel change** stops queued work and lets claimed actions
   finish; it does not undo actions that already completed.

Profiles retain selected model revisions and launch settings. Each model start
checks for the latest engine image; a failed pull can use a compatible local
image. Running engines keep their current image until restarted. Loading a large
model for the first time can take substantially longer while downloading and
warming up. See [model updates and automatic recovery](model-catalog.md).

## Workstations, USB and sound

Give each desktop a named workstation identity and a distinct Unix user and GPU.
Choose a persistent user to keep Steam logins, games and home files. Temporary
users are disposable. Reuse the same named workstation in other profiles to keep
its Moonlight pairing; changing its GPU restarts that desktop.

Select USB devices individually or assign a hub with its supported descendants.
A unique serial is the most portable identity. Without one, selection follows a
physical controller/port path; moving ports can require reassignment. Raw USB
storage/controller passthrough is not part of this feature.

Choose one primary workstation for unassigned input and built-in audio. USB audio
and display audio follow their workstation assignments. See the
[multiseat design and validation limits](../architecture/multiple-workstations.md)
before relying on isolation between multiple people.

A connected screen is optional. Disconnected GPUs show **No display detected.**
The workstation can create a virtual monitor for streaming. In **Workstations**,
select **Open desktop** to connect from your browser when streaming is ready.
For a native client, follow **Connect with the Moonlight app**. Streaming requires
encryption. Use the graphics report and workstation logs for capture, encoding or
input failures.

## Models and client endpoints

Use the model selectors in a profile to choose a compatible recipe and GPU set.
Add an HF token in **Settings** when required by the model repository, and obtain
any necessary repository access from its publisher. **Storage manager → Models** lists local model
locations and can search attached storage. Downloads stay on disk between reboots.

After a model becomes ready, open **LLM endpoints**:

- Copy its **Base URL** into an OpenAI-compatible client.
- Create a **Testing** key under **Settings → API keys** and use it as the API key.
- Open **Model list** to find the exact served model ID.
- Use the Tailscale HTTPS address when the client is on another network.

Only running language models with published routes are shown. A running container
alone does not establish endpoint readiness. If the page is empty, check the
profile operation and workload logs. **Model lab** provides test chat and saved
benchmarks, including model identity, running workloads, results and sampled VRAM.
For MiniMax H3, open [Model lab → Video](model-lab.md#video) to generate
clips with sound and browse saved results.

## Files, storage and time

Open **Storage manager → Files**. Choose **Storage files** for mounts or
**Workstation files** for home folders. Both use the same grid and breadcrumb navigation, with search, filters,
streamed downloads, rename/move and confirmed deletion. Folder sizes are cached;
directory listings refresh on navigation. See [Files](files.md) before moving or
deleting data. The [Storage manager](storage.md) also has tabs for drive usage,
moving files without changing profiles, download locations, shares and SSD TRIM.

For Wi-Fi or wired IP changes after installation, open
**Settings → Manage Wi-Fi and IP settings**. See
[network settings](answer-file.md#change-networking-after-boot) for Wi-Fi scans,
supported security types and confirmation of wired IP changes.

In **Settings**, save HF credentials, choose manual or automatic timezone, and
configure NTP. Automatic timezone uses the server's public IP, with a refresh
button and a retained previous zone on lookup failure. New NTP settings prefer
Cloudflare. See [timezone and NTP](timezone.md) for workload reload behavior.

## Keep the server up to date

**Update All** checks the OS and Xur application. These have separate lifecycles:

- **Xur application:** a signed app bundle; activation briefly reconnects the web
  manager and preserves independently running workloads.
- **Operating system:** Bazzite kernel, drivers and desktop components; download
  and staging happen before reboot. A pending deployment banner means reboot is
  required. Reboot interrupts workloads.

An available version is not necessarily staged. Check the operation result and
pending deployment on **Updates**. OS rollback queues the previous deployment;
application rollback selects the previous app bundle. Neither rolls back your
personal files. Download a configuration backup from **Settings** before major
changes; it is not a backup of models, games or home directories.

For custom builds, enable **Settings → Update channel → Local build testing** and configure the
local repository. Signed GitHub releases remain the normal distribution path.
See [application updates](application-updates.md) and [OS updates](updates.md).

For static addresses or a bootstrap code supplied on USB, see
[answer YAML and network settings](answer-file.md). Disk approval remains required.
