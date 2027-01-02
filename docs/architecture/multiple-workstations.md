# Multiple workstations

Profiles support simultaneous native Plasma desktops on separate GPUs, with a
distinct Unix user and logind seat for each workstation. Source implementation
and physical isolation acceptance are tracked separately below.

## Sessions and streaming

Each workstation starts `startplasma-wayland` under its own PAM session and
`user-UID.slice`. KWin uses that workstation's DRM card, including in headless
mode. There is no shared Plasma login-manager configuration. Stopping a desktop
terminates only its user, Sunshine and virtual monitor; it does not change VTs.
An already-running desktop from the previous login-manager implementation must
be reloaded once to move to its dedicated seat.

Sunshine retains each workstation's reserved port, certificates and paired
clients. LAN/WAN encryption remains required. Its service has an exact device
allowlist for that GPU and virtual input creation. Per-user ACLs replace global
`/dev/uinput` ownership changes. Desktop applications do not inherit access to
`/dev/uinput` or `/dev/uhid` from the user slice.

Device access grants tolerate a restrictive ACL mask left by session cleanup
only when raising it to read/write leaves every other named user's and group's
effective permissions unchanged. Receipts retain the original mask and user
entry across retries. Teardown restores that mask when it is still safe, keeps
concurrent grants intact, and tolerates entries already removed by logind.
Conflicts name the actual device, mask and restricted entry; the display
diagnostics report includes numeric ACLs for DRM, input, audio, hidraw, uinput
and UHID nodes. These checks use real ACL tools on temporary test files; live
profile switching still needs verification after installing the updated agent.

`tools/Xur.Input/seat-input.c` tags Sunshine's uinput and UHID devices before
creation. Udev matches the stable workstation seat tag, including before the
first input event. The reconciler also adds those interfaces to the matching
user slice. Unknown virtual-input identities never fall back to primary.
The interposer is compiled into the streaming bundle by `prepare-streaming.py`;
the build host needs a C compiler and Linux input headers.

## USB and audio

A [named seat](../usage/seats.md) binds one display GPU to controller and USB
identities. A profile stores the seat ID and the resolved hardware for each
workload. A hardware edit writes the seat and all affected profile revisions
in one SQLite transaction. The loaded snapshot and previous revisions keep
their original assignments. A primary with a named seat explicitly claims
its USB selections. Custom primary USB selections remain dormant until the
workload gives up the primary role.

The profile editor offers individual devices, external hubs and one primary
workstation. Hub assignments include input, controller/hidraw and audio
interfaces of descendants. They do not grant raw USB, cameras, disks, or
controllers. USB 2 and USB 3 branches of a hub may appear separately.

Matching uses vendor/product/serial where available. Unique serials survive
reboots and moving ports. Otherwise the controller/port chain is used, without
transient USB bus numbers. Identical serial-less devices cannot reliably follow
arbitrary port moves; reconnect them to their assigned port. Duplicate serials,
overlapping hub claims and incomplete discovery do not grant ambiguous devices.
Disconnected saved selections remain visible and reserved.

The primary receives unassigned input and built-in audio. Display audio follows
its GPU's sibling PCI function, and USB audio follows its device or hub. A lone
legacy station is implicitly primary; multiple stations require an explicit
primary to receive unassigned devices. PipeWire defaults prefer available USB
sinks, then display audio, then built-in audio. When Sunshine selects a virtual
output for a Moonlight stream, Xur leaves it selected through controller
changes and periodic device checks. Hardware preferences apply again when
Sunshine restores the local output. Xur does not move existing audio streams
between outputs.

`/var/lib/xur/station-seats.json` stores the full profile's peripheral intent,
including failed station starts. A two-second reconciliation loop rediscovers
nodes, refreshes exact cgroup permissions/ACLs and udev seat properties, and
records allocations under `/run/xur/seats`. Device inode changes trigger ACL
renewal after hotplug. Workstations and Diagnostics report allocation problems;
`GET /api/station-allocations` is also available with monitoring API scope.

When a controller connects, sleeps or wakes, Xur keeps existing grants for
unchanged devices and applies the user slice's device list in one request.
If only input or HID rules changed, Xur refreshes just those subsystems.
This avoids briefly revoking Moonlight's HDMI access as a second player joins.
Connecting a headset that adds an audio device still triggers an audio check.

Physical input rules assign both `/dev/input/eventN` and its sysfs `inputN`
parent to the same workstation seat: libinput reads the event node's seat while
logind checks access against the parent. Regression coverage checks both rules;
physical keyboard/controller routing still needs acceptance on the candidate.

Profiles also select individual controllers independently of USB ownership. A
controller's explicit owner takes priority over its receiver/hub's owner, so
several controllers on one Xbox Wireless Adapter can serve different desktops.
Selections apply to the primary as well as secondary stations. Discovery groups
event, legacy joystick and controller-specific HID/audio nodes through their
physical input/HID/GIP parent; shared radio ancestors are never granted. Serial
identities survive changes in receiver slots and input node numbers. Unidentified
wireless controllers cannot use transient slots as saved identities and remain
unallocated when a profile splits controllers. See the
[controller guide](../usage/controllers.md) for driver requirements, Steam
Controller limitations and hardware acceptance.

An assignment or effective-primary change restarts the existing desktops before
transferring peripherals: changing cgroup rules alone cannot revoke an already
open device handle. Removing a secondary with no USB claims keeps an unchanged
explicit primary running. Models remain independent. A failed prior seat stop
blocks replacement of peripheral intent. Older app bundles without
`multiseat-v1` cannot be selected once the new seat manager has been used.
Using individual controller assignments also records the persistent
`/var/lib/xur/controller-assignments-v1` compatibility marker; the updater rejects
bundles without `controller-assignments-v1` after this feature has been used.
The updater also checks saved profile documents before their first load, so a
rollback cannot discard controller selections that have not yet been applied.

## Parallel profile execution

Loading and unloading use at most four pipelines. Each old workload drains
before it stops. New workloads wait for conflicting IDs/GPUs and workstation
seat handoffs. Independent starts and health checks overlap. Cache writes are
locked by artifact hash, without serializing independent model health checks.

Completed actions and individual errors are durable in SQLite. Healthy routes
become available while siblings are still starting or have failed. Unchanged
routes retain exact instance identity. Resume retries unfinished work and keeps
successful instances. Cancel stops dispatching queued actions and lets already
claimed actions finish, reporting the resulting partial state. Successful
workstations are also restored independently after reboot.

## Validation and limits

Fast tests cover profile concurrency, bounded dispatch, failure isolation,
resume/cancel, real engine processes and gateway streaming, device inventory and
policy, seat launch arguments, udev routing, fake-device input interposition,
rollback compatibility and desktop/mobile assignment controls.

`tests/Xur.Media.Tests/check-native-seats.py` remains a separate architecture
experiment. It starts two real Plasma sessions on two virtual GPUs, then stops
one and checks the other's compositor/shell PIDs. It predates the profile-loader
integration and is not an acceptance test for the whole feature.

Physical acceptance is still required: load two distinct users/GPUs through the
profile UI; pair two Moonlight clients; verify keyboard, mouse, controller and
audio isolation; move a serial-bearing hub; unplug/replug devices; reboot; stop
one desktop and confirm the other remains usable. Single-workstation Moonlight,
input, game rendering and audio were subsequently confirmed on an RTX 3090;
that does not complete this simultaneous-workstation acceptance checklist.
Separate desktops on outputs of a single GPU are not supported.

References: [systemd device properties](https://github.com/systemd/systemd/blob/main/src/core/dbus-cgroup.c),
[Sunshine v2026.914.233613 input adapter](https://github.com/LizardByte/Sunshine/blob/v2026.914.233613/src/platform/linux/input/virtualhid.cpp),
[libvirtualhid v2026.914.1218.10 backend](https://github.com/LizardByte/libvirtualhid/blob/v2026.914.1218.10/src/platform/linux/uhid_backend.cpp).
