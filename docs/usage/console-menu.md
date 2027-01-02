# Console menu

The installed console and interactive `xur` command show the server name, web
manager addresses and login details above five choices. The loaded profile
appears when local profile access is enabled.

| Key | Menu | Available actions |
| --- | --- | --- |
| 1 | **Thin clients** | Moonlight, Steam Link, Start on boot |
| 2 | **Switch profile** | Choose a saved profile or unload all workloads |
| 3 | **Network & login** | Tailscale QR, Wi-Fi, Wired network |
| 4 | **System** | Updates, Server name, Hardware, Logs |
| 5 | **Power** | Display power (CEC), Reboot, Shut down |

The installer offers **Setup and installation**, **Network settings**, **Hardware**,
**Logs**, and **Power**. Web management and Tailscale begin after installation.

Under **Power → Display power (CEC)**, choose a console display and
send **CEC screen off** or **CEC screen on**. Workloads keep running. The first
controller action or key wakes a display put in standby through Xur. See
[display sleep and HDMI-CEC](display-power.md) for adapter requirements.

On the physical console, use arrows or a number to select a row, then Enter.
Escape or 0 returns to the parent screen. PgUp/PgDn scroll long status content.
The text menu accepts a row number followed by Enter; 0 returns or exits.

An Xbox One controller can also operate the physical console once Linux detects
it as a gamepad. Connect it by USB, or use an already paired Bluetooth connection
or wireless receiver supported by the host. No menu setting is needed; connecting,
disconnecting and reconnecting a controller while the menu is running is supported.

| Controller control | Menu action |
| --- | --- |
| D-pad up/down or left stick up/down | Select a row; hold to repeat |
| A | Open or confirm the selected row |
| B | Back or cancel |
| LB / RB | Scroll backward / forward through long content |

A and B require a new press for each action. Reboot, shutdown and disk erasure
keep their existing confirmation screens and default to Cancel or No.
Bluetooth pairing is configured outside this menu.
Controllers assigned to workstation seats, including streaming input,
do not control the setup menu. Input is accepted while the setup or log terminal
is active, and paused while another terminal or workstation desktop is active.

Text fields such as server names, IP addresses and Wi-Fi passwords also support
a two-stick keyboard. Hold **LT or RT**, point the **left stick** at a character
group, then point the **right stick** at a character within that group. The left
wheel is the most significant digit; the right wheel is the second digit.
Both wheels show their choices and the selected character is previewed locally.
**Release the trigger to type that character once.** If both triggers are held,
release both. Centering either stick or pressing B while holding the trigger
cancels the character without leaving the text field.

Holding a trigger opens a centered overlay over the dimmed menu. Your current
text appears above two wheels; highlighted sectors and stick-position dots show
each selection, with the character preview between them. Each wheel's center
means cancel. Releasing shows **Typed** feedback for half a second; the overlay
stays open for 1.2 seconds between gestures. Password text and Typed feedback stay
masked. Small terminals use compact wheels or a selected-group strip so the
preview, text and cancellation controls remain visible. Keyboard entry dismisses
the overlay, and field changes or controller disconnection clear it immediately.

**LB/RB** cycle lowercase, uppercase, numbers and symbols. Letters and symbols
use six slices per wheel; numbers use four, the minimum needed for ten digits.
Slices start at up and proceed clockwise. Empty combinations insert nothing.
**X** deletes, **Y** inserts a space, and **A** submits the field after the trigger
is released. **B** without a held trigger cancels the field. A normal keyboard
continues to work. Password text stays masked, and diagnostic console snapshots
omit the transient character preview. Waking the display, reconnecting a
controller, changing fields or recovering an input overrun cancels an unfinished
typing gesture; start a fresh gesture to type.

## Thin clients

On an installed server, open **Thin clients** on the physical console or in
the interactive `xur` menu. Choose **Moonlight** for a PC running Sunshine or
**Steam Link** for Steam Remote Play. No profile, desktop login or browser
setup is required. The app opens on a display connected to the Xur server.

1. Highlight the client and press **A** or **Enter**. For **Moonlight**,
   choose a workstation shared through [Links](moonlight-client.md#connect-xur-servers-you-own)
   or select **Open Moonlight picker** to find a computer yourself. If there
   are no linked destinations, the picker opens directly. For a stopped
   workstation, load its profile on the host and select **Refresh** here.
   If several displays are available, choose the TV or [seat](seats.md)
   you want. All outputs on the same GPU go together.
2. The first launch needs internet access. The menu shows setup progress
   while Xur installs the client. If installation fails, check the message,
   fix the problem and select the client again.
3. For a linked workstation, Xur handles the PIN and opens **Desktop**
   in fullscreen. When using the native [Moonlight](moonlight-client.md)
   picker, choose the gaming PC and approve the PIN on the host.
   For [Steam Link](steam-link-client.md), enter the PIN in Steam.
4. Quit the app to return to the console. In Moonlight you can also press
   both sticks straight down on the same controller and **hold L3 + R3 for
   three seconds**. This works even if a dialog ignores the buttons. If the
   controller went to sleep, reconnect it and release both sticks first.
   The shortcut closes only the local Moonlight client on that display.

   Ending a stream can leave the app open. The next launch reuses the
   installation, preferences and pairings for that client and seat, or for
   that GPU if it has no seat.
   Each linked workstation, the native picker and clients launched from
   profiles keep separate pairings.

The first display session gets unassigned controllers, keyboard, mouse and
built-in audio. Display audio follows the GPU. Existing workloads keep
running. If a display is busy, the menu names its owner. A second session
needs another GPU and its own available input devices. No profile is created
or changed. Quit the client before loading a profile that needs its hardware.

[XLeRobot](robotics.md) reserves all gamepads while running, even when the
TV's GPU is free. An interrupted unload can leave a **pending** entry.
If Xur confirms the container is gone and the gamepads are free, that
entry does not prevent a launch.

Thin clients cannot start while robotics has the gamepads reserved. Use a
keyboard to open **Switch profile** and choose a profile without robotics,
or choose **Unload all** to run without a profile. Review which workloads
will stop before confirming. Once the change finishes, select **Back to
Thin clients** and choose the app. If the gamepads remain reserved after
unloading, check the robotics service and select **Refresh**.

**Thin clients → Start on boot** lets you enable or disable each client.
Startup is off by default. Choose the display if prompted. The client opens
its computer picker on the next boot. Quitting it or restarting Xur leaves
it closed for the rest of that boot unless you open it again. Starting both
clients requires separate GPUs and a seat with its own controller or keyboard
for at least one client. If a saved display is unavailable, Xur leaves the
other displays alone.

Anyone who can use this console can access its paired computers and the
workstations shared with it through Links. To disable console launches and
automatic startup, select **Web manager only** under **Settings → Profile
access**. To withdraw linked access, turn off Moonlight sharing on the host
or remove the link. Revoke manual pairings separately on the gaming PC.

## Updates

**System → Updates** shows installed versions, the selected Xur channel, and the latest
Update All progress and results. Choose **Update All** to check and stage OS
updates, then check and update Xur. Each component reports its own result, even
if the other fails. The job survives manager restarts. It never reboots
automatically or restart running model engines. Engines check their latest
upstream image at the next start; selected model weights and settings are retained.
An existing queued OS deployment is preserved.

The screen refreshes every five seconds while open. After a manager restart,
reopen Updates to see the persisted operation. If status cannot be loaded,
**Refresh status** retries. Conflicting update actions remain unavailable while
another update runs. The console displays rejected requests and retains those
messages through background refreshes.

**Xur application** and **Operating system** retain individual check and update
actions. Rollback appears only when a previous version exists; an already queued
OS deployment must be completed before another can be staged. Automatic OS
updates use explicit **Pause** and **Enable** labels. Select the Xur update
channel in web **Settings → Update channel**.

When an OS change is queued, **Reboot to finish** appears in Updates and the OS
screen. **Power** also offers reboot and shutdown. Both require a confirmation
that defaults to Cancel and explains that running workstations and AI services
will stop. Cancelling returns to the screen where the action began.

Noninteractive commands keep their explicit behavior:

```bash
xur update-all status --json
xur update-all start
xur application-updates status --json
xur updates status --json
xur reboot
xur shutdown
```

The power commands above execute directly; confirmation belongs to the
interactive menus. Update All's local HTTP routes are `GET /local/update-all`
and `POST /local/update-all/start`, available only through the root-private
control socket. Update routes reject installer mode.

## Wired network

**Network & login → Wired network** edits IPv4/IPv6 addresses, gateway and DNS, with a
two-minute keep/revert window. See [networking and answer YAML](answer-file.md).

## Initial server setup

The initial setup boot prompts for the **server name**. Enter a hostname using
letters, numbers and hyphens, then save. It persists through installation and
later boots. Escape skips the prompt for now. **System → Server name** lets you set or
change it later. Saving the name is required before disk approval. New Tailscale enrollment uses the saved name, and renaming an
already-enrolled server updates its advertised Tailscale name when available.
Disk installation still requires its own explicit approval.

## Wi-Fi

On the installed system, you can also configure Wi-Fi in the web manager under
**Settings → Manage Wi-Fi and IP settings → Wi-Fi** (`/settings/network`).
Keep Ethernet or another reachable connection active while setting it up. Enable
Wi-Fi if needed, choose **Scan for networks** for the adapter you want, select an
SSID, and enter its password. Open networks connect without a password. The page
shows connection errors and the new address after a successful connection. If
you change the Wi-Fi connection used by your browser, reconnect at the new address
and refresh to check its status. Wi-Fi setup uses the same saved profiles and
failure recovery as the console.

Choose **Network & login → Wi-Fi** after installation or **Network settings →
Wi-Fi setup** on the installer. With one adapter, Xur opens the nearby
network list directly. With multiple adapters, choose the interface first. If
Wi-Fi is off, select **Enable Wi-Fi**; hardware airplane-mode switches must be
unblocked on the machine.

Select an SSID from the signal-strength list. WPA2-Personal and WPA3-Personal
networks prompt for a password; open networks connect directly. Password input
is hidden on the physical/serial console and interactive `xur` terminal. Spaces
in passwords are preserved. Enter connects; Escape cancels (or `/cancel` in a
line-oriented session). Long network lists remain navigable with the arrow keys.
Use **Scan again** to refresh the list. WEP, enterprise authentication and hidden
SSIDs require separate configuration.

Successful connections are saved for automatic reconnection and copied into the
installed system. Failed activation restores the previous connection. Credentials
are stored in NetworkManager profiles with owner-only permissions and are never
included in process arguments or console frames. The answer YAML schema remains
for wired IP configuration; Wi-Fi credentials are entered in this menu.

## Display behavior

The physical console uses 16-pixel text at 720p, 32-pixel text at 1080p and
1440p, and 64-pixel text at 4K. Cloned displays on one GPU use a size that
fits the smallest screen. Serial terminals keep their own font settings.

When enrollment completes, the status screen shows the Serve login QR if
there's room. Choose **Network & login → Tailscale QR** to open it on its own screen.
Display clients check for changes every 100 ms, reuse unchanged frames, and
redraw only changed rows. Serial writes run outside the menu lock so a slow
serial terminal does not hold up local input.

**System → Logs** stays on the menu's input terminal. Press Enter, Escape or 0
to return to **System**. PgUp/PgDn scroll the log. The separate Alt+F2 log
terminal also accepts Enter or Escape to switch back to the menu.

Tailscale connection and HTTPS proxy status are shown separately. Xur checks and
restores its private Serve route after reconnecting or restarting, and shows the
login QR once that route is configured. If tailnet HTTPS is unavailable, the
console explains the issue and retains the LAN management addresses.

Network addresses update in place when a cable is connected, DHCP supplies an
address, or an adapter disappears. Link/address notifications trigger an immediate
refresh, with periodic refresh as a fallback. You do not need to leave and reopen
the status or network screen.

## Setup without a browser

On installer media, choose **Setup and installation**. Set the server name,
configure wired networking or Wi-Fi, then review and approve a disk. Saving the
name opens networking immediately. **Continue to disk selection** advances from
networking or a successful Wi-Fi connection. Back moves to the previous step;
reopening setup during installation returns to progress.
Internet is required for the Bazzite download. There is no live web listener
or Tailscale enrollment. After reboot, use the console access code in the
browser to create the required administrator account. This supports Chrome
generated passwords without entering them at the console.

**Choose installation disk** lists model, size, device path and disk identity.
Boot media and other blocked disks cannot be selected. Review the erase plan and
unaffected disks, then choose **Yes** at the erase confirmation. **No** is selected by
default; Enter on No, Escape or 0 cancels.
Cancellation, an expired plan or a changed disk identity requires a new review.
Progress updates in the console; completion offers a separately confirmed reboot.
Failures never automatically retry disk erasure. Choose **Installation logs** on
the progress screen to read Anaconda, storage, download and Xur configuration
errors. **More lines** / **Previous lines** navigate the report; **Back to progress**
returns without restarting installation. Capture the error before rebooting:
live logs are temporary. Retrying requires rebooting the installer and reviewing
and approving the disk again. Locked LUKS containers are not
opened to search for answer files; they are listed as skipped and do not block
selection of an otherwise eligible disk. Erasing that disk destroys its encrypted
data. Invalid or ambiguous answers and actual discovery errors still block setup.

The installer starts the bundled app without waiting for internet. Update checks
run separately and report their status without restarting setup. A saved server
name is required before starting Tailscale enrollment from either console or web.

Wi-Fi pages identify the adapter, driver, firmware, state and NetworkManager
reason. An unavailable adapter shows **Refresh adapter** and troubleshooting
details immediately; it does not start a scan until ready. Scans show progress
and allow Back while waiting. An initial empty result is checked again, and scan
failures are distinguished from completed scans with no named networks.

## Idle screen

After ten minutes without keyboard or controller input, the setup console puts its monitors
into power-save, including while logs or installation progress are changing.
Displays without power-save support show a completely black screen. The server
and installation continue running. The first key or mapped controller action only wakes the display; press
again to operate the menu. Waking can take a few seconds while the monitor
restores its HDMI or DisplayPort connection. Xur retries the wake and redraws
the menu after one, three and seven seconds. Workstation desktops keep their
own idle settings.

The display console selects the monitor's preferred mode instead of inheriting
firmware timing. Connected outputs that stay disabled or in display power-save
receive up to three recovery attempts, including when another output is healthy.
Xur also watches for stalled frame updates even when the driver reports the
display as on. Recovery restarts only the affected GPU's console.
Workstation-owned GPUs are excluded from console recovery.

After a detected display failure, that GPU keeps its video signal on and shows
a black screen when idle for the rest of the boot. This uses more monitor power
but avoids repeating a failing sleep/wake cycle. Restarting Xur retains this
fallback; rebooting returns to normal power saving. On both installer media and
installed systems, a known AMD startup display timeout also triggers a one-time
HDMI reprobe with 1080p timing when all connected monitors support it.

Software cannot confirm that a physical monitor is showing an image. A persistent
“no signal” after recovery still needs display diagnostics and a cable/input check.

On installation failure, Xur tries to save a new `xur-diagnostics-*.txt` report
to a writable installer USB filesystem. Progress shows whether saving succeeded.
**Save logs to USB** also lets you select a writable USB volume after installation
stops. Reports contain Anaconda and configuration log tails, the bundle identity,
and display/kernel diagnostics; credentials are redacted. Files are flushed to
the drive, and drives mounted only for export are unmounted afterward. Existing
files are kept, and the approved installation disk is excluded.

Read-only media (including raw/DD ISO filesystems) cannot store reports. Insert
a second FAT32 or exFAT USB drive and choose **Refresh USB drives**. Xur does not
format drives or change their read-only protection to save logs. Save before
rebooting, which clears live logs.
