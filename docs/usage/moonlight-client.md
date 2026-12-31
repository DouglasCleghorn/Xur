# Play on a Xur Moonlight client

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

External servers work without a cluster. You can also use the external option
for an independent Xur server. Connecting to it grants no cluster access.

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
   **Workstations → Connect with Moonlight** instructions.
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

**Only join servers you fully own and administer.** Every member can use every
hosted desktop, including the apps and files accessible to its signed-in user.
Anyone allowed to load a saved client profile can open its destination. Review
[profile switching access](profiles.md) on each machine before joining it.

1. Pick an always-on server. Open **Cluster**, select a stable private LAN or
   Tailscale IP and choose **Create cluster**. This server is the coordinator.
2. Choose **Create invitation**. Copy it privately to **Cluster → Join an existing
   cluster** in the other server's signed-in manager. Use one invitation per
   server. Each expires after ten minutes, on use, on replacement or when the
   coordinator's manager restarts.
3. On the receiving PC, open **Cluster** and choose **Refresh servers**. Next to
   a remote desktop marked **Ready**, choose **New client profile**. The desktop
   is already selected. Choose the local GPU and devices, then
   save and load the profile. You can also select it in any Moonlight client row.

You sign in locally to administer each server. For cluster streams the machines
authenticate each other and handle the PIN. Moonlight may briefly display it.
This does not sign you into other web managers.

## Troubleshooting and removal

- **Unreachable** means the coordinator could not read that machine's inventory.
  Check direct HTTPS over TCP 8443 in both directions. Use stable private IPs
  on the same routed network. The coordinator and Sunshine must see the same
  client address. Public reverse proxies, port translation and shared NAT can
  break this check. The client also needs direct access to the host's streaming
  ports.
- **No hosted desktops** means no hosting workstation is loaded. Start one on
  that server. **Ready** reports the streaming service's health. It does not
  reserve the desktop or tell you whether someone's using it.
- **Pairing failed** can mean more than one request came from the same address.
  Close other pairing prompts, check for pending requests on the host and
  retry. On the receiving PC, check **Profiles → Running workloads → Logs**.
- **No display** means the selected GPU needs a connected monitor or TV.
  Check the cable and select the GPU driving that screen, then resume.
- **KMSDRM startup failed** means the client could not take control of the
  selected display. Check that the TV is on, the GPU driver supports
  modesetting and the card is free. Review the client logs and resume.
  Xur returns the screen to its console without starting a desktop.
- **An offline coordinator** prevents new cluster launches. Existing streams
  and external destinations connect directly. Saved selections survive an
  outage. After replacing a server, changing its enrolled address or replacing
  its manager certificate, remove it, rejoin and reselect its desktops. To
  replace the coordinator, recreate the cluster and invite the members again.
- Use **Remove** on the coordinator or **Leave cluster** on the member.
  **Disconnect locally** clears a stranded member when its coordinator is
  unavailable. Remove it from the coordinator separately. Remove all members
  before closing a cluster.
- Removal blocks new cluster requests immediately. Online hosts check managed
  Sunshine pairings every minute. Offline hosts catch up when streaming and
  the membership check are available again. Existing streams can continue.
  Manually approved pairings remain valid. For immediate isolation, stop the
  affected hosting workstation and review its network access.

See [cluster design and next uses](../architecture/clustering.md) for the
trust model, limitations and validation status.
