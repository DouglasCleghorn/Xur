# Storage manager

Open **Storage manager** from the sidebar, or **More → Storage manager** on a
phone. The tabs share one navigation bar. You can bookmark a tab or use the
browser’s Back and Forward buttons.

| Tab | What you can do |
| --- | --- |
| **Overview** | Compare local drives and network shares, find low space and check folder or container volume usage under **Categories**. |
| **Files** | [Browse and download files](files.md) on a mounted disk or in a workstation home. |
| **Models** | [Find downloaded models](workstations-and-models.md), scan attached storage, [move an external model into Xur](workstations-and-models.md#move-an-external-model-into-xur) or delete a copy. |
| **Move files** | [Move selected models or workspace items](#move-selected-items) between drives while keeping profile paths stable. |
| **Disks** | Inspect filesystems, mount points and drive wear. |
| **SSD TRIM** | [Check the schedule](#ssd-trim) or run TRIM on an eligible SSD. |
| **Shares** | Connect to a network share or share a local folder over SMB. |
| **Defaults** | Choose the default drive, override it for models or Unsloth, or [move container storage](#move-container-storage) separately. |

## Storage usage

The top bar in **Overview** combines local mounted filesystems. Each color shows how much
space one drive uses. Stripes show free space. Gray marks space reserved by
the filesystem. Select a colored segment to find its drive in the list.

When you have saved shares, **All storage** lists them below the local drives.
The top bar keeps local totals separate because shares can use the same disk.
Sorting and **Low space** apply to both lists. Select a mounted share to browse
its files or **Manage shares** to connect a saved folder.

**All drives** (or **All storage**) starts with the fullest drives. Each row shows the percentage
used on that drive and how much space is available. Sort by free space to
find a destination, or choose **Low space** to see drives below 10% available.
Select a drive name to browse it in **Files**. When another drive is available,
select a usage bar to see items you can move off that drive. The **Review files**
shortcut does the same for a low-space drive. The same drive colors appear
beside the items and in the move preview.

**Categories** shows the full folder breakdown and persistent volumes.
Expand **Locations** to open a folder in **Files**.

## Review downtime

Storage moves take the active profile and enabled Persisted Compute services
offline. The review lists the profile, its workloads and services such as
T3 Code. Save your work first. A restart can interrupt terminals, training
jobs and active requests. Select **Stop these workloads and restart them
after the move** to let Xur handle downtime, or cancel to leave everything
running. Changing the destination clears your choice.

Xur tries to restore the services and the same saved profile even if copying
fails. Auto-run settings stay in effect. Services you switch off stay off,
and services that already exhausted their retries stay stopped. If a restart
fails, check the named service or profile and the selected drive before
retrying. The copy may already have succeeded.

## Move selected items

1. On **Move files**, choose **All items**, **Library** or **Workspace**.
   Search by item or saved profile name, or filter by drive. The biggest
   items appear first. Expand a file count to see
   the current paths. **No direct match** means no saved recipe explicitly
   references that item. Other tools can still use it.
2. Choose **Move** for one item or select up to 128 and choose **Move selected**.
   **Select visible** includes all matching results, even those below the screen.
   Changing filters preserves your selections. If a filter hides selected
   items, use **Show all** to review them or **Clear selection** to start over.
   Choose the system disk or another mounted, writable ext4 or XFS data drive
   larger than 20 GiB. A batch needs a destination different from all its sources.
3. Check the source, destination and estimated free space, then
   [review downtime](#review-downtime). Xur requires an additional 10 GiB
   or 10% of the selection size, whichever is greater.
   If the active profile has newer saved edits,
   load the saved version or unload it first.
4. Confirm the move. Xur unloads the active profile, copies the selection and
   verifies every file before switching the entire batch. **Only then does Xur
   remove the verified source files.** It reloads the same saved profile without
   editing its recipes. You can close the browser and return to **Move files**
   for status.

The list covers local top-level files and folders in the model library and
Unsloth workspace, including datasets, archives and training outputs. A Hugging
Face repository moves with its blobs and revisions. Linked GGUF files and
snapshots move together and count once. Sizes here use file lengths, so actual
space recovered can vary with sparse files, shared blocks and other hard links.
Prefer moving a folder for files an application replaces by renaming, since a
separately mounted file cannot itself be renamed in the container.

Hidden files at the top level, incomplete downloads, engine-managed internals,
network libraries and arbitrary host folders are excluded. Xur skips unsafe
links, nested mounts and special files. Xur checks previously moved items first.
Use **Refresh usage** after changing files or reconnecting a drive. At startup
and on manual refresh, Xur tries to remount the local drives it already uses.
A missing selected drive blocks dependent
workloads. Xur keeps the saved locations until the drive returns.

If copying or verification fails, the previous locations stay selected and Xur
tries to reload the profile. Inspect any partial destination before retrying.
If the control service restarts, it waits for the agent to finish the existing
job and checks the saved profile revision before reloading. It never starts a
second copy. If the result is uncertain, check **Move files** and **Profiles**
before retrying. Interrupted cleanup can leave original files
behind. Check the selected locations before removing any leftovers.

## Move container storage

Use **Storage manager → Defaults → Container storage**. The **Move container
storage** links on **Containers** and under **Overview → Categories → Persistent
volumes** open the same setting. It is independent of the default data drive.

The move includes the server's rootful Podman images, writable layers and named
volumes. That includes T3 Code's home, engine caches and any Unsloth data still
in those volumes. Host folders mounted into containers, the model library and
separately placed workspaces stay where they are. The review measures the whole
store, including caches counted under **Models** in Categories.

1. Finish image builds and stop any containers running outside Xur. Leave the server
   on and avoid running Podman commands during the move.
2. Select a mounted, writable local ext4 or XFS drive larger than 20 GiB.
   You can also move back to the system disk. SMB shares cannot host the
   Podman store.
3. Select **Review change**. Check the destination, [shared drive
   protection](#shared-drive-protection) if offered, and [downtime](#review-downtime).
   Xur reserves the larger of 10 GiB or 10% of the measured size for working
   space. Confirm the move.
4. Xur unloads the active profile, copies and verifies contents and metadata,
   and checks that Podman can open the new store. It **removes the original
   store** after those checks and restores the services and profile. You can
   close the tab.

Xur uses `rsync` and keeps Podman's standard overlay store at
`/var/lib/containers/storage` through a bind mount. Keep the drive connected
at startup. If the drive is missing, Podman stays unavailable so an empty
store cannot replace your data. Reconnect the drive and select **Refresh
usage**. After an interruption, check the selected drive and the last move
report before inspecting leftover copies.

### Shared drive protection

Xur checks the drive root and existing Xur folders during review and again
at confirmation. This includes write access granted by a Linux access control
list (ACL). Even a private `xur` folder could be renamed by other users
if they can write to the drive root.

On a shared drive owned by root, Xur can offer **Protect this drive before
moving**. Check the path and permission change shown in the review. When you
confirm, Xur adds the Linux sticky bit to the drive root, for example changing
`0777` to `1777`. Users keep their access to create files. Only root and each
item's owner can rename or delete that item at the top level. This applies to
all top-level entries on the drive. Choose another drive if users need to
remove each other's entries.

Xur verifies this change before stopping workloads. Protection stays on even
if the move fails or you later move the store elsewhere. Review alone makes
no changes. Xur never changes ownership or permissions inside the drive to
repair an unsafe folder. If review identifies an unsafe owner, nested mount,
link or writable Xur folder, inspect that path or choose another drive.

## Drive and folder details

On **Disks**, filter by **Mounted** or **Unmounted** and search for a disk,
filesystem or mount path. Expand additional mounts and select a path to open
it in **Files**. On a phone, space and endurance appear beneath the disk name.
Each shared filesystem appears once with its backing disks. One disk may
appear on several rows. Available space may exclude reserved blocks.

Folder categories cover the Xur model store, container/engine storage (including
model caches inside containers), user homes, application versions, logs, and Xur
settings/state. These are allocated-block measurements, not download sizes. Shared
data, snapshots, filesystem metadata and other OS files mean these categories are
not an exact partition of total filesystem usage. Hardlinked model files are
counted once within the model category. Directory scans do not follow symlinks or
cross filesystem boundaries; separate filesystems still appear in the table.

Disk metadata and endurance are sampled by the privileged agent every five
minutes, even with no viewers, and stored in local VictoriaMetrics. Page requests
reuse this cache; folder and volume size scans remain on demand. Opening the page immediately returns the last snapshot
while a new scan runs. Refresh usage requests a scan without starting concurrent
scans. The page receives scan updates from the manager and keeps disclosure
panels open until the operator closes them. Errors are shown as unavailable, never as an invented zero.
Background usage scans do not mount drives or change any files.

Authenticated clients can read `GET /api/storage/usage` and request a scan with
`POST /api/storage/usage/refresh`. To review an item move, send `group` set to
`items`, the inventory IDs in `items`, the destination UUID or `system` in
`destination`, and `removeSource` set to true to `POST /api/storage/moves/preview`.
For the whole Podman store, use `group` set to `containers`, omit `items` and
provide the same destination and removal fields.
Review the returned `profile`, `workloads` and `services`. Submit the returned
`request` and `digest` to `POST /api/storage/moves`. If a profile or service
is listed, include `"stopAndRestart": true` alongside those fields only after
approval. If `estimate.protection` is present, review its `path`, `currentMode`
and `protectedMode`. Include `"protectDrive": true` only with separate approval
for that change. Drive protection and workload interruption require independent
consent. A change to the shared drive, permissions, profile or service selection
requires a fresh review.
Follow `GET /api/storage/moves` for profile, service and move
progress and `GET /api/storage/locations` for the last recorded agent job.
Cookie mutations require CSRF protection. Bearer keys require a scope that
allows the operation. Installer mode disables these endpoints.

## Model downloads and shared caches

**Models** lists the largest locations first. You can sort by name or format
and search by model, format, source or path. **Movable** appears when Xur
finds items that can move together. Select **Change drive** to open the
corresponding item on **Move files**. Check the whole item before confirming,
especially when a repository contains multiple revisions.

**Model download storage** on the **Models** tab and in the profile editor selects the model
library before a profile downloads its models. The choice applies to all profiles.
Choose the system disk, a local data drive, or a writable SMB connection configured
under **Storage manager → Shares**. Read-only connections cannot receive downloads.
On **Defaults**, **Current location** shows the drive in use, including when
the library or workspace inherits the default. Choose a destination and
select **Review change**. Changing the default affects groups that follow it.
Separate destinations stay in effect. These changes copy and verify whole
groups, **keep the originals** and reload the active profile. Individually
moved items stay on their chosen drives until you move them again.
The profile editor opens the download location picker above the workloads and
preserves your edits when a move finishes. The same
[downtime review](#review-downtime) applies here.

Studio and vLLM share a Hugging Face cache inside the selected library. Studio's
container path is `/shared-models/huggingface`; vLLM uses
`/root/.cache/huggingface`. Xur also reuses Studio's GGUF cache blobs after checking
the exact requested SHA-256 and size. Formats and checkpoint revisions must still
match the selected runtime. Existing private caches remain in place; no files are
automatically removed or imported. Studio datasets, settings and training outputs
continue to use their own persistent local storage.

Network storage is reconnected and its server/share identity checked before use.
A missing, offline or read-only share blocks startup without falling back to the
system disk. Selected storage connections cannot be disconnected or removed until
the library has moved elsewhere. SMB connections support Hugging Face cache links
through `mfsymlinks`; reconnect older connections to apply that mount option.
Snapshots use verified copies if the server does not support hard links, requiring
additional space. Local migrations preserve Unix metadata; SMB migrations verify
names, file lengths, link targets and every file's contents using the share's
configured UID/GID and permissions.

Storage folder and mount paths are links to **Files → Storage files**. Links select
the most specific mounted filesystem and open the requested folder; unavailable
storage is reported instead of opening an unrelated directory.

## Write endurance remaining

The disk table shows the SMART estimate of remaining write endurance when
reported. Percent remaining is `max(0, 100 - percentage used)`; this is a wear
indicator, not a prediction of failure or a guarantee of data integrity. Missing
readings are omitted from the table, not displayed as zero. Available spare blocks and free
filesystem space are not used as endurance measurements.

Remaining bytes are displayed in humanized binary units only if explicitly
reported by the drive. Standard SMART wear readings do not provide this value,
so only the percentage is shown. A disk with no reported endurance has a blank
endurance cell. Xur does
not extrapolate bytes from lifetime writes and wear, consult a model/TBW lookup,
or substitute a lifetime endurance rating for a remaining budget.

The agent reads the host's `smartctl` JSON during its existing five-minute cached
scan, with a 15-second per-device timeout. No SMART tests or writes are started;
rotating or unidentified media are skipped. Supported SSD queries include a
standby check. Unsupported bridges, a missing tool, and failed reads remain
available in the API without preventing filesystem usage from loading. This is a current
snapshot in the UI; full-resolution disk capacity, filesystem used/available
space and reported endurance are retained in VictoriaMetrics. Missing endurance
values are omitted from history too. The existing RAM buffer handles write
outages. Storage manager shows an alert for failures and dropped samples.

Smartmontools 7.5 supplies normalized ATA/SCSI/NVMe endurance fields; standard
NVMe and SCSI fields from older versions are also supported. ATA vendor attribute
IDs are not interpreted independently. See the upstream
[NVMe JSON fields](https://github.com/smartmontools/smartmontools/blob/main/src/nvmeprint.cpp)
and [normalized ATA fields](https://github.com/smartmontools/smartmontools/blob/main/src/ataprint.cpp).

## SSD TRIM

The **SSD TRIM** tab shows the schedule, the next run and the last scheduled
run when reported. Each row shows a mount, discard support and the latest
manual result. **Refresh status** reads the current state. Expand **Device
path** for the full device name or **Scheduled TRIM** for the raw timer and
service details.
**Trim SSD** starts a manual operation for an eligible mount. The result appears
on the same tab. Read-only and unsupported mounts have no manual action.

TRIM returns unused filesystem blocks to the device. It does not delete files or
increase filesystem free space. Actual support is checked when the operation
runs; a failed operation remains visible. Long device and subvolume paths wrap
within the page.

For file navigation, compressed downloads, moves and deletion, use [Files](files.md).
Its folder-size cache is separate from Storage's five-minute category snapshot;
refresh the relevant view when comparing measurements. Neither is a sum that can
replace the filesystem's capacity/available-space figures.

## Log compression and SSD writes

Xur enables native zstd compression for systemd journal logs. Eligible journal
data objects (at least 128 bytes, including their field name) are compressed in memory
before writing. Short or incompressible records can remain uncompressed, and
journal metadata still requires writes. Logs stay readable through `journalctl`
and Xur's diagnostics. This covers services and containers that log to the journal;
ordinary text logs, including logs written inside containers, are separate.

New installs receive these defaults from the selected app bundle. On an installed
host, the agent installs them on its first startup with the updated bundle, restarts
journald, and rotates once to start journal files with the selected codec. Old
journals are retained without rewriting or recompression. Later agent starts do
not rewrite configuration or restart journald unless configuration changes or a
previous activation failed. A failure is logged and retried on the next agent start.

The defaults are `/etc/systemd/journald.conf.d/60-xur-log-compression.conf`
(`Compress=128`, a byte threshold rather than a zstd compression level) and
`/etc/systemd/system/systemd-journald.service.d/60-xur-log-compression.conf`
(`SYSTEMD_JOURNAL_COMPRESS=ZSTD`). To override them, use separate, later-sorting
administrator drop-ins such as `99-local.conf`. Algorithm selection uses systemd's
[documented environment variable](https://github.com/systemd/systemd/blob/v258/docs/ENVIRONMENT.md#systemd-journald-journalctl),
which has weaker stability guarantees than its main configuration interface.
`journalctl --header` reports `COMPRESSED-ZSTD` on new journal files when the
codec is enabled. That flag describes the file's compression capability; it can
appear even when no data objects were worth compressing. Likewise,
`systemctl show systemd-journald -p Environment` shows the requested codec, not
proof that individual objects were compressed.

A synthetic systemd 259 journal-writer comparison found that lowering the
threshold from 512 to 128 allowed 360-byte messages to compress, reducing used
journal content by about 37% relative to uncompressed journals. The 120-byte
messages did not benefit, and the 1800-byte messages already compressed at the
default threshold. All messages round-tripped through `journalctl`. This measures
journal content, not SSD writes; journal preallocation, metadata, and device write
amplification still affect actual wear.

Sunshine's console output remains in the journal for workstation logs, diagnostics,
and encoder readiness checks. Xur sets `log_path=/dev/null` to discard Sunshine's
duplicate file output, without moving logs to RAM. This takes effect on the next
Sunshine start; running streams are not restarted for this setting. Existing file
logs are retained. Sunshine's own file-backed log viewer will have no file output;
use Xur's workstation logs instead. The pinned Sunshine version has no independent
file-logging switch and attempts to rotate `/dev/null`, producing one harmless
`Failed to rotate log file '/dev/null': Permission denied` warning at startup.
It runs as the unprivileged workstation user and continues logging to stdout.
See the [pinned logging implementation](https://github.com/LizardByte/Sunshine/blob/v2026.914.233613/src/logging.cpp).

The other plain text logs written by Xur are episodic:

| Log | Writes and readers | Wear priority |
| --- | --- | --- |
| `/var/lib/xur/updates/operation.log` | Replaced for each OS operation; child output goes directly to this file rather than also to the journal. The update view returns its last 24,000 characters. | Best remaining text-log candidate for compression; the file itself has no size cap. |
| `/var/lib/xur/workloads/<id>.error.log` | Replaced on a workload startup failure; combined with container logs when Xur displays workload logs. | Low; keep this failure evidence. |
| Installer `/tmp/*.log` | Installer and Anaconda operation logs, with explicit diagnostic export when requested. | Installation-only; separate from steady-state host logging. |

Xur's own service logger writes to stderr and keeps a bounded in-memory fallback;
it does not also write a persistent text file. Container logs depend on the Podman
log driver chosen when the container was created. Journald compression covers
the journal driver, not file drivers or application logs inside containers.

For ordinary append-only text logs on Btrfs, a directory's `compression=zstd`
property can compress future writes before they reach disk. Enabling compression
does not first write an uncompressed copy. Existing extents remain untouched;
recompressing them with defragmentation would add writes. Btrfs compression
requires copy-on-write and checksums, while journal files commonly use NoCoW
and preallocation, so a Btrfs mount setting alone does not cover the journal.
See the [Btrfs compression documentation](https://btrfs.readthedocs.io/en/latest/Compression.html).
Before adding a text-log property, check whether the live filesystem already uses
zstd. A directory property applies to newly created files; existing log files need
their own property for future writes. No text-log properties or recompression of
old files are applied by Xur's journal defaults.

Further SSD-wear improvements to consider:

- Measure writes per day and identify the processes writing most before tuning.
- Reduce repetitive/debug logging and avoid writing the same logs to multiple sinks.
- Keep disposable caches and temporary files in RAM when memory capacity permits.
- Prefer RAM-only zram for swap, and investigate sustained memory pressure that
  causes disk-backed swap or zram writeback.
- Keep TRIM enabled and adequate free space available; bound log and snapshot
  retention to prevent the disk filling. Retention caps control space, not log volume.
- Avoid routine defragmentation, full balances, and recompression of existing data.
- Consider `noatime` where access timestamps are unnecessary to avoid metadata writes.

RAM-only logging would reduce writes further but loses logs on reboot or power
loss. Persistent logging, retention, and synchronization intervals are unchanged
by this compression default.

## Network shares

Open **Storage manager → Shares**. Use **Connections** to access a remote
SMB3 server and **Hosted here** to share local folders. Install the **SMB
runtime** on that page first. This
builds a persistent local container image from the current Fedora image at
`quay.io/fedora/fedora:latest` and its supported Samba packages. **Update SMB
runtime** resolves current packages again; restart hosting to use the update.
A failed build retains the previous image. Normal startup does not download or
install software. The host also needs `mount.cifs` from `cifs-utils` (included in
the upstream Bazzite images); a missing helper is reported before saving a
connection.

**Space** shows used space, total capacity, the percentage used and free space
reported by the mounted share. Choose **Refresh status** for a new reading.
Checking space leaves disconnected shares unmounted. If a reading is
unavailable, you can still test or disconnect the share.

Each saved share has a stable icon color that matches its usage bar. The same
color identifies the connection in **Overview**, **Files** and **Defaults**. Removing and
recreating a connection gives it a new ID and may change its color.

### Hosting a folder

**Hosted here** shows space on the local filesystem that contains each folder.
Two folders on the same filesystem draw from the same free space.

1. Select **Hosted here → Add hosted folder**. Choose an existing local ext4, XFS or Btrfs data folder beneath `/var/home`,
   `/var/mnt`, `/var/srv`, `/mnt` or `/srv`. Symlink paths and network re-exports are rejected.
2. Add a share name, a dedicated SMB username/password and a filesystem UID/GID.
   This creates an SMB account inside the service, not a host login account.
   Each share has one account in this milestone. The selected UID/GID must have
   access to the folder; Xur does not recursively change ownership or permissions.
3. Set **Allowed systems** to the IPv4 addresses or CIDR subnets that may access
   this share, one per line (for example `192.168.1.20` or `192.168.1.0/24`).
   A blank list denies every system, including localhost. Hostnames, wildcard
   expressions and `/0` are not accepted. Each allowed system still needs the
   share credentials.
4. Select read-only or read/write access. Choose this machine's specific LAN or
   VPN IPv4 address and start hosting. Use the displayed `smb://address/share`
   address, or `\\address\share` on Windows. SMB3 encryption and authenticated
   access are required; guest access and SMB1 are disabled.

Hosting runs in `xur-smb.service`, independently of GPU profiles and the web
interface. Podman publishes TCP 445 only on the chosen address. An existing SMB
listener can prevent startup; Xur does not replace other SMB services. Stop
hosting before adding/removing shares. Removing a share does not remove its
files. Each share has its own editable **Allowed systems** list. Stop hosting,
change the list, then start hosting again; stopping terminates existing sessions
so they cannot retain the previous access rules. IP restrictions use the source
address observed by Samba: reserve DHCP addresses or use stable VPN addresses
for individual machines. Hosts behind the same NAT address cannot be
distinguished by IP rules; retain separate credentials where needed.

To replace a hosting account/password, stop hosting, remove that share
and recreate it with the new credentials.

The saved filesystem UUID is checked before every service start so a missing
backing disk cannot turn into an empty share on the system disk. Private bind
mounts retain the original filesystem if a host mount is detached. Samba does
not follow symlinks inside shared folders. The Samba container disables SELinux
label separation for itself to access explicitly selected existing folders
without relabeling user data; host SELinux remains enabled. The server receives
only hosting configuration/password hashes and selected folders, not saved
credentials for outgoing connections.

### Connecting and assigning folders

Select **Connections → Add connection**. Save a server DNS name or IPv4 address, share name, credentials and the local
UID/GID that should access the mounted files. Read-only access and required
SMB encryption are the defaults. Select **Connect** or **Test access** to verify
an independent SMB login and the mounted filesystem. Saved status distinguishes
mounted from unmounted; a mounted share is not proof that its server is online.

Expand **Folders and settings** for the host and workload paths, local
permissions and removal action. Connections use stable paths under
`/var/mnt/xur-smb/`. They mount on demand after
reboot and do not require the remote server during ordinary boot. **Disconnect**
stops and disables the automount; **Connect** enables it again. Starting an
assigned workload also mounts its required connection. To replace server details
or credentials, remove/recreate the connection and update its assignments.

At startup, Xur updates older, unmodified SMB mount units to use
`mfsymlinks` on the next mount. Active connections keep their current
settings until remounted. If **Shares → Connections** shows a symbolic link
notice, finish active transfers and unload assigned workloads before choosing
**Disconnect**, then **Connect**. **Test access** checks the existing mount
and cannot change its settings.

In the profile editor, expand **Shared network folders** on a container or model
workload. Select connections and optionally allow writes; a read-only connection
cannot be assigned writable. Each appears at the displayed `/shared/smb-…` path
inside the workload. The mount GID is added to the container’s supplementary
groups so workloads can access the mapped files without DAC override
capabilities. Existing persistent volumes cannot overlap these paths.
Changing assignments or write permissions changes the workload fingerprint and
therefore recreates the container on the next profile load. Workstations can
access the host mount path using the configured local UID/GID; per-desktop
storage isolation is outside this milestone.

Every assigned connection is required. Startup checks a fresh SMB session and
verifies the expected CIFS mount; cached metadata alone cannot admit startup.
Mount failures remain visible as workload startup errors. Assigned containers
use no automatic Podman restart policy, so restarts go through Xur's checks.
Their systemd lifetime depends on all required mounts, and their private bind
mounts never switch to an empty local directory. An outage during running I/O
still follows Linux CIFS reconnect/error behavior; this feature does not provide
an application-level transaction or an automatic workload restart on recovery.
Unload all assigned workloads (including pending ones and independent services)
before disconnecting/removing a connection.

Credentials are stored in owner-only files below
`/var/lib/xur/network-shares`; passwords are not returned in status, exported in
ordinary configuration JSON or put in process arguments. The private recovery
backup includes network-share configuration and credentials. It excludes
container images, so reinstall the SMB runtime after restoring to a new host.
Treat that backup as a secret. Browser mutations require the existing
administrator session and CSRF protection. T3 MCP can perform these operations
when **Change Xur settings and run actions** (or full host access) is enabled;
ordinary automation keys remain read-only for network shares.

Authenticated read endpoint: `GET /api/storage/network`. Browser or write-enabled T3 MCP mutations:
`POST /api/storage/network/runtime`, `/connections`, `/connections/action`,
`/hosted`, `/hosted/access`, `/hosted/remove`, and `/server` (all under `/api/storage/network`).
Connection actions are `connect`, `test`, `disconnect`, and `remove`.

Validation: run `Xur.Unit.Tests --network-shares` for credential boundaries,
persistent connections, mount identity, offline startup, permissions and removal
guards. Live acceptance additionally needs a Bazzite host and SMB server: test
read/write permissions, host reboot, server outage/recovery, profile switching,
backing-disk removal and SELinux Enforcing before release. Automated command
fixtures do not substitute for those live filesystem checks.


### Managing shares through Xur MCP

Connect Xur MCP from the T3 Code page and grant read or write permission there.
Call `xur_catalog` first; network-share routes include request schemas and
operation descriptions. Use `xur_read` with `/api/storage/network` to inspect
current state. Read-only permission cannot change storage. With write permission,
use `xur_write` and the POST routes above to install the runtime, create shares
and connections, test access, start/stop hosting, or disconnect/remove entries.
Use `/api/storage/network/hosted/access` with
`{ "id": "smb-…", "allowedClients": ["192.168.1.20", "192.168.2.0/24"] }`
while hosting is stopped. An empty list revokes access for every client.
The same workload-in-use checks, path validation and filesystem checks apply.
Disabling permissions or revoking the MCP key takes effect on the next request.
MCP cannot change its own permissions or create Xur manager credentials.

To assign a connection, read the profile and use the profile APIs from the
catalog, preserving its revision and other workload settings. Each workload's
`networkShares` array contains `{ "connectionId": "smb-…", "readOnly": true }`.
Only container/model workloads support these assignments. Creating a connection
or hosted account requires a password in the request body: use secure secret
input, or create it in the browser and use MCP for subsequent management. Do not
paste passwords into ordinary chat or commit them to configuration files.
