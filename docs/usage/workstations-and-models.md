# Workstations, model storage and monitoring

Workstations lists every saved workstation, including stopped desktops and GPUs
without a connected screen. Disconnected cards say **No display detected**.
The ASPEED onboard adapter has a readable name. Profiles can run several workstations on distinct GPUs and Unix users. Persistent
users retain their home and Steam data. In the profile editor, use **Controllers,
USB devices, hubs and audio** to assign peripherals and choose a primary workstation.
The [controller guide](controllers.md) covers assigning individual controllers
on a shared Xbox Wireless Adapter and the original Steam Controller's limits. See
[multiple workstations](../architecture/multiple-workstations.md) for matching
rules, supported devices and validation limits.

Steam game copies use automatic [block sharing](steam-storage.md) on Btrfs or
reflink-enabled XFS storage. User files remain independently writable; Steam
still downloads each user's installation before sharing runs.

To **receive** a stream on this PC, use a [Steam Link client](steam-link-client.md)
for Steam Remote Play or a [Moonlight client](moonlight-client.md) for
Sunshine. Both run independently of the local workstation list. Moonlight
supports external servers and automatic pairing between Xur servers you own.

To **host** a stream, load a Workstation profile. When Sunshine is ready,
select **Open desktop** in Workstations to open Moonlight Web in a new tab.
The first connection needs internet access to download and verify the bridge.
Xur pairs the bridge with that workstation automatically. The browser uses
the existing HTTPS manager connection. It needs WebCodecs and WebSocket
support. Try a current Chromium browser if the stream cannot decode.

Open the handle at the left edge or press **Ctrl+Alt+M** to toggle the
viewer controls. **Esc** closes the panel. Use the controls for fullscreen,
sound, the on-screen keyboard, mouse and touch modes, and stream statistics.
Changing bitrate requires **Reconnect to apply bitrate**. **Disconnect**
leaves the workstation running. The browser can control a running desktop
only. It cannot show firmware, boot or recovery screens.

For a native client, install Moonlight on the client and add this machine's
address. Select the computer in Moonlight, then open **Connect with the Moonlight app** on the
Workstations page and approve its pending request using the four-digit PIN.
Pairing requires the HTTPS manager (port 8443 by default) or Tailscale HTTPS.
The LAN HTTPS certificate is generated locally and persisted; browser trust
requires accepting or importing that certificate. Settings lists HTTPS URLs.
After pairing, choose **Desktop** in Moonlight. Change or retry streaming from
the workstation card; profile loading is handled on Home, Profiles or Switch profile.

Running workstations show a desktop preview captured when the Workstations page
opens. Use **Refresh preview** for a new screenshot; the timestamp shows when
the displayed preview was updated. Captures use the host's Spectacle tool in
the workstation's Plasma session and work independently of Moonlight pairing.
Images are served through the authenticated manager with caching disabled;
temporary capture files are removed after each request. A stopped desktop has
no preview, and a failed capture shows **Preview unavailable**.

Sunshine 2026.914.233613 is included in the signed application bundle. Its exact
upstream checksum is in `tools/Xur.Streaming/upstream-lock.json`. Both LAN and WAN
encryption are mandatory, UPnP is disabled, and Sunshine's administration UI is
restricted to localhost. The agent pins Sunshine's certificate. Credentials,
client pairings and certificates persist under `/var/lib/xur-streaming` with
restricted permissions. Streaming opens only its required firewall ports while
running. Stopping the workstation stops Sunshine before terminating the desktop.

The desktop and encoder use the selected GPU's permitted device nodes. With no
connected monitor, Plasma uses a managed virtual output on KWin's DRM backend. That
backend needs a render device and a working OpenGL compositor for capture. A
basic display-only VM adapter can display and stream a connected virtual screen,
but may not support headless capture. Capture failure is shown explicitly.
Independent desktops on separate outputs of one GPU remain future work.

**Storage manager → Models** lists managed downloads on startup. Choose
**Scan storage** to search attached drives or **Change drive** to review
a movable item. GGUF downloads start in `/var/lib/xur/models`
and model sets in `/var/lib/xur/model-sets`. Use [Move files](storage.md#move-selected-items)
to relocate selected models or change the library default without editing profiles.
Studio and vLLM share the selected Hugging Face library. Private engine caches
can also use persistent Podman volumes named `xur-cache-*` at `/root/.cache` inside
containers. Stopping workloads, changing profiles, application updates and
rebooting do not delete these files or volumes. Temporary download files become
complete files only after validation and durable flush.

After a scan, Xur looks up public Hugging Face avatars in the background for
recognized repositories. For Unsloth GGUF downloads, Xur uses the original
developer when the model card identifies a single base publisher. Lookups
send the publisher name to Hugging Face and can request the Unsloth model
card if it is missing locally. They use no access token. Xur stores the images
locally so the Models page works offline. A cube marks models without an
available avatar, including local files with no known repository.

### Move an external model into Xur

Mount the source drive with write access, choose **Scan storage**, then select
**Move to Xur** beside an external model. The **Movable** filter includes these
models even if you have only one drive. Review the source and destination for
each item before confirming. Stop any other applications using the original paths.

- A standalone GGUF goes into the selected model library under its SHA-256
  filename. Calculating the checksum for the preview can take several minutes.
  A recipe requesting the same weights can reuse the file.
- Loose Safetensors and PyTorch weights go into a new `imported-<folder>`
  directory with recognized configuration, index and tokenizer files. Check
  for shared files in the review. Other files and subfolders stay in place.
- A Hugging Face cache moves as a whole into the shared hub cache, including
  every downloaded revision, blob, internal link and extra file in the repository.

The move runs in the background. Return to **Models** to check its status.
Xur verifies the copies with SHA-256 and flushes the managed data to disk
before removing the reviewed originals. It refuses to overwrite or merge an
existing destination. If cleanup is interrupted, check both locations before
removing remaining files. Moving a model does not create a recipe or edit
profiles. The local copy check does not verify the publisher or upstream revision.

### Delete a downloaded model

To remove a model permanently, finish the scan and select **Delete** beside its
location. Stop or disable workloads using the files first and unload their profile
when applicable. Unsloth must stop before deleting models. T3 Code can stay
running. Deletion is blocked during workload changes or storage moves.

For a managed model, check the path in the confirmation. Saved profiles remain
and can download missing managed files again. Other locations, including
hard-linked copies, can still retain the weights and use disk space.

For external storage, mount the drive with write access and choose **Scan storage**.
The confirmation lists every affected path, including file sizes. Check the list
before choosing **Delete model**. Xur cannot restore external files.

- A standalone GGUF entry removes that file alone.
- A Safetensors or PyTorch entry groups the weight files directly in that folder.
  Xur leaves the folder, configuration files, other formats and subfolders in place.
- A Hugging Face cache entry removes the **entire cached repository**. This includes
  all downloaded revisions, blobs, links and any extra files saved inside it.
  Cancel if you need to keep any of them. Managed caches also use this scope.

Xur checks the external file list again before moving or deleting files. If the
files changed, scan again and review the new list. Xur blocks either action
while a workload has the source network share mounted, if the review exceeds
10,000 entries or if Xur cannot inspect the complete set safely. Each cache
link must point directly to an existing file inside that repository using a
relative path.

Attached-storage searches do not move or delete models. Known unmounted
filesystems are searched through read-only block devices and read-only mounts
with replay disabled where applicable. Encrypted/unrecognized filesystems need
to be made available first. Directory links are not traversed; scan limits and
unreadable paths are reported. Found external folders are inventory entries, not
automatically selected runtime models. Multiple paths can refer to the same
weights, so displayed location sizes are not unique physical disk consumption.

Dashboard network charts sample each non-loopback interface every five seconds.
They show receive/send rates and byte counters with 15-minute, one-hour and
24-hour views. History is stored in local VictoriaMetrics and survives clean
reboots. The 30-minute disk flush interval favors lower SSD writes; abrupt power
loss can lose recent buffered samples. Storage retains 12 months, while charts
keep their current ranges. See [telemetry storage](../development/telemetry.md).
GPU topology uses NVML for PCIe relationships. NVLink and fallback checks
use `nvidia-smi topo -m` and NVLink status, resolving indices to PCI identities.
Unknown or inactive links are never reported as active. Profile selection shows
NVLink peer hints without silently changing allocations.

Manager usernames may be email addresses. Account setup supports browser and
password-manager suggestions with a new-password field. GPU release failures
now identify owning processes/services. Xur's own display console is released
before desktop ownership is checked; verified driver persistence handles alone
are not treated as a workload.

## Streaming startup failures

Sunshine's DRM adapter and CUDA device selection are set separately. For NVIDIA,
Xur passes the assigned full GPU UUID through `CUDA_VISIBLE_DEVICES`; the existing
user-slice device restrictions still apply. The selected card's DRM node remains
`adapter_name`. See the [Sunshine v2026.914.233613 CUDA initializer](https://github.com/LizardByte/Sunshine/blob/v2026.914.233613/src/video.cpp)
and [NVIDIA's UUID selection documentation](https://docs.nvidia.com/deploy/topics/topic_5_2_1.html).

On headless workstations, Plasma can fail while creating its first panel before
the virtual monitor appears. Once the monitor is ready, Xur gives a failed
Plasma shell one more start without restarting the desktop.

On NVIDIA, a fresh stream requests NVENC first. If the driver reports
`OpenEncodeSessionEx failed: unsupported device (2)` and Sunshine exhausts its
NVENC probes, Xur retries once with Vulkan hardware encoding on the same GPU.
The new Sunshine process must report a working H.264 Vulkan encoder and pass
the authenticated readiness check. The retry keeps the same device permissions.
A failed requested encoder or an unexpected fallback does not become Ready.
Initial startup failure stops Sunshine and retains an error for the workstation
page. Segmentation faults and aborts do not automatically restart; other failures
are limited to three starts within two minutes. Existing desktop processes stay
running so logs can be inspected and streaming retried separately. The runtime
retains failed units for inspection until explicitly retried or stopped.

Use the workstation's Graphics report to test NVENC separately from desktop
capture. The probe targets the assigned GPU and can still report a driver
error while the Vulkan stream is ready.

Local checks without packaging:

```bash
"$(bash eng/dotnet-sdk.sh)" run --project tests/Xur.Unit.Tests -c Release
python3 tests/Xur.Integration.Tests/streaming-recovery.py
```

The latter uses disposable processes in the local systemd user manager to verify
crash suppression and the retry bound. It does not launch a desktop or Sunshine.
