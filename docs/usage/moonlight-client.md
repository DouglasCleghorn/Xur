# Play on a Xur Moonlight client

For a quick start without a profile, choose
[Thin clients → Moonlight](console-menu.md#thin-clients) on the installed
console. Choose the server and workstation from the list to connect using
an existing Xur link. Xur pairs automatically and opens **Desktop**.
For a different computer, use **Open Moonlight picker**. Without links,
the picker opens directly.

To return to Xur from **Thin clients**, click both sticks on the same
controller and **hold L3 + R3 for three seconds**. If Moonlight stops
responding after the controller sleeps, reconnect it, release both sticks,
then hold them down. Xur closes the local client and leaves the remote
workstation running. This shortcut is available only in **Thin clients**.

Moonlight scales its menus and pairing dialog automatically for TV viewing.
At 1080p the interface uses 1.5× scale, at 1440p it uses 2× and at 4K it
uses 3×. When displays share a GPU, the smallest connected display limits
the scale. Your stream resolution and frame rate stay the same.

Use a small Xur PC by the TV to play on a more powerful computer elsewhere.
The standalone **Moonlight client** workload uses KMSDRM to drive a connected
display directly. The receiving PC needs no Workstation profile, desktop login,
Steam or Sunshine service. The other computer runs the game.

## Choose how to connect

| Destination | What happens when you load the profile |
| --- | --- |
| A desktop on another Xur server you own | Xur checks its current address and streaming port, handles first pairing and opens **Desktop** in fullscreen. |
| **External server** | Moonlight connects directly to the name or IP, port and app you entered. Approve its PIN on that host the first time. |
| **Choose a computer in Moonlight** | The native computer picker opens. Use Moonlight's normal discovery, pairing and preferences. |

External servers work without a link. You can also use the external option
for an independent Xur server. Pairing in Moonlight grants no access to Xur services.

## Set up the receiving PC

1. Connect the display to the GPU you plan to assign. On the computer running
   the game, start Sunshine or load a Xur **Workstation** profile.
2. On the receiving Xur server, open **Profiles**, create or edit a profile and
   select **Moonlight client**. Choose the TV's [seat](seats.md) or use
   **Custom hardware → Display GPU** to select a GPU, including an integrated
   GPU if it drives your TV. A single client gets unassigned input and built-in
   audio automatically. For custom hardware, expand **Controllers, USB devices, hubs and audio** to
   change [device assignments](controllers.md). A client can share a profile
   with another client or a workstation on a separate GPU.
3. Select the destination. For an external server, enter a DNS name or IP
   without a scheme, brackets or port. Use the host's streaming port, usually
   `47989`, and the app name it publishes, such as `Desktop` or `Steam Big Picture`.
   Multiple desktops on one Xur server have different ports. Check the host's
   **Workstations → Connect with the Moonlight app** instructions.
4. For a fixed destination, choose resolution and frame rate. Leave bitrate
   empty to use Moonlight's default. Start with 1920 × 1080 at 60 FPS.
5. Save and load the profile. First launch needs internet access to download
   [Fedora's Moonlight Qt package](https://packages.fedoraproject.org/pkgs/moonlight-qt/moonlight-qt/index.html)
   and any missing libraries. Xur verifies the packages and stores them in
   the private local account it creates for this workload.
6. For an external server, enter the displayed PIN on the host and dismiss
   Moonlight's confirmation. Future loads reuse the pairing while it remains
   valid. To reconnect after closing the client, load the profile again.

## Closing, restarting and updating

**Running** means the native app is open, including the computer picker or
pairing dialog. Disconnecting a fixed stream leaves the remote app running.
Quit Moonlight to return the display to the Xur console. With the picker, ending
a stream can leave Moonlight open. Close that window to finish the session.

Closing the client leaves the profile selected. Xur restores it at the next
boot. Restarting the Xur agent during the same boot leaves a closed client
closed. Unload the profile to cancel boot restoration and release all of
its device reservations. Other running display sessions keep their assignments
until you change the profile.

Xur stores the native client, preferences and pairing keys in a private
`/var/home/xurmoon…` directory. Editing the destination or quality in the
same workload keeps that identity. Profile deletion leaves the home intact.
The account has no interactive login and stays out of Workstations and Files.
Xur reuses the installed client offline. After a Fedora release change the
next launch downloads packages for the new release. To request an update
sooner, a host administrator can read the `User` property of the running
`xur-moonlight-client-….service` unit. Substitute that account name for
`ACCOUNT` and run this command after the first successful installation.

```sh
runuser -u ACCOUNT -- sh -c 'touch "$HOME/.local/share/xur/moonlight/update"'
```

Close the client and reload the profile with internet access. Xur switches
to the new runtime only after the package checks succeed. The update leaves
preferences and pairing keys in place.

## Connect Xur servers you own

A link connects two servers directly. Each server decides what it shares.
For a living room client and a studio gaming PC, only the studio needs to
share its desktops. That includes the signed-in user's apps and files.
Review [profile switching access](profiles.md) on the receiving PC.

1. On the gaming PC, open **Links**. If servers are already listed, choose
   **Link a server**. Select a stable private LAN or Tailscale address.
2. Check **Share Moonlight desktops** and select **Create invitation**.
   Copy it privately. Anyone who gets it can claim the grant while it is valid.
3. On the receiving PC, open **Links → Use invitation**. If you already have
   links, choose **Link a server** first. Paste the invitation within ten
   minutes. Leave sharing off on this PC unless you want to offer its own
   desktops back. Choose **Link server**.
4. Load the workstation profile on the gaming PC. On the receiving console,
   select **Thin clients → Moonlight** and choose the ready workstation.
   If the host is still starting, select **Refresh**. Anyone with console
   launch access can use shared workstations.

For a saved configuration with custom devices or video quality, choose
**New client profile** beside a ready desktop in **Links**, or select that
desktop in an existing Moonlight client workload.

Both managers require a local sign-in for setup. Once linked, Xur handles
discovery and the pairing PIN without a second login. Moonlight may briefly
show the PIN. A third server can be offline throughout setup and play.

The map at the top of **Links** shows this server's direct connections.
Select a server to jump to its desktops and see what you share with it.
A lock means the other server is online with sharing off. The separate
[model sharing grant](t3-code.md#use-a-model-from-another-server) gives
OpenCode access to running language models. A dashed line
marks an unreachable or expired link. **Refresh** checks the servers again.
The time in milliseconds measures a round trip to the other Xur manager.
Game input, video encoding, decoding and display time are outside that measurement.

Under **Advanced → Expire after inactivity**, each end defaults to **3 months**.
A successful linked launch or model request resets both timers. Browsing desktops and health
checks leave them alone. Set **Permanent** at both ends to disable automatic
expiry. To change sharing or expiry, open **Links → Edit** on the server
whose access rules you want to change.

## Troubleshooting and removal

- **Unreachable** means the peer did not answer authenticated requests.
  Check the private IP, TCP 8443, system clocks and direct routing. The
  client also needs the workstation's streaming ports. Avoid shared NAT,
  address translation and public reverse proxies. If an enrolled IP or link
  certificate changes, remove the old link at both ends and link again.
- If **Moonlight sharing is off**, enable it on the hosting server under
  **Links → Edit**. **No loaded workstations** means a hosting profile must
  be loaded. **Ready** indicates stream health. Someone may still be using it.
- If pairing fails, close other pending Moonlight prompts from the same client
  and retry. Check **Profiles → Running workloads → Logs** on the receiving PC.
- For KMSDRM startup failures, check the selected GPU, its driver, the display
  cable and the TV's power. Free the card and resume.
- To disconnect, choose **Links → Edit → Remove link → Confirm removal**.
  Local link access ends immediately. Xur tells the other server directly
  and checks for removals on reconnect. Active hosts check managed Sunshine
  pairings every minute. Manual pairings and existing streams can survive.
  For immediate isolation, stop the affected workstation.
- After expiry or removal, create a fresh invitation and reselect the desktop
  in saved profiles. Old cluster memberships grant no access after upgrading.
  Update both servers, link each pair you use and reselect those desktops.
  External destinations and the native picker continue to work independently.

See [server links](../architecture/links.md) for the trust model and test coverage.
