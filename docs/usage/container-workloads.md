# Container workloads

For a persistent coding environment, use the built-in
[T3 Code preset](t3-code.md). It provides persistent storage, independent auto-run and native
device pairing from Xur, with direct connections to T3 Code on port 3773.

Open **Containers**, choose a registry image or Dockerfile, and prepare it. A
Dockerfile can include up to 64 extra text files (8 MiB total). Preparation uses
real Podman pull/build operations and records the resulting immutable image ID.
It runs separately from profile transitions. **Preparation history** updates
as a job runs. Expand **Logs** under a job to load its command output. If
preparation was interrupted, retry it. Xur only publishes completed recipes.

Choose CPU or a GPU vendor/count. In the profile editor select **Container**, the
prepared recipe, and the actual GPUs. Exact device allocation and conflicts use
the same checks as model workloads. Images must contain userspace compatible with
those devices; selecting a vendor does not install a missing runtime in an image.

Advanced fields configure the command (a JSON argument array), environment,
internal HTTP port, and health path. Empty command uses the image defaults. Port 0
supports a long-running service without HTTP. HTTP services receive a stable
`/inference/<workload route>/` path after their health check passes. Generic web
applications may need their own base-path configuration; Xur does not rewrite
application HTML or provide a generic WebSocket proxy.

Add named persistent volumes or reuse an existing one by selecting it. Each mount
has an explicit destination. Arbitrary host directories and privileged containers
are not exposed by this form. **Storage manager → Overview → Categories** lists
names, paths, measured usage, and
saved workloads using each volume. Volumes are included in Containers & engines
filesystem usage; their detailed rows are a breakdown, not additional usage.
Unload, stop, and profile deletion preserve volumes. Volume deletion and export
are not implemented in this first form.

Preparing another image creates a new immutable recipe. Selecting it changes only
that workload's fingerprint. A route-only change or profile rename keeps the
backend instance. Builds do not run during profile switching. Application updates
wait for active container preparation, and reject rollback to code that cannot
read container recipes.

Breeze TTS 2 can use this container path, but no Breeze image or 3090 deployment has
been built as part of these tests. Its upstream Dockerfile targets Hopper by
default and needs an appropriate Ampere build for the example machine.

References: [Podman build](https://docs.podman.io/en/latest/markdown/podman-build.1.html),
[Breeze TTS](https://github.com/breezeblue-ai/breeze-tts).

## Unsloth Studio

In the profile editor choose **Unsloth · Model training**. Use **Add GPU** to add
GPU selectors and **Remove** beside a selector to remove it. Select one to 16
NVIDIA GPUs, then save and load the profile. Each GPU can belong to only one
workload in that profile. Xur exposes all selected GPUs to Unsloth in the saved
order; the training program still controls how it uses multiple GPUs.
No container preparation is required. Xur pulls
`mirror.gcr.io/unsloth/unsloth:latest` before every new start and runs the resolved
immutable image ID. A mirror failure fails the start explicitly, without falling
back to Docker Hub or an older image. Unchanged running workloads keep their
image; unload and load to update.

When Unsloth is running, choose **Open Studio** at the top of **Home** to
open it in a new tab. If Studio is starting or needs setup, choose
**View status** to open the connection page.
You can also reach that page from **Profiles → Running workloads**.

Sign in to Xur using its Tailscale DNS name to open Studio with the same session at
`https://<tailscale-name>:8444/`. Xur configures this separate Tailscale Serve
listener, verifies its proxy, and repairs it after Tailscale restarts. Connect
Tailscale and enable tailnet HTTPS first. A conflicting service on port 8444 is
reported without replacing it. Existing Xur-owned direct routes are migrated to
the authenticated proxy. The backend binds only to `127.0.0.1:8000`; Jupyter and
SSH ports are not published.

All Xur managers share the Studio owner account, including its chats, training
jobs and files. Xur completes first-login password setup automatically and stores
a private generated password on the server. This completes the upstream setup
requirement that otherwise shuts Studio down after one hour. Existing accounts
with a changed password need **Connect Studio to Xur** once: enter the current
password, and Xur replaces it with a generated one while preserving account data.
Credentials are included in Xur's private recovery backup. Keep that backup and
the Studio volume together when restoring.

Every Studio page, API request and WebSocket requires a Xur browser session;
API keys, setup tokens and Tailscale identity headers alone cannot open it.
Signing out disconnects active Studio requests and sockets; server-side training
continues. The browser receives no Studio password or real Studio tokens. Xur
checks Studio's HTTP health and login before enabling the link. A running
container with an unavailable Studio backend is reported as unavailable with
log/restart guidance, rather than advertised as ready.

All Unsloth profiles share two persistent data directories, initially stored in
Xur-owned volumes:

- `/workspace`: training files, notebooks and exported models. Old private downloads
  remain here. New Hugging Face downloads use the shared model library at
  `/shared-models/huggingface`.
- `/opt/unsloth-studio`: Studio accounts, settings, chats and training outputs.

Use [Storage manager → Move files](storage.md#move-selected-items) to
move individual datasets, model repositories, GGUF sets or other workspace
files and folders. Xur verifies the copy, switches the saved locations and
removes verified originals. Paths inside the workload stay the same.

Use **Storage manager → Defaults** to select an ext4 or XFS drive for new data. You
can override the drive separately for Unsloth and the model library. Changing
a default retains the original files and leaves individually moved items in
place. Both kinds of move unload the active profile and reload it on the server,
even if the browser closes. A missing drive blocks affected workloads.
These choices do not move container images or legacy private caches. The model library
can also use a writable network share; Studio settings and workspaces stay local.

The existing Xur model library is mounted read-only at `/models` (files named by
SHA-256) and `/model-sets` (complete snapshots grouped by their manifest hash).
These are Xur's existing persistent directories, not copies. Use a complete
checkpoint for training; GGUF files are primarily for inference. Studio and vLLM now share their Hugging Face download cache in Xur’s selected
model library. Xur lists these downloads in Models and reuses matching GGUF blobs
after checking their size and SHA-256. Legacy private caches are retained separately.

Only one Unsloth server runs per host. Changing its GPUs or profile identity waits
for the previous server to stop before reusing storage and its local backend port.
Unloading removes Unsloth's Serve handler while preserving Xur's HTTPS listener
and other services. Unload,
profile deletion and image replacement preserve both volumes and the model
library. The upstream image retains its bundled code and licenses; models retain
their individual licenses. See the [upstream container documentation](https://github.com/unslothai/unsloth/tree/main/docker)
and [Tailscale Serve reference](https://tailscale.com/docs/reference/tailscale-cli/serve).
