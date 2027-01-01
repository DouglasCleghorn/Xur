# Profiles

Create profile opens its editor immediately with a default name such as Profile 1.
The editor contains searchable workload, workstation user and GPU selectors, plus add/remove/save
actions. Names, IDs and API routes are assigned automatically. Selecting the same
recipe and GPU allocation in another profile reuses its workload identity; duplicate
also retains those identities. Unload profile stops all managed workloads and clears the loaded state while retaining saved profiles.
Saving a profile does not change the running set until Load profile is approved.

For workstations, Steam Link and Moonlight, **Seat** lets you select a
[named set of displays and devices](seats.md). Use **Save as seat** to
reuse the current hardware in another profile. Choose **Custom hardware**
to keep the assignment local to this profile.

Choose **Switch profile** in Xur's navigation for a keyboard, controller and
touch-friendly picker. Search by profile, workload or seat name.
**Ctrl + Alt + P** opens it while the web manager has
focus; hold the Xbox controller's **View + Menu** buttons together for one
second. Use arrow keys or D-pad to move, Enter or A to review, and Escape or B
to go back. Release the opening buttons before navigating. Selecting a profile
never loads it: review the workloads, then choose **Load profile** separately.
**Unload all** reviews stopping every running workstation and AI service, then
requires a separate confirmation. Saved profiles and user data are retained.

Each workstation also has **Xur profile switcher** in its Plasma application
launcher. Its desktop helper registers the same keyboard shortcut and watches
controllers assigned to that workstation, including Sunshine's virtual input.
No Xur login is needed for the desktop picker. Linux identifies the workstation
user locally; the web manager continues to use the administrator account.
**Shortcuts** changes the keyboard binding, controller combination and hold
duration. The desktop helper starts with the next workstation session after an
application update; reload existing workstations to install the new entry.
Controller navigation is captured through evdev while its window is open.
The desktop picker stays usable during a profile load. Selecting another profile
interrupts the current change, waits for its running action to finish safely,
then reviews the replacement against the remaining workloads. Confirm **Load
profile** to start it. **Stop all workloads** is a separate desktop action that
also interrupts a pending load before reviewing what to stop. Saved profiles are
kept. **Back to profiles** or B returns to the picker, and left/right selects
Back or confirmation in a review. D-pad navigation also reaches **Try again**,
**Shortcuts** and **Close**; Shortcuts uses up/down to move and left/right to
adjust the controller binding and hold duration.

The picker also offers per-display **CEC screen off/on** actions. Workstation
controller activity wakes sleeping displays without loading a profile. See
[display sleep and HDMI-CEC](display-power.md) for hardware requirements and controls.
The opening chord can still reach the game, and direct hidraw input is outside
that capture boundary. See [native helper behavior and acceptance limits](../../tools/Xur.ProfileSwitcher/README.md).

**Settings → Profile access** chooses where profiles can be loaded or all
workloads unloaded:

- **Web manager only**
- **Web manager and server console**
- **Web manager, server console, and all workstations** (default)

The server console offers **Switch profile**, with D-pad/arrow navigation and
a separate confirmation. The same console permission enables
[Thin clients](console-menu.md#thin-clients), including optional startup at
boot. These sessions remain independent of profile loads and unloads.
Local controls need no Xur account login. Access
changes apply immediately, including to open reviews. Creating, editing and
deleting saved profiles stays in the web manager. Profile-switch logs include
the user, local workstation when applicable, trigger and result; recovery keeps
the original trigger. The access setting is included in configuration backups.

The Profiles page shows the loaded profile, searchable saved profiles, and running
workloads. Open a profile name to view its workload states and GPU assignments.
Choose **Edit profile** in the viewer to change its saved configuration.
**Partially running** reports a mismatch with the loaded revision. **Saved
changes** means a newer revision is saved. Both can apply at once.

Choose **Review changes** to see which workloads will stop, start or keep running.
Home, Profiles and the web switcher show the same review and operation details.
**Load profile** applies the reviewed plan. Choose **Review unload** in the
loaded strip to review stopping the set. In the web switcher, expand **Display
controls** to access display power independently.
Open a row's **More → Delete profile** to remove its saved definition; unload the
loaded profile before deleting it. Delete never removes downloaded models or
workstation home directories. **More → Duplicate** creates an editable copy with
the same workload identities. These actions remain available on phones; secondary
navigation is under More.

The bundled smoke recipe is SmolLM2 135M CPU chat, using the actual llama.cpp
server. The workload picker also includes [Unsloth Studio](container-workloads.md#unsloth-studio) for model training with persistent storage, Gaming workstation and live upstream
model search, described in [Model catalog](model-catalog.md). Its first start
downloads the current llama.cpp engine image and a pinned 145 MB GGUF,
verified against its SHA-256. Later starts check the latest engine channel.
This small model is an additional recipe; it does not replace the requested Qwen
or ASR models. No model starts automatically
after installation. The recipe records the model revision, license, engine channel
and exact arguments in `catalog/models/smollm2-135m-cpu.json`.

A workload has a stable ID, runtime fingerprint, GPU PCI assignments and an API
route. Names and routes are excluded from the runtime fingerprint. An unchanged
workload retains its container, PID, allocation and active requests. Changed or
removed workloads drain before stopping. Added workloads pass their HTTP health
check before routes are published. GPU assignments are currently exclusive;
shared-memory scheduling is still pending. Gaming workstation starts a native
Plasma session on one selected display GPU. Multiple workstations can run on
distinct GPUs and users. Select an existing named workstation to keep its user
and Moonlight pairing, or choose New workstation to enter its name and user.
Manage shared identities on Workstations. USB input/audio follow explicit
assignments, while the primary receives unassigned input and built-in audio.

Choose [Steam Link client](steam-link-client.md) for Steam Remote Play.
Select the seat or GPU connected to the TV, then pair with your gaming PC in Steam
Link. Enable automatic connection to open the selected computer on launch.
Both streaming clients use the same controller and audio rules as a workstation.

Choose [Moonlight client](moonlight-client.md) to receive a Sunshine stream.
Select a seat or display GPU and a remote computer, or choose a computer
in Moonlight. Xur manages local pairing storage. Changes to the
destination or stream quality restart the client and preserve its pairing keys.

For a new workstation, the User selector offers existing local desktop accounts,
Temporary user, and Add user.
Add user asks for a display name and creates an ordinary local account with a
persistent home under `/var/home`; changing profiles or deleting a saved profile
does not remove it. Steam logins and desktop files follow the selected user.
Sign out of other logins for the selected account before starting a workstation.
Xur applies device restrictions to the account's systemd user slice, so desktop
services must finish exiting too. If they are still stopping, wait a moment and
choose **Resume**. System services such as native T3 Code can share the numeric
UID in a separate slice and keep running across profile changes. Xur targets
the login on the workstation's registered seat when unloading it.

Xur rechecks the account name and UID before applying a profile. Selecting
another user restarts the station while unchanged model instances stay running.
New temporary sessions use a separate account/home that
is removed after unload and recreated on the next start, including after reboot.
Pre-update workstation profiles keep their original account and runtime
fingerprint, shown as Existing workstation user until an explicit selection.
Steam is available
from the desktop launcher. The desktop remains stopped when no profile requests it.

The same controller stores profile revisions and the action journal in SQLite
under `/var/lib/xur/profiles.db`, using WAL and full synchronous commits. The agent
performs typed Podman operations through its private Unix socket. It persists
workload definitions before container creation, allowing retries to adopt the
same labeled container after an interrupted start. It publishes only loopback
backend ports. Saved recipes are validated against the installed catalog; model
starts resolve the engine's current channel independently of the saved selection.

Profile and workload identities use SQLite INTEGER PRIMARY KEY AUTOINCREMENT
registries. New IDs are generated by the database and never entered in the UI.
Existing string keys remain mapped to their integer registry entries so upgrading
does not change running container identities or old saved plans. The existing JSON
contract carries keys as strings for compatibility. A stale editor revision is
rejected rather than overwriting a newer selection.

The separate gateway keeps requests connected to the route snapshot acquired at
request start. Publishing a new route table is atomic. Draining blocks new
requests for the affected workload and waits up to 60 seconds for existing
requests; a timeout leaves the backend running and the operation resumable.
The UI remains available during image downloads and health checks.

Failed operations show their stage and a Resume button. Completed journal actions
are not repeated. External changes that invalidate an exact Keep instance require
operator recovery. Cancel a failed change to review a new plan against the actual
running state. Cancellation does not undo completed actions or reopen drained
routes; applying the next profile publishes its routes. There is no automatic
rollback or automatic replacement of an unchanged instance. The previous active profile remains displayed until the new
operation completes. Models in the committed loaded profile are restored after
an exit or reboot through Xur's normal start and health checks, including the
engine update check and refreshed gateway endpoint. Failed recovery backs off
for one minute and leaves healthy peers running. An intentional unload keeps
models stopped; generic containers retain their own restart policy. The agent
also restores successfully started native workstations. Preserving a PID across
a host reboot is impossible.

# API

Create an **Automation** key in Settings and send it in `Authorization: Bearer …`
for profile mutations. Diagnostics keys can read profile state. Installer mode
rejects profile mutations. Browser forms also require the application's
antiforgery token. See [API keys](api-keys.md).

- `GET /api/station-users`: eligible persistent local desktop accounts.
- `POST /api/station-users`: create a persistent account with `{"name":"Alex"}`.
  A workstation's optional `user` property is `{"username":"returned-name","uid":returned-uid}`
  or `{"username":"temporary","uid":0,"temporary":true}`. Null retains the legacy
  per-workload account for compatibility; the new editor defaults to Temporary user.
- `GET /api/recipes`: immutable recipes available on this installation.
- `GET /api/profiles`: profiles, active revision, real runtime observation and operation.
- `POST /api/profiles/create`: create an empty profile with a generated integer key
  and default name using `{}`, or duplicate one using `{"copy":"profile-key"}`.
- `POST /api/profiles`: save a Profile JSON document. New profiles use revision 0;
  updates must provide the current revision. Workloads include the exact Recipe
  document returned by `/api/recipes`, `id`, `name`, `gpus` (PCI identities), and `route`.
- `POST /api/profiles/{id}/preview`: return the exact plan, digest and expiration.
- `POST /api/profiles/unload/preview`: preview unloading the currently managed set.
  Approve its returned ID and digest through the same apply endpoint.
- `POST /api/profiles/{id}/delete`: delete an inactive saved profile using
  `{"revision":current-revision}`. Stale revisions and loaded profiles are rejected.
- `POST /api/profiles/apply`: approve `{"id":"plan-id","digest":"plan-digest"}`.
- `POST /api/profiles/resume`: retry the unfinished action.
- `POST /api/profiles/cancel`: cancel a failed change and allow a new preview.
- `GET /api/workloads/{id}/logs`: engine logs.

Open **LLM endpoints** to see ready language models and copy their client URLs.
Only running llama.cpp, vLLM and QEngine workloads with a published gateway route are listed,
including successful workloads in a partially loaded profile. The page refreshes
every 15 seconds while visible.

For a workload with route `chat`, the OpenAI-compatible base URL is
`https://<machine>:8443/inference/chat/v1`, or
`https://<tailscale-name>/inference/chat/v1` through Tailscale Serve. Create a
Testing API key in Settings and use it as the client API key. Read `/v1/models`
under that workload’s route for the served model IDs. Ordinary and streamed
responses pass through the stable gateway.

# Verification

`tests/Xur.Profile.Tests` starts actual child HTTP engines and a separate gateway
process. It checks twenty complete A↔B cycles, streaming continuity, route-only
changes, exact approval, observation invalidation, graceful drain, fingerprint
changes, conflicting GPU allocation and SQLite recovery after a start side effect.
Delete/unload checks cover stale approval, deletion while shared instances run,
stream draining, preserved definitions, cleared routes and interrupted-stop recovery.
Those engines are test-only and are excluded from the installed runtime.

The `--podman-smoke` mode executes the bundled llama.cpp image and pinned model
through the production runtime, performs chat requests, switches between one and
two model instances, checks the continuing PID/container identity, and stops both.
Media tests exercise the public authenticated API and browser on the installed OS.

GPU discovery reads PCI/sysfs/DRM identities. For NVIDIA it checks NVML or
`nvidia-smi` against CDI UUIDs. Release checks allow the agent's own NVML
monitoring handle on the selected card only when the agent has no compute
context or other device handle on that card. AMD and Intel probes require
their kernel devices and observed memory.
There is no fabricated GPU inventory. The current Bazzite NVIDIA host includes
the upstream driver integration. The native workstation uses KWin’s selected DRM device and a dedicated user
slice with device restrictions. Teardown terminates that user’s compositor,
applications and audio services, then checks release. The VM exercises a real
Plasma desktop and animated Vulkan/XWayland window alongside a continuing CPU
model, including restart after reboot. Multi-seat and USB/audio routing are now implemented in source; physical
acceptance and the reference four-3090 deployment remain to be verified. See
[multiple workstations](../architecture/multiple-workstations.md).

Upstream implementation references:
[Podman run](https://docs.podman.io/en/latest/markdown/podman-run.1.html),
[NVIDIA CDI](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/cdi-support.html),
[llama.cpp b10920 containers](https://github.com/ggml-org/llama.cpp/blob/b10920/docs/docker.md).

## Cancel a profile change

**Cancel change** is available while loading or unloading and after an error. It
records a durable cancellation request and stops dispatching further actions.
An action already claimed (including a download, startup health check, drain or
stop) finishes first. The page shows **Cancelling**, names that action, and keeps
other profile mutations disabled until it finishes. This is cooperative
cancellation at action boundaries; it does not forcibly abort a download or kill
an in-flight engine. A long current action can therefore keep it waiting.

Completed changes remain in place. The page lists them and retains any error from
the current action. Already-started workloads remain visible for inspection;
unchanged processes, allocations, routes and active requests are preserved. A
partial cancellation clears the loaded-profile label, allowing the next preview
to reconcile against actual running workloads. If final route publication already
completed when cancellation arrived, the transition completes normally.

Cancellation survives manager restart and is idempotent for the same operation.
The authenticated API is `POST /api/profiles/cancel` with JSON
`{"id":"<current operation ID>"}`; the browser form also binds that ID. An old tab
cannot cancel a newer profile change. Cancelled operations cannot be resumed;
load a profile again to generate a fresh plan.


## Parallel loading, unloading and peripheral assignment

Independent workloads load and unload in parallel (up to four pipelines). Each
stop waits for that workload's requests to drain; conflicting GPU/seat handoffs
still wait for their dependencies. Failures are reported individually while
successful siblings keep their completed state and healthy routes remain available.
**Resume** retries unfinished work. **Cancel change** stops queued actions;
starts/stops already in flight finish at their safe boundary.

Each simultaneous workstation needs a distinct GPU and user. Choose a
[seat](seats.md) and expand **Primary input and audio** to set the primary.
For custom hardware, open **Controllers, USB devices, hubs and audio** in
the profile row. Unique serials follow port moves. Devices without serials stay bound to a port.
The primary receives unassigned input and built-in audio. USB and display audio
follow their assigned devices. Assignment changes may restart other desktops to
release open device handles; Preview lists those stops before loading.

## Serving context and T3 model discovery

The profile editor exposes **Serving context (tokens)** for text models on
llama.cpp, vLLM and [QEngine](model-catalog.md#qengine-on-nvidia-gpus).
Leave it blank for **Automatic**. The engine chooses the context at startup based
on the model and available resources. The resulting limit can change if you
change GPUs or memory availability. Enter a token count to override automatic
sizing, or clear it to restore automatic sizing. Save and reload the profile to
apply the change. Larger contexts require more memory. For llama.cpp, an
explicit value is shared across parallel slots.

On the next profile load, Xur replaces the old fixed defaults in saved llama.cpp
and vLLM recipes. It keeps explicit text-model overrides, model revisions and
GPU assignments. Review the planned restarts before applying the changes.

For [Cohere Transcribe 2](model-catalog.md#cohere-transcribe-2-on-vllm), the
editor shows that vLLM sets the context automatically. Loading an older profile
or resuming a failed load removes the old context flag and any saved text
override for the two published vLLM checkpoints. Xur saves the correction as
a new profile revision.

[OpenCode · Xur](t3-code.md#running-models-in-opencode) automatically includes
all running language models and those shared by directly linked servers.
Discovery reads OpenAI-style and older llama.cpp model lists. It uses the
live serving limit when available, with llama.cpp’s per-slot `/props` value
taking precedence over metadata. The training context can be larger.
For a manual Codex connection, enter the configured limit if the server
reports none. An explicit override cannot exceed the reported serving limit.
