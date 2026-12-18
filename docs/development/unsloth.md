# Unsloth managed browser access

Xur's installed control service listens on the owner-only `unsloth.sock` Unix
socket. Tailscale Serve forwards HTTPS port 8444 there. `BrowserSecurity` trusts
Serve's forwarded host only on its private sockets; `UnslothProxy` then checks
that host against the configured tailnet HTTPS identity and requires a signed
Xur manager browser cookie on every request. The Studio socket branches before
Xur's API routes, API-key middleware and Tailscale administrator shortcut.

This is a shared Studio owner account, not an OIDC identity provider or separate
Studio users. A sign-in made using Xur's LAN address does not transfer its cookie
to the tailnet DNS name; Studio redirects to Xur's tailnet sign-in page. The
browser cookie remains HttpOnly. Only same-origin browser mutations and
WebSocket handshakes are accepted. HTTP streams and WebSockets are cancelled
when their browser session signs out; running training jobs are independent.
This uses Xur's existing signed-cookie lifetime and validation semantics.

Studio's model and dataset pickers call `https://huggingface.co` and
`https://datasets-server.huggingface.co` directly from the browser. The gateway's
`connect-src` policy permits those two HTTPS origins alongside its own origin.
This is optional online API access; scripts, styles and fonts remain local.
Model downloads performed inside the container are independent of this browser
policy. Custom Hub mirrors require an explicit policy update.

`UnslothSession` logs into the `unsloth` owner account and completes the required
first password change. Credentials live at `/var/lib/xur/secrets/unsloth.json`
with owner-only directory/file permissions, covered by Xur's private recovery
backup. A pending password is flushed before the upstream password change;
restart tries both sides of an interrupted rotation. Existing changed accounts
require the current password once through the CSRF-protected connect form.
Server-side refresh-token rotation renews access without browser credentials.

The adapter uses Studio's `/api/auth/login`, `/api/auth/change-password`,
`/api/auth/refresh` and `/api/health` contracts. It intercepts browser auth routes,
including alternative URL encodings, to keep upstream credentials private.
Studio password changes, desktop login and API-key management are unavailable
through this gateway. Those settings are managed by Xur.

A local script initializes Studio's `unsloth_auth_*` storage keys before its
modules execute. The access marker contains only `sub=unsloth` and `role=owner`
display claims, with an invalid signature/header; neither Xur nor Studio accepts
it as a credential. Actual authorization is added to upstream requests by Xur.
The marker's subject and role are required by Studio's owner controls and
profile selection. A 15-second browser session check clears the view after
sign-out, while the server rejects requests immediately.

These conventions were reviewed against upstream source
[`3f11b2e`](https://github.com/unslothai/unsloth/tree/3f11b2eb51afb97a105e00403ea0f345899bf79c/studio)
on 2026-10-22. The image remains `mirror.gcr.io/unsloth/unsloth:latest`; new upstream
authentication or frontend contracts may require adapter updates. Login failures
leave the Open link unavailable, and proxy connection failures return actionable
503 guidance rather than exposing a direct unauthenticated route.

Run `dotnet run --project tests/Xur.Unit.Tests -- --unsloth` for image resolution,
Serve ownership/migration, health, credential recovery, HTTP/HTML/upload,
CSRF/authentication, URL normalization, WebSocket and streaming/logout checks.
The full unit suite includes these checks. Also run the real control-service
`tests/Xur.Integration.Tests/browser-sessions.py` regression with
`XUR_CONTROL_BINARY` pointing to the built control executable.

## Data locations and migration

Storage manager → Defaults selects the default data drive and overrides for the
Xur model library and Unsloth. Existing ext4/XFS filesystems larger than 20 GiB
are supported; Xur never formats them. `DataStorage` resolves UUIDs at startup
and mounts them under `/var/mnt/xur/<UUID>`, validating the exact mount identity
and writable filesystem before exposing any data. Xur attempts to restore
selected local mounts at agent startup and on manual usage refresh. It checks
them again on demand. Missing drives do not prevent the manager from booting.
Missing drives block affected workload starts, with no system-disk fallback.
Unsloth uses `--restart=no` and the loaded-profile recovery loop, ensuring that
boot recovery passes through these checks before Podman starts it.

The default remains legacy system storage until a move is requested. A drive
change allocates a fresh generation under `xur/<installation>/<move>/<group>`.
The control service binds approval to the profile revision, runtime generation,
enabled service identities and revisions, storage selections and request.
It unloads the active profile, waits for the
matching agent job and reloads that profile after success or a reported failure.
The agent rechecks the approved services under the Persisted Compute
reconciliation lock and stops their instances. It takes the exclusive workload
mutation gate for the copy and refuses to proceed with any remaining workload
receipts. After releasing the gate it resumes reconciliation, including on
failure. The service definitions, Auto-run settings and retry limits remain
durable throughout the move. A service restart failure appears separately from
the copy result in the agent job.
Application updates observe the move's busy state. Copies preserve metadata and
links; model blobs and snapshots are copied together to preserve hard links.
Entry names, permissions, relative symlink targets, file lengths and every file's
SHA-256 are verified, followed by a filesystem flush before the atomic location
configuration commit. Special files require manual inspection. Capacity checks
reserve the greater of 10 GiB or 10% above the apparent source size. Xur-managed
model downloads use the same headroom check and serialize their download phase.
Studio retains its own download preflight and native Xet transport selection.

`/var/lib/xur/storage-locations.json` is the commit point. Move records live in
`storage-move.json` and `storage-moves/<id>.json`; all are included in private
configuration recovery backups. Changing a default retains originals. A failed
copy cannot commit just one group in a default-drive change. Retrying makes a
fresh destination. The browser can close without cancelling the operation.

For individual moves, `StorageItems` discovers local entries under the selected
library and workspace. Opaque IDs bind selection to those paths and their
metadata. `StorageItemMove` copies each connected GGUF set in one operation,
checks file contents and hard links, then rechecks the source and destination
manifests before saving all per-item locations together. Only after a durable
commit can cleanup unlink the recorded sources, children first. Interrupted
jobs distinguish an unfinished copy from interrupted cleanup by checking the
committed location map. Before unloading anything, the controller records the
active profile ID and revision with the switch origin in the profile database.
It saves the agent job ID upon acceptance. On restart, it waits for the agent
to become idle, finishes any interrupted profile transition and checks the
saved revision before restoring the profile. Recovery never submits another
move. An unconfirmed job result is reported for inspection.

`StorageBindings` validates the selected mounts and supplies nested binds for
Studio, shared Hugging Face caches and T3 Code. GGUF downloads resolve logical
keys directly. Local weights retain shared SELinux labeling even when the
default library is on SMB. The placement map takes precedence over whole-group
choices and does not change profile revisions or recipes.

The library and workspace settings move only the model blob/snapshot library
and the two Unsloth data directories. Xur credentials, profiles, logs and
application files stay on the system disk. The separate [container storage
setting](../usage/storage.md#move-container-storage) moves images and private
cache volumes, including Unsloth volumes still in Podman. Container paths
`/workspace`, `/opt/unsloth-studio`, `/models` and
`/model-sets` remain stable. Preserve the selected Studio data and Xur's private
recovery backup together, including its managed login credentials.

Run `dotnet run --project tests/Xur.Unit.Tests -- --data-storage` for real-file
copy/hash/link checks and injected mount identity, missing drive, read-only,
capacity, concurrent move, interruption and partial-copy failures. No disk is
mounted or formatted by that suite.

For the optional Podman round trip, run the unit test executable with
`--container-storage-smoke ext4` or `--container-storage-smoke xfs` as root
in a private mount namespace on a disposable test host. The test formats and
mounts its own sparse image, uses a temporary graph root and imports a local
test image. It needs Podman, rsync, attr, acl, loop device support and the matching
filesystem tools.

## Shared model cache

Studio's runtime overrides `HF_HOME` and `HF_HUB_CACHE` with the writable shared
cache at `/shared-models/huggingface`, backed by `<models>/huggingface`. The built-in
recipe remains compatible with existing saved profiles and volumes. vLLM mounts
the same directory. For GGUF, Xur copies a matching cached blob into the managed
library, using a reflink when available, and verifies its size and SHA-256 before
publishing it. Reserve space for a full copy on filesystems without reflinks. Later Studio writes cannot change the verified weights. The immutable Xur blob/snapshot mounts remain read-only; dataset and
training output writes belong in `/workspace`. Legacy workspace downloads remain
available there, without rewriting or deleting them.

A model-storage label records the selected paths and cache layout. Stopped
containers with an old layout are recreated without deleting volumes. Running
instances require an unload/reload. Model workloads inherit the selected network
connection's group and systemd mount dependencies; network binds skip SELinux
relabeling because CIFS uses its configured mount context. Deleting shared models
is blocked while a model or Studio workload may be using them.

For GGUF inference, Unsloth's published [changelog](https://unsloth.ai/docs/new/changelog)
describes prebuilt llama.cpp and Studio tool parsing improvements. Xur retains a
plain llama.cpp engine and a separate Studio app, labelled for inference and
training, rather than claiming these are distinct low-level GGUF engines. Studio's
API would need its own authenticated provider integration to expose those service
features to Xur clients.
