# Play on a Xur Steam Link client

To play without creating a profile, choose
[Thin clients → Steam Link](console-menu.md#thin-clients) on the installed
console. Follow the pairing steps in Steam Link. Use the profile setup below
to include Steam Link in a saved group of workloads.

Use **Steam Link client** to play games from a PC running
[Steam Remote Play](https://store.steampowered.com/remoteplay) on a TV or
monitor connected to Xur. Steam Link runs fullscreen directly on the selected
GPU. The receiving PC needs no desktop login, local Steam installation,
Sunshine service or Xur server link.

## Connect the first time

1. On the gaming PC, sign in to Steam and enable **Steam → Settings → Remote
   Play**. Keep Steam running and put both computers on the same network for
   discovery.
2. On the receiving PC, open **Profiles**, create or edit a profile and
   choose **Steam Link client**. Select the TV's [seat](seats.md) or use
   **Custom hardware → Display GPU** to select the GPU wired to the TV.
   Each simultaneous client or workstation needs its own GPU.
3. The primary session receives unassigned input and built-in audio. For custom hardware, use
   **Controllers, USB devices, hubs and audio** to change
   [device assignments](controllers.md). Have a keyboard or controller
   available at the TV for setup.
4. Save and load the profile. The first launch needs internet access and
   space to install the stable [Steam Link Flatpak](https://flathub.org/en/apps/com.valvesoftware.SteamLink)
   and its runtime. Later launches reuse the installation.
5. On the TV, choose **Get Started**, select the gaming PC and enter the
   displayed PIN in Steam on that PC. If discovery misses it, choose
   **Other Computer** and follow the pairing instructions. Use Steam Link's
   settings on the TV to adjust streaming quality or change computers.

By default the client opens Steam Link's own interface. Once paired, enable
**Connect automatically to the selected computer on launch** in the profile
to request [automatic connection](https://steamcommunity.com/app/353380/discussions/10/834999160768888600/).
Anyone who can use this client can access its paired computers. Revoke the
pairing in Steam on the gaming PC when you no longer want to allow access.

## Exit and reconnect

**Running** means Steam Link is open, including its setup screens. Ending a
stream can leave the app open. Quit Steam Link to return to the Xur console.
Load the profile again to reopen the client. A selected profile starts again
on the next boot. Unload it to release its reservations and cancel that
automatic start.

If startup fails, check the workload logs, the display connection, free space
and access to Flathub, then resume. If the app opens but cannot find the host,
check Remote Play and network reachability from the receiving PC.

## Saved pairings and updates

Xur creates a private account under `/var/home/xursteam…` for this workload.
Profiles that reuse the same workload also share its paired computers.
Its installation, settings and pairings survive changes to the automatic
connection option and profile unloads. Deleting a profile leaves that home
intact. [Configuration backups](configuration-backup.md) exclude it.

To update independently of Xur, a host administrator can read the `User`
property of the running `xur-steam-link-client-….service` unit. Quit Steam
Link, replace `ACCOUNT` below with that user and run the following command
with internet access. Reload the profile after the update.

```sh
runuser -u ACCOUNT -- flatpak --user update
```
