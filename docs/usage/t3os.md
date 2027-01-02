# t3os

Open **t3os** in Xur to install a separate Ubuntu agent computer. It runs
systemd as PID 1 in Podman and uses the desktop, per-session screens, MCP
server, agent hooks and development tools from
[upstream t3os](https://github.com/pingdotgg/t3os). Its own T3 Code server
can run alongside [Xur's T3 Code service](t3-code.md). Each has separate
projects, sessions, credentials and configuration.

T3 Code names the guest after the Xur server by default. On a server named
`epyc`, the guest appears as `epyc-t3os` alongside `epyc`. Generic names such
as `xur` get a short, stable identifier. If you already have a guest named
`t3os`, or you rename the Xur server, save your work and choose **Restart**
on the t3os page to pick up the new name. Existing pairings and custom
T3 Code environment names are preserved.

## Install and pair

1. On an installed x64 Xur system, select **Install and start**. The first
   installation needs internet access, several gigabytes on the system drive
   and free TCP ports 3774 and 2223. The page shows progress. You can leave
   and return while the agent works.
2. When the system is running, choose **Create pairing link**. Select
   **Pair this browser** or use **Copy link** and paste it into **Add
   environment** in the T3 Code app. The single-use link expires in five
   minutes. On a paired browser, choose **Open T3 Code** to reconnect.
   The app connects directly to the guest on host port 3774 over HTTP.
   Use a trusted private network or an encrypted tunnel. Anyone who pairs
   can run commands with passwordless sudo in the guest.
3. Sign in to the tools you use from T3 Code. Work under `/home/ubuntu`.
   **Stop** closes the guest and disables automatic startup. **Start** enables
   automatic startup again. **Restart** closes running sessions and boots the
   same filesystem. Save work before either shutdown action.

The guest has its own processes, user namespace, network and writable Ubuntu
filesystem. It shares the host kernel. Xur passes no host home, Docker socket,
GPU or raw device into the guest. Chrome and the desktop use software
rendering. Installation leaves host networking, firmware, boot, kernel,
storage, sleep and hardware management with Xur. A system container does
not provide the isolation of a virtual machine.

## Use Xur models in OpenCode

1. Start t3os and load a profile with a language model. You can also use
   [models shared by a linked server](t3-code.md#use-a-model-from-another-server).
   Xur's separate T3 Code service can stay off.
2. Expand **OpenCode · Xur** on the t3os page to see the running models
   and their context limits. **Open provider settings** opens the provider
   in the paired guest.
3. In the guest's T3 Code app, choose **OpenCode · Xur** and select a
   model. Inference runs on the server hosting the model. For shared
   models, that server receives your prompts, project context and tool
   results.

The list follows profile and model changes even when the page is closed.
When the last model stops, Xur disables the provider until a model returns.
Use **Refresh models** to check again immediately. If OpenCode is missing,
run `bash /usr/local/share/t3os/install-linux-user.sh` in a t3os terminal.
Use `opencode upgrade` there to update OpenCode independently.

The guest has its own inference-only key and provider settings. To block
access, revoke **t3os · OpenCode Xur models** in **Settings → Manage API
keys**. To restore access, choose **Reconnect OpenCode** with a model running.
Neither action changes the other T3 server's key or subscription accounts.

## Watch the screens

When t3os is running, choose **View screens** in the Xur manager. The grid
shows the main desktop (`:99`) and each agent screen registered with t3os
(`:101` through `:140`). Each agent has a separate display with its own
windows. The grid follows screens as they open and close.

Select a preview to enlarge it. Use **←** and **→** to switch screens and
**Esc** to return to the grid. On a phone, tap a thumbnail to switch or
tap the enlarged preview to return. The dashboard is view-only. Your
clicks and keystrokes stay in the manager.

Visible previews refresh up to four times per second. **Pause previews**
freezes the view while agents keep working. Hiding the tab stops capture
for that viewer and clears its images. Xur keeps no screenshot history.
Anyone with administrator access to the manager can see the contents of
these desktops, including any secrets visible on screen.

If one tile shows **Preview unavailable**, check `t3os-space list` in a
paired terminal. Other screens continue to update while Xur retries.

## Control the desktop over VNC

The main screen is a 1440 × 900 TigerVNC desktop on guest display `:99`.
VNC listens on guest loopback. Expand **Remote desktop** on the t3os page
to find the SSH tunnel command.

1. In a paired T3 Code terminal, run `install -d -m 700 ~/.ssh`. Append
   your **public** SSH key as one line to `~/.ssh/authorized_keys` and run
   `chmod 600 ~/.ssh/authorized_keys`. Keep the private key on your computer.
   Compare the host key fingerprint with the output of
   `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` on first connection.
2. In the same terminal, read the VNC password with
   `cat ~/.config/t3os/vnc-password`. Treat it as a secret.
3. Choose **Copy command** and run the command on your computer. It uses
   your appliance address in place of `xur-host` in
   `ssh -N -L 5999:127.0.0.1:5999 -p 2223 ubuntu@xur-host`. Leave it running.
   Connect a VNC viewer to `127.0.0.1` on port `5999`.
4. Use **Super+A** on the main desktop to open the screen menu.
   `t3os-space list` lists active agent screens in the terminal.

## Independent updates

**Check for updates** (**Check now** on phones) reads the
[latest upstream release](https://github.com/pingdotgg/t3os/releases/latest)
without interrupting the guest. Review the release notes, choose **Update to**
followed by the version number, and confirm. Xur rechecks the tag and verifies
the release archive against the SHA-256 file from that tag before stopping the guest.
The checksum verifies the download against the files published by upstream.
This process does not rebuild or update Xur.

The agent copies the stopped system, including the home directory, installed
packages, SSH keys and T3 state. It uses filesystem reflinks when available.
Allow space for a second copy. The agent installs the release into the copy,
boots it with networking disabled and checks the desktop, screen manager and
T3 Code. Only a successful update changes the active system. A stopped guest
stays stopped. Failure or interruption leaves the previous system selected.
Keep a separate backup of important projects. The inactive copy is reused
during the next update.

Use Xur's t3os page for the release update. Upstream's
[`t3os update` guide](https://github.com/pingdotgg/t3os/blob/main/UPDATING.md)
is written for a PC. The Xur adapter replaces the managed desktop assets,
system units, hooks and tools from the release. Keep personal customizations
in your home or systemd drop-ins. An incompatible release layout may require
a change to the adapter. Xur checks for releases only on request.

Ubuntu packages keep their APT update mechanisms. The upstream agent timer
checks Codex and Claude Code hourly. Use T3 Code's own controls to update its
server. User-installed tools and their update selections stay on the guest
filesystem across restarts and compatible t3os updates. Updating t3os does
not perform an Ubuntu distribution upgrade.

## Storage and troubleshooting

Xur keeps the root-only installation record and both system directories in
`/var/lib/xur-t3os` on the system drive. They contain credentials. The
`xur-t3os` host account reserves subordinate user and group IDs for Podman.
Preserve those mappings. Stop t3os before moving the Podman store. Moving
that store does not move the t3os systems.

A failed optional tool download is listed on the page. In the guest, review
`/var/log/xur-t3os-install.log` and `/var/lib/t3os/missing`. Retry the
common development tools with `bash /usr/local/share/t3os/install-linux-user.sh`.
For native services, check `systemctl --user status t3code t3os-spaced` and
`journalctl --user -u t3os-display`. If installation failed before boot,
the log is in the inactive system. Avoid sharing raw logs or pairing links.

To validate on a disposable Fedora host, install and pair, create a file in
the home directory and install an APT package with sudo. Stop and start the
guest. Check the file and package, SSH host key, pairing and an agent screen
with `t3os-space hold`. With the other T3 service stopped, load a text
model, send a prompt through **OpenCode · Xur** and verify that unloading
the profile removes it. Open **View screens**, change a window on the new
display and check that its tile updates. Verify focus, pause and resume.
Check that the tile disappears when the screen leaves `t3os-space list`.
Repeat after applying a newer release. Verify that
the previous version remains selected if the new desktop fails to start.
