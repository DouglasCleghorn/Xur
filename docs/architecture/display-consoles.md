# Consoles on unassigned displays

See the [console menu guide](../usage/console-menu.md) for updates, power actions,
and keyboard/controller navigation.

Each connected output on an unassigned GPU displays the shared terminal menu.
Loading a workstation or standalone streaming client releases the console on
its selected GPU. Other cards retain their consoles. All connected outputs on
the selected card belong to that session. Concurrent display workloads use
different GPUs and logind seats. See [multiple workstations](multiple-workstations.md).

The [Moonlight client](../usage/moonlight-client.md) and
[Steam Link client](../usage/steam-link-client.md) use KMSDRM exclusively.
On each launch Xur finds a connected DRM card on the assigned
GPU. Qt EGLFS uses that card for the picker and pairing dialogs. SDL uses its
numeric card index for streaming. Xur clears desktop display variables and
uses Qt's evdev input handlers within the restricted user slice. The native
client opens the PAM session on its own logind seat.
There is no compositor fallback. Workstation sessions still use KWin.

For Steam Link, the workload account installs the stable Flathub app and
runtime with Flatpak's per-user installation. The EGLFS configuration lives
in the app's private configuration directory. Flatpak exposes the udev
device database read-only for input discovery and disables the X11 and
Wayland sockets. Steam Link manages its own computer picker and pairing.
An offline VM test with two virtual GPUs verified fullscreen startup on the
second GPU. Both a virtual keyboard and a virtual Xbox controller navigated
to the computer picker. Steam Link opened a stereo 48 kHz stream to a
PulseAudio null sink. Pairing, gameplay, hardware decoding, physical
controllers and audible output still need hardware testing.

For Moonlight, the app list, pairing and stream run sequentially so only one
process claims the display at a time. The workload account downloads the
signed Fedora package and its missing dependencies into its private home.
DNF resolves packages for the host's
Fedora release. Xur verifies RPM signatures and digests against that release's
local signing key before extraction. The installer checks library resolution
and the Qt display plugins before switching the active runtime. It never
installs packages into the host image.

The agent checks the client unit every two seconds. After a local exit it
rechecks the workload and unit under the same locks used by profile changes,
stops the remaining processes and restores the console. The saved boot marker
includes the current boot ID so restarting the agent leaves a closed client
closed. Unloading the profile clears the marker. In a mixed profile the
remaining sessions keep their device boundaries, including reservations for
disconnected or stopped peers.

The installed [Thin clients menu](../usage/console-menu.md#thin-clients) uses
the same native clients. It prepares packages under the private client account
before releasing the console. A local launch reserves its GPU during setup,
then uses the live seat registration in `/run/xur/seats` until the client
exits. The profile planner sees those reservations when checking a proposed
change and excludes them from its stop list. The agent merges them with
profile seats during device reconciliation without writing them into the
profile seat file or creating a profile boot marker.

Control stores an opt-in startup choice per app with the last attempted
boot ID. When starting both apps, it starts the seat with dedicated input
first so the other session can take the remaining devices. The launcher
checks current console permissions, connected outputs, seat ownership and
active workload reservations again at startup.

The agent manages a small kmscon child per unassigned display adapter. It uses
DRM 2D software rendering, without an idle desktop or 3D compositor. Outputs on
the same card clone the menu. Connected DRM cards are discovered through the
existing PCI/VMBus/platform inventory, including virtual adapters.

A native client reads the shared Spectre.Console frame through the root-private
control socket every 100 ms. Unchanged frames are cached and only changed rows
are written to kmscon. Slow serial writes do not hold the shared menu lock.
It retains the last complete frame during manager reconnection;
no frame, access code or QR is written to its journal. Keyboard navigation stays
on the existing local VT, and serial access remains available. While a desktop
owns the local keyboard, the other screens continue displaying the menu.

The control service also reads gamepad evdev devices on seat0, using the
[Linux gamepad mappings](https://docs.kernel.org/input/gamepad.html) for Xbox One
USB and HID controllers. A shared input gate routes D-pad/left-stick navigation,
A/B and bumper scrolling through the same menu handling as keyboard input.
Discovery repeats while the menu is running; disconnection closes the descriptor
and reconnection starts with the current button/axis state. Stick hysteresis
filters drift, and only navigation/scrolling repeat. A/B require fresh presses.
After an evdev queue overrun, queued events are ignored through SYN_REPORT and
the current state is queried before accepting more input, following the
[evdev synchronization protocol](https://docs.kernel.org/input/event-codes.html).

Gamepad readers use nonblocking, read-only descriptors without exclusive grabs.
They close when the active VT leaves tty3/tty2, or when udev seat ownership or
device identity changes. Missing udev records and `xur/` synthetic input are
excluded. Seat ownership is rechecked before dispatching input, so a workstation
controller cannot operate the setup menu. Display children still have no input
devices. Bluetooth pairing remains outside gamepad navigation.

In text fields, a packet-synchronized two-stick keyboard normalizes all four
stick axes using their reported ranges. The left wheel selects the high digit
and the right wheel the low digit of a character index. Each alphabet uses
`ceil(sqrt(character count))` slices: six for lowercase, uppercase and symbols,
four for numbers. Trigger hold previews; trigger release inserts once. Radial
and angular hysteresis stabilize selection, and centered sticks or unused
combinations cancel insertion. Bumpers switch alphabets; X deletes and Y inserts
a space. All printable ASCII characters remain available, including passwords
with spaces and punctuation. Ordinary keyboard entry also remains available.

Controller text input uses complete SYN_REPORT packets so the trigger release
sees both stick coordinates from the same packet. Wake, text-field transitions,
disconnects and overruns cancel pending gestures. Held buttons and triggers in
state snapshots require release before rearming. The local preview is rendered
separately from diagnostic snapshots, and entered secret text remains masked.

The keyboard overlay is composed into the shared terminal frame, with a dimmed
backdrop, highlighted radial sectors, quantized stick-position dots and character
feedback. Each overlay row remains in the same column-1 chunk as its background
row so the native client's incremental painting cannot overwrite an unchanged
overlay. Compact frames retain the selected character and controls. Feedback
lasts 500 ms and the released overlay lasts 1,200 ms; frame requests observe these
deadlines without animation tasks, input activity or diagnostic revisions.
Password feedback is masked, and context changes and disconnection clear the
overlay instead of retaining a stale candidate.

The signed app bundle includes the renderer under `agent/console`, using the
existing installed executable labels. Each child receives only its assigned DRM
card through its systemd device policy, and no input devices. App updates restart
console children on the new bundle without taking over a running desktop.

Build with `python3 eng/build-console.py`. The pinned kmscon source, local
integration patches, native frame client, dependency versions and file checksums
are recorded in the cached runtime receipt. The build runs in the disposable
Fedora builder and is reused by `eng/publish.sh` when its inputs match.

The VM test `tests/Xur.Media.Tests/check-display-consoles.py` uses two real QEMU
DRM adapters and Plasma, checking console screenshots, selected-card handoff,
unchanged console PIDs on the other card, and three load/unload cycles. In that
VM a console used approximately 16 MiB of systemd-accounted memory and two
1280×800 32-bit scanout buffers. Actual display modes and drivers affect usage.

The agent scales Unifont's 8×16 pixel cells in whole steps, keeping at least
120 columns and 33 rows when enlarging the text. Both 1080p and 4K give a
120×33 console, including the margins for TV overscan. Cloned outputs share
the largest step that fits every preferred mode. Missing modes use the base
font. A changed font size restarts only the affected unassigned display
console. Serial terminals continue to use their own font settings.

Console reconciliation also compares the connected outputs, complete mode list
and a hash of EDID. A late mode list or monitor replacement restarts only the
affected unassigned GPU's console, even when font size is unchanged. If any
connected output remains disabled or in DPMS Off while the console service is active, recovery
waits 15 seconds and permits at most three restart attempts, at least 30 seconds
apart. Timing uses a monotonic clock. All outputs must remain healthy for 60 seconds
before the restart budget resets, so briefly healthy flags after a restart cannot
create a recovery loop. Workstation-owned and handoff GPUs
are excluded. This does not diagnose every HDMI cable, firmware or driver fault;
physical AMD HDMI recovery still requires hardware testing.

The native client checks renderer progress once per second while awake. Successful
page flips reset each output's stall counter; ten checks without progress publish
a root-private `console-fault-<GPU hash>` marker. A healthy output cannot hide a
stalled sibling. The agent includes this marker in bounded recovery even when
sysfs reports enabled/DPMS On. Rejected page flips propagate their error and can
retry, instead of waiting forever for a completion event that will never arrive.
Markers contain only a fixed error message, never terminal frames or credentials.

Both installed systems and installer media also check for the specific AMD
`REG_WAIT timeout` / `disable_crtc` startup failure on the affected PCI function.
After 15 seconds, one recovery per GPU per boot reprobes connected HDMI outputs
and selects 1920×1080 when every connected output supports it. Its receipt and
mode choice survive agent restarts. Healthy boots do not get speculative resets.

After ten minutes without local keyboard or controller activity, the control service returns
a black frame with an explicit power-save header over its root-private socket.
The native client sends the corresponding OSC to its kmscon child, which sets
DPMS Off on its assigned displays. Displays without DPMS support retain the
black frame. The renderer continues reading its PTY while asleep so the next
keyboard or controller input can restore DPMS On and repaint the menu. Newly connected
outputs inherit the sleep state.

Wake sends DPMS On immediately and retries after one, three and seven seconds,
repainting the complete menu each time. Sleep cancels retries; failed or incomplete
frame responses and missing power headers cannot initiate them. Wake also reconciles
the renderer's pending-flip state with the backend before repainting.

After a detected failure requires console recovery, that GPU uses a black idle
frame with its video signal kept on for the rest of the boot. The root-private
`console-safe-power-<GPU hash>` marker preserves this fallback across console and
agent restarts. This consumes more display power but avoids repeatedly entering
a failing DPMS sleep/wake cycle. Other GPUs retain normal power saving.

The control service maintains a root-private `console-sleep` marker in its run
directory. Display recovery excludes deliberate sleep and resets its recovery
budget; the wake input removes the marker before menu handling, including disk
approval. Control startup clears stale sleep state. Frame polling, log updates
and network changes never count as input. The server and installation continue
running, and workstation desktops retain their own display power settings.
