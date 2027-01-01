# Direct server links

Link two Xur servers you own from their signed-in managers. Each end stores a
local record for the other. A link from the living room to the studio and one
from the studio to the office give the living room no access to the office.
A launch contacts only the selected host. There is no coordinator, shared
directory or universal credential. Each server supports up to 32 active links.

## Enrollment and identity

1. The inviter selects a local LAN or Tailscale address, what to share and
   an inactivity limit. A one-time invitation carries the address, name,
   SHA-256 fingerprint of the link certificate and a random 256-bit secret.
   Transfer the entire invitation privately over a trusted channel. An
   attacker able to replace the whole invitation could substitute their own
   identity. Creating another invitation or restarting the manager cancels
   the previous invitation. Its maximum lifetime is ten minutes.
2. The connecting server pins that fingerprint before sending the secret.
   Both machines prove possession of their private keys over TLS 1.3.
   The inviter matches the secret once and records the actual TLS client
   certificate fingerprint and socket address in a pending offer. The
   connecting server checks that the observed address belongs to it.
3. Confirmation must arrive from the same certificate and address before
   the deadline. Each end chooses its own random ID for its profiles.
   Subsequent calls require the enrolled peer certificate and source IP.
   A changed certificate or address requires fresh enrollment.
4. Control owns the private key in `/var/lib/xur/link-tls.pfx` and atomically
   replaces `/var/lib/xur/links.json` with owner-only permissions. Recovery
   backups exclude both. Invites live in memory. Saved profiles contain only
   the local link ID and workstation ID alongside playback settings.

Link requests use the literal private address on TCP 8443 with the reserved
TLS server name `links.xur.invalid`. This selects a dedicated mutual TLS
handshake without a DNS lookup or a client-certificate prompt for browsers.
The machine connection can post only to `/links/v1` and the fixed
`/links/v1/chat/completions` streaming endpoint. The server requires
a client certificate even for enrollment. It authorizes each operation
against the local record or invitation before granting access. Redirects,
proxies, cookies, forwarded addresses, administrator sessions and API keys
are excluded from the protocol.

## Access and lifetime

**Share Moonlight desktops** is off by default on each
server. Enabling it lets the peer see and open all loaded Sunshine desktops
on this server, including their signed-in sessions. A peer cannot change the
other end's grants, relay requests to other servers or administer Xur.
Additional features will need separate local grants and operation checks.

**Share running models** is a separate, one-way grant. Both new and upgraded
links default to off. The host advertises only its own ready text workloads.
The inventory contains opaque model IDs, display names and serving context
limits. The receiving manager qualifies each ID with the local link identity
and adds the host name to the label. Two workloads serving `model` stay distinct.

The manager checks published routes on changes and reconciles engine lists
every 15 seconds. A changed inventory or withdrawn grant sends an authenticated
`models-changed` notice. The receiver fetches the sending peer's inventory
again over its pinned connection. Notices carry no destinations or models.
While T3 runs, a periodic inventory read also detects missed events, host
restarts and outages. A failed read removes only that peer's models.

For inference, the receiver resolves the chosen alias to a direct link and
the host's opaque model ID. It sends the bounded JSON request over mutual TLS.
The host checks the active grant, accepts only a local alias and binds the
exact served ID to the current workload and gateway endpoint. Neither hop
forwards caller headers. Replies stream back over the same path. The T3 coding
key never leaves its local manager and T3 runtime.

**Advanced → Expire after inactivity** defaults to three calendar months
from creation or the last successful use. Both ends enforce their own limits.
Successful model inference or starting a desktop stream renews both timers.
Select **Permanent** on both to disable inactivity expiry. Discovery, health
checks, PIN approval alone and failed starts do not refresh the link. Expired
records cannot be reactivated by editing them.

## Link map

Opening or refreshing **Links** reads each active peer's inventory in parallel.
The manager times one authenticated status request on the same TLS connection.
It omits the timing on reconnect or failure, including a one-second timeout.
A successful inventory stays visible unless the peer confirms revocation.
The manager keeps no latency history. Profile discovery and launches skip
this extra request.

## Launch and removal

The agent uses the private control socket to look up the selected workstation
and its current port. Moonlight checks its saved pairing. If needed Xur starts
the native pairing dialog, sends the PIN over the authenticated link and
approves only one pending request matching the client's observed IP on that
workstation. Xur verifies the app list before launch. After the local runtime
starts and the host verifies readiness, both sides record successful use.
The native client and Sunshine carry the stream directly. Xur requires
Sunshine encryption on LAN and WAN. The link protects Xur's machine protocol.
Moonlight's own discovery and initial host lookup use its native protocol.
Use a private encrypted network such as Tailscale to cover that traffic too.

Revocation commits locally before contacting the peer. A hosting server
checks its peer's link status every minute. A pinned response confirming
removal retires the local grant. A timeout leaves it intact. Hosts prune
managed Sunshine pairings before opening the streaming firewall and once a
minute while running. Cleanup preserves manual pairings. Existing streams
may continue until disconnected.

## Upgrade and recovery

The former Cluster page and protocol are removed. Old `cluster.json` files
are ignored for authorization. The host retires legacy managed pairings
without relying on another machine. Upgrade both sides, explicitly link each
pair and select the new targets in saved profiles. The same steps apply after
restoring a backup. Saved targets never fall back to an unverified address.

## Recommended next steps

| Order | What the owner would see | Benefit and design constraint |
| --- | --- | --- |
| 1 | One list of machines, assigned and available GPUs, free VRAM, active profiles, model locations and service health | Answer “Where can this run?” without opening each manager. Report when data was last observed. Keep time-series history in each server's local VictoriaMetrics. |
| 2 | A single **Play in living room** profile | Wake the studio PC if supported, preview changes on both servers, start the chosen gaming desktop, wait for readiness, then connect the TV. Show conflicts before stopping another user's work. Retry failed steps without restarting successful ones. |
| 3 | A model endpoint across linked servers and a choice of compatible machines | Route new requests to a healthy replica near its model data. Keep active streams on their originating host. Include GPU compatibility, VRAM, available storage and transfer cost in placement. |
| 4 | A maintenance view with drain, update and recovery actions | Move new work away from a server, let active requests finish and verify health before updating the next machine. Preserve local control if a network partition interrupts the operation. |

For remote changes, let the owner authorize a specific operation once from one
manager. Each destination should validate its own current profile revision,
device reservations and permissions before acting. Record who requested it,
what changed and which steps succeeded. Keep passwords and administrator API
keys local to the server they control.

GPU memory stays on its physical host. Placement can choose the right GPU
and route work to existing replicas. A workload needs explicit support for
distributed execution to span hosts. Starting a desktop elsewhere does not
transfer the running game, its files or the user's session.

## Validation boundary

The automated suite exercises real mutual TLS between local test
managers with substituted workstation agents and native launch commands. It
checks invitation replay, identity and grant failures, a third server going
offline, expiry, revocation and cleanup of legacy pairings. A simulated model
engine exercises change notices, one-hop discovery and streaming inference.
Chromium exercises the map, page navigation, roster, preselected, external and unavailable
targets, and profile submission without a workstation identity. The tests
simulate display handoff, a closed client and boot restoration. A physical
acceptance run on two Xur machines is still needed. Verify the first Fedora
package download on a receiver without a workstation, direct EGLFS and
KMSDRM startup, controller and audio assignment, return to the console after
both exit and failure, app list and pairing on a second
Sunshine port, fullscreen video, reconnect after reboot, external PIN entry,
and removal of managed pairings while preserving a manually paired device.
