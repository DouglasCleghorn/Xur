# Updates

The online installer installs the upstream Bazzite KDE Desktop NVIDIA-open image
directly from `ghcr.io/ublue-os/bazzite-nvidia-open:stable` and enforces the
upstream signature policy. The ISO contains a separate Fedora
live environment and Xur, without an embedded Bazzite OS payload. Internet access
is required. `os/bootc/upstream-lock.json` is a historical reference, not the
version selector for new online installations.

Installed OS updates use the same upstream Bazzite channel. No Xur-derived OS
image is published or required. Xur's Stable/Nightly application channel does not
change the Bazzite channel. See [online installer](../architecture/online-installer.md).

## Operating system

The installed web manager has an Updates page. The terminal menu has OS updates,
and System.CommandLine exposes `xur updates status --json`, `check`, `stage`,
`rollback`, `enable`, `disable`, and `skip`. `xur updates schedule` opens the
same schedule editor as the console's OS updates menu.

Both interfaces use typed agent operations on the private Unix socket. Browser
mutations require authentication and CSRF protection; bearer API clients use
`GET /api/updates` and `POST /api/updates` with an action from the command list.
The browser cannot supply an image reference or arbitrary shell command.

**Running** identifies the deployment in use. **Available** means a check found
an update. Choose **Stage update** to prepare the signed Bazzite image. Wait for
**Next boot** before rebooting. If staging fails, expand **Update log** and
address the error before choosing **Retry staging**. Rebooting alone cannot
apply an image that failed to stage. **Last combined update** records the
outcome of Update all, even if the boot order has since changed.
If **Running** and **Next boot** use the same image digest, local packages or
boot settings can still differ. The page identifies these local changes.

The Blazor Server view refreshes status and logs in place and keeps unsaved
schedule edits. **Reboot to finish** asks for confirmation, then uses the
existing reconnect page and retains the session signing key. **Image and
rollback** shows the image origin, digest and previous deployment. Rolling
back the OS leaves application data intact. A pending deployment is never
replaced automatically.

A persistent `xur-os-update.timer` runs the native scheduler every minute,
independently of the manager and Agent. It fetches directly from Bazzite's upstream
registry. It needs neither Xur's GitHub repository nor a Xur server. The first
timer tick occurs a minute after startup; update checks run only before a
scheduled window. Automatic staging is on by default, scheduled for **Sunday
at 03:00 in the server timezone**, with **15 minutes of advance notice**.
Existing installations keep their saved On/Paused setting and any saved
schedule. Installations without a saved schedule use this Sunday default.

Set the time, days and 5–120 minutes of advance notice under **Updates →
Automatic OS updates → Edit schedule**, or **Console → System → Updates → Operating system →
Set automatic update schedule**. Saving a schedule preserves On/Paused.
Turning off automatic updates cancels an announced window and disables future windows.
Reboot remains an explicit operator action.

Before each window the host checks whether a newer OS deployment is available.
When an update is available, Xur shows a banner throughout the web manager,
a notice on the physical or serial console and a Plasma notification on each
running workstation. The banner appears in the initial page HTML. Visible tabs
share a server-side notice check every five seconds. Hidden tabs resume when
you return. **Skip this window** cancels that one
window for the whole host and leaves the recurring schedule enabled. On the
console, choose **System → Updates → Skip this window**. The CLI equivalent is
`xur updates skip`. Workstation notifications run as the desktop user inside
their existing device-restricted slice; their Skip action grants no administrator
credentials or general management access.

A late or slow availability check leaves the full configured notice period
before staging. Skips survive service restarts and reboot. A missed window is
not staged later without notice; the next scheduled window is used. The timer
allows up to two minutes of dispatch delay for an already announced window.
Changing the schedule cancels its old announcement. Queued deployments are
never replaced automatically, and staging failures retain the operation log.

The authenticated API uses the existing `POST /api/updates` route:

```json
{"action":"schedule","schedule":{"time":"03:00","days":[6],"warningMinutes":15}}
```

Days are Monday=0 through Sunday=6. `GET /api/updates` includes `schedule`,
`timezone`, `nextWindow`, and the current `window` when one is announced. Times
in window status are Unix seconds. Send `{"action":"skip","windowId":"…"}`
with that window's ID; an expired or changed ID is rejected. Browser forms keep
the existing authentication and CSRF protection.

Home's Reboot control remains available during profile changes, failed operations
and unavailable update status. Confirming reboot interrupts running workloads and
unsaved workstation work. Installation, OS staging and OS rollback temporarily
block power actions; the manager shows the reason instead of entering the reboot
waiting page. Update checks and a completed, queued deployment do not block reboot.

Bazzite's hardware-setup service keeps its device fixes. Its service-specific
PATH defers the pinned script's final reboot command, leaving any staged kernel
arguments visible in Xur's pending-deployment state. The installer supplies
Bazzite's common Bluetooth argument up front to avoid an unnecessary first-boot
deployment on ordinary desktop hardware. This integration must be rechecked
when upstream changes that script.

The installer masks Bazzite's competing `uupd.timer` and bootc's auto-apply timer
so they cannot bypass Xur's pause or trigger competing update operations. The
installed scheduler invokes the bundled native `xurutil` OS updater for checks
and staging. The updater serializes operations with a file lock, keeps a durable
receipt and reads the actual boot order after each change. Systemd launches the
native executable directly so it can enter the installer SELinux domain and
apply new file labels while enforcement stays on. A transient service keeps
power actions blocked during deployment writes even if the caller disconnects.
The service sends progress to the system journal. Xur reads the units for the
current operation and saves the end of the log for review after reboot.

For ordinary images Xur enforces the signature policy with `bootc switch`,
then runs `bootc upgrade` if the switch left the boot order unchanged. For
deployments with local RPMs or a regenerated initramfs, bootc can omit the
image. Xur matches the OSTree checksum, deployment serial, stateroot and boot
role in `rpm-ostree status --json`. It checks the signed stable origin and
manifest digest before using `rpm-ostree upgrade` to preserve local changes.
A cached diff can report an available version without a target digest.
When a layered system returns no diff, Xur checks the stable image digest
with `skopeo inspect`. The result applies only to the running base image.
Viewing status uses the saved result without contacting the registry. Staging
continues to use the signed origin verified on the host.

When Xur cannot verify the running image, the OS release label is displayed
if available and deployment changes are blocked. The API reports the reason
in `problem`. If an available update fails to produce a staged deployment, both
the OS update and Update all report the failure.

The OS update includes upstream kernel, NVIDIA driver and desktop components.
It does not update the selected Xur application bundle or selected model
weights. Model engines check for their latest image at container start. Graphics and compute compatibility can change with upstream driver
updates; previous OS deployment rollback remains available. Automatic failed
boot recovery is not claimed by Xur.

### Space for boot images

New installations reserve 2 GiB for `/boot`. Updates leave existing partitions
at their original size. **Low boot space** shows the available space and an
estimate based on the largest installed kernel and initramfs plus room for boot
entries. A locally rebuilt driver can make an initramfs much larger. If space
is low with an update already queued, review the boot storage before rebooting.

With automatic updates enabled, the OS timer checks for a redundant rollback
after a healthy boot. Xur also checks before manual and scheduled staging,
including **Update all**. Viewing status and checking for updates never
remove a deployment. If space is low, Xur requires a verified running system,
at least one pinned rollback and exactly one unpinned rollback on the same
signed channel. It skips cleanup if another transaction, a queued deployment,
a rollback request or an ambiguous boot layout makes removal unsafe.

Xur saves the unpinned commit under the rotating OSTree ref
`xur/boot-cleanup` on the system drive. This keeps one recovery commit
without copying private configuration or adding a boot menu entry. Xur
rechecks the boot order, runs [rpm-ostree cleanup --rollback](https://github.com/coreos/rpm-ostree/blob/main/man/rpm-ostree.xml#L613-L642)
and verifies the retained deployments, recovery ref and space gained.
The pinned rollback stays in the boot menu. Check **Update log** for staging
or `journalctl -u xur-os-update.service` for background cleanup. If there
is no safe candidate, Xur leaves the existing deployments in place and the
native updater handles space during the upgrade.

## Application packaging and GitHub

The installer seeds a versioned bundle under `/var/lib/xur/app/releases`, with
`current` selecting the installed version. It includes the control application,
agent, gateway, catalog and host integration scripts. Each bundle has a content
manifest and host ABI version. Persistent systemd units in `/etc` start these
services after boot; local SELinux mappings cover their executable paths.

`python3 eng/build-app-bundle.py` produces `dist/xur-app-x86_64.tar.gz` and its
checksum without building an OS image. **Build and publish release** builds and
checks application candidates on `main` and `release`; Nightly publishes
automatically and Stable requires maintainer approval. A manual dispatch with
`build_iso` builds media in an isolated Fedora VM on a disposable GitHub-hosted
Ubuntu runner. It publishes a separate installer release after inspection and
the matching app publication.
Neither path participates in installed OS updates. See
[installer release automation](../development/installer-releases.md).

Signed application download, activation and rollback are implemented separately
from OS updates. Public GitHub releases are the default source; select a channel
in **Settings → Update channel**. Local build testing accepts a development
server address and its signing public key. The terminal menu and authenticated
API expose the same operations. The updater drains requests, preserves running workloads, and has
health-check rollback and interrupted-activation recovery. Schema 1 bundles
are supported; incompatible schema changes are rejected until an explicit
migration is supplied. See [Application updates](application-updates.md) for
server setup, publishing, APIs and tests.

Model engines update independently at container start. Updating Xur does not
restart running models.

References:
- https://docs.bazzite.gg/General/FAQ/
- https://bootc.dev/bootc/upgrades.html

## Tools and engines

The web Updates page lists the latest upstream channels for llama.cpp (CPU,
CUDA, ROCm and Vulkan), QEngine, vLLM and vLLM-Omni, plus the bundled Sunshine version.
Engine images show whether the channel has been downloaded locally. Every model
start checks upstream and pulls the current image, including previously saved
selections. Changed images recreate stopped containers while preserving their
model-cache volumes; running models continue until their next start. Download
failures use the newest compatible locally downloaded image and record a warning
in workload logs. Models in the loaded profile automatically restart after an
exit or reboot, checking for latest each time and refreshing their gateway port
once healthy. If Podman reports missing NVIDIA device numbers after a driver
change, Xur recreates the affected stopped model container on start to refresh
its GPU mappings. An intentional unload keeps models stopped. Xur update buttons
use the application bundle lifecycle and do not restart running streams.

Tailscale, Podman, Plasma, Mesa, the running kernel and NVIDIA driver report host
versions and use the OS update lifecycle. Their buttons check or stage the whole
OS deployment. A reboot activates it. Missing tools are shown as unavailable or
not installed rather than given a build-time version.

## Automatic storage maintenance

On installed appliances, `xur-storage-maintenance.timer` runs daily, with a
random delay of up to 30 minutes. A missed run catches up after boot. It removes
abandoned application downloads and obsolete installed bundles older than seven
days. It keeps the active and rollback bundles, and defers application cleanup
while an update holds the lock or recovery is pending.

The same service runs Podman's dangling-image prune with a seven-day image
creation-age filter. Before pruning, Xur tags locally available immutable image
references in its catalog, saved profiles, and persisted workloads. If this
inventory fails, image cleanup is skipped. Newly prepared custom containers
also receive a local tag. Tagged images, images in use by containers, and
volumes are retained. The job leaves application data, telemetry, benchmarks,
recordings and journals in place.

Use `systemctl list-timers xur-storage-maintenance.timer` to see the next run
and `journalctl -u xur-storage-maintenance.service` to see removals or errors.
Use `systemctl disable --now xur-storage-maintenance.timer` to turn it off.
