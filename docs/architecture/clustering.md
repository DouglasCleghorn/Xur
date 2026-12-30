# Xur clustering

## One owner, several servers

A cluster is the set of Xur machines **one owner fully controls**. Treat joining
as granting access to every hosted desktop, including its signed-in session.
The owner approves each new server from an existing manager session on both
sides. A computer on the LAN, a Tailscale peer or a manually paired streaming
host gains no membership from that connection. Use an
[external Moonlight destination](../usage/moonlight-client.md) for a friend's
PC, a conventional Sunshine server or an independently managed Xur machine.

The first shared service is desktop discovery and pairing. For example, the
living room PC can show **Studio / Gaming**, resolve the correct port and
open that desktop without a second web login or a manual PIN. Both machines
can also offer services to each other. The coordinator is a role on one
ordinary Xur server, preferably one the owner leaves on.

## Current behavior

1. **Enroll once.** The coordinator owns the directory, with up to 32 servers
   including itself. An invitation carries its address, manager certificate
   fingerprint and a single-use secret that expires after ten minutes. Protect
   it like a password. Issuing another replaces the pending invitation.
   On redemption, the coordinator records the new server's observed private IP
   and certificate fingerprint. It issues separate random credentials for
   requests and callbacks. Each member holds only its own credentials.
2. **Discover on demand.** Opening or refreshing Cluster asks the coordinator
   for a live inventory from each server. A slow or offline peer is shown as
   unreachable. Hosts advertise their loaded Sunshine workstations, ports and
   health. Client workloads never advertise a stream. The profile stores the
   server and workstation IDs. At launch Xur queries the selected server again
   and requires a ready desktop before contacting Moonlight.
3. **Pair when necessary.** Moonlight checks its saved relationship with the
   target by requesting the app list. For an unpaired cluster target, the
   receiving agent starts a native pairing session with a random PIN. The
   coordinator forwards that PIN and the authenticated client's observed
   address to the selected host. The host approves only a single matching
   pending request for that workstation. Ambiguous requests fail. The client
   checks the app list again before streaming. An existing manual pairing can
   be reused and stays under its original ownership.
4. **Stream directly.** Moonlight and Sunshine exchange media and input
   directly. No frames pass through the coordinator. The coordinator can go
   offline during a stream. New cluster launches require it to be reachable.
   External destinations and the computer picker work independently.
5. **Remove a server.** The coordinator rejects subsequent requests with that
   identity. Hosting agents check active, previously paired workstations once
   a minute. They remove only Sunshine clients named `Xur cluster <member ID>`
   for departed members. A connectivity failure defers cleanup. Leaving a
   cluster or confirmed rejection of a host's membership clears its managed
   pairings on the next successful cleanup. Existing streams can outlive the
   membership change. Stop the hosting workstation for immediate isolation.

The dedicated machine protocol uses direct HTTPS on TCP 8443, pinned manager
certificates, source IP checks and per-member credentials. Invitations and
pairing requests are never sent to an HTTP redirect or a configured proxy.
The local control service and agent read private membership state from
`/var/lib/xur/cluster.json`. Profiles, browser directory responses and recovery
backups exclude membership credentials. Manager login, local account setup,
API keys and profile-switching policy remain local to each server. The machine
protocol grants no general shell, file or manager session.

Use stable private addresses and direct routing between all members. A changed
address or certificate requires fresh enrollment. If the coordinator is lost,
disconnect locally and recreate the cluster. Saved targets must be reselected
for machines that receive new IDs. There is no automatic coordinator failover.

## Proposed server links

When creating or editing a link, put **Expire after inactivity** under
**Advanced**, collapsed by default. Each link defaults to **3 months**.
Choosing **Permanent** disables automatic expiry. The owner can revoke any
link at any time. The one-time pairing invitation still expires separately.

Count inactivity from creation until the first successful use. Each successful
use, such as starting a Moonlight stream, resets the timer automatically.
Background discovery and health checks leave the timer unchanged. After expiry,
the owner must pair the servers again to restore that link.

## Recommended next steps

| Order | What the owner would see | Benefit and design constraint |
| --- | --- | --- |
| 1 | One list of machines, assigned and available GPUs, free VRAM, active profiles, model locations and service health | Answer “Where can this run?” without opening each manager. Report when data was last observed. Keep time-series history in each server's local VictoriaMetrics. |
| 2 | A single **Play in living room** profile | Wake the studio PC if supported, preview changes on both servers, start the chosen gaming desktop, wait for readiness, then connect the TV. Show conflicts before stopping another user's work. Retry failed steps without restarting successful ones. |
| 3 | A cluster model endpoint and a choice of compatible machines | Route new requests to a healthy replica near its model data. Keep active streams on their originating host. Include GPU compatibility, VRAM, available storage and transfer cost in placement. |
| 4 | A maintenance view with drain, update and recovery actions | Move new work away from a server, let active requests finish and verify health before updating the next machine. Preserve local control if a network partition interrupts the operation. |

For remote changes, let the owner authorize a specific operation once from one
manager. Each destination should validate its own current profile revision,
device reservations and permissions before acting. Record who requested it,
what changed and which steps succeeded. Pick an explicit successor and a
recovery procedure for the coordinator before making unattended jobs depend
on it. Avoid distributing administrator passwords or a universal API token.

GPU memory stays on its physical host. Placement can choose the right GPU
and route work to existing replicas. A workload needs explicit support for
distributed execution to span hosts. Starting a desktop elsewhere does not
transfer the running game, its files or the user's session.

## Validation boundary

The automated suite exercises real pinned HTTPS between three local test
managers and substitutes their workstation agents and native launch commands.
Chromium exercises the rendered roster, preselected, external and unavailable
targets, and profile submission without a workstation identity. The tests
simulate display handoff, a closed client and boot restoration. A physical
acceptance run on two Xur machines is still needed. Verify the first Fedora
package download on a receiver without a workstation, direct EGLFS and
KMSDRM startup, controller and audio assignment, return to the console after
both exit and failure, app list and pairing on a second
Sunshine port, fullscreen video, reconnect after reboot, external PIN entry,
and removal of managed pairings while preserving a manually paired device.
