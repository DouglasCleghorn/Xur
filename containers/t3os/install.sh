#!/bin/bash
# Runs inside a private copy of the stopped Ubuntu system. The agent sends a
# checksum-verified t3os release on stdin. No guest paths are opened on the host.
set -Eeuo pipefail
umask 022
export DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
tar --no-same-owner -xzf - -C "$work"
cd "$work/t3os"
chmod -R u=rwX,go=rX .
install -d /var/lib/t3os /usr/local/share/t3os
# Do not regenerate credentials or reset user configuration if a guest file
# was removed. Only the host knows whether this is a fresh installation.
case $1 in
  install) first=true ;;
  update) first=false; test -s /var/lib/t3os/history.jsonl ;;
  *) exit 2 ;;
esac

# Use the upstream desktop payload without the PC's boot, hardware and network services.
(
  cd stick/root
  files=(
    etc/systemd/user/t3os-*
    etc/xdg/t3os etc/gtk-{3,4}.0/settings.ini usr/share/glib-2.0/schemas/90_t3os.gschema.override
    etc/apt/apt.conf.d/53t3os-apps etc/apt/preferences.d/no-snapd
    etc/tmpfiles.d/t3os-*.conf etc/ssh/sshd_config.d/00-t3os.conf
    etc/t3os/AGENTS.md etc/codex/hooks.json etc/claude-code/managed-settings.json
    usr/local/bin usr/local/lib/t3os usr/local/sbin/t3os-desktop-setup usr/local/share
  )
  for optional in etc/apt/apt.conf.d/55t3os-lock etc/tmux.conf; do
    if [[ -f $optional ]]; then files+=("$optional"); fi
  done
  tar --exclude=usr/local/lib/t3os/storage.sh --exclude=usr/local/lib/t3os/console \
      -cf - "${files[@]}" | tar -C / --no-same-owner -xf -
)
share=/usr/local/share/t3os
install -m 755 bin/t3os-doctor /usr/local/bin/
install -m 755 stick/install-linux-user.sh "$share/"
mkdir -p "$share/guide/stick/root/etc/t3os"
cp stick/root/etc/t3os/AGENTS.md "$share/guide/stick/root/etc/t3os/"
cp -R LICENSE VERSION README.md UPDATING.md docs "$share/guide/"
cat >>/etc/t3os/AGENTS.md <<'EOF'

This is a t3os system container in Xur. Use Xur's t3os page to update the
t3os release and restart this system. The host owns the kernel, hardware,
boot, networking and disks. Skip instructions for managing those on a PC.
EOF
if $first; then
  chmod 755 /
  cat >/etc/t3os/settings <<EOF
T3OS_USER=ubuntu
T3OS_HOSTNAME=$HOSTNAME
T3CODE_CHANNEL=stable
T3OS_INSTALL_PING=0
T3OS_LOCK_PASSWORD=1
EOF
  printf 'PermitRootLogin no\nAuthenticationMethods publickey\nAllowUsers ubuntu\n' >/etc/ssh/sshd_config.d/00-xur.conf
  # Package postinst scripts must wait for the first systemd boot.
  printf '#!/bin/sh\nexit 101\n' >/usr/sbin/policy-rc.d
  chmod 755 /usr/sbin/policy-rc.d
fi
apt=(apt-get -y -o Acquire::Retries=3 -o Dpkg::Options::=--force-confold)
if $first; then
  "${apt[@]}" update
  "${apt[@]}" install systemd systemd-sysv dbus-user-session libpam-systemd sudo openssh-server \
    ca-certificates curl iproute2 unattended-upgrades
  id ubuntu >/dev/null 2>&1 || useradd -m -u 1000 -s /bin/bash ubuntu
  [[ $(id -u ubuntu) == 1000 && $(id -g ubuntu) == 1000 ]]
  passwd -l ubuntu
  printf 'ubuntu ALL=(ALL) NOPASSWD: ALL\n' >/etc/sudoers.d/t3os
  chmod 440 /etc/sudoers.d/t3os
  mkdir -p /var/lib/systemd/linger
  touch /var/lib/systemd/linger/ubuntu
  : >/etc/machine-id
  systemctl mask systemd-resolved.service systemd-resolved-monitor.socket systemd-resolved-varlink.socket
  systemctl enable ssh.socket
  systemctl --global enable t3os-update-agents.timer
elif [[ -f /etc/t3os/settings ]]; then
  # Migrate only the fixed hostname written by older Xur installations.
  sed -i "s/^T3OS_HOSTNAME=t3os$/T3OS_HOSTNAME=$HOSTNAME/" /etc/t3os/settings
fi

# Follow the release's package lists. Leave Wi-Fi and mDNS on the appliance.
source /usr/local/lib/t3os/packages.sh
add_github_source
"${apt[@]}" update
packages=()
for pkg in "${base_packages[@]}"; do
  case $pkg in avahi-daemon|iw) continue;; esac
  packages+=("$pkg")
done
"${apt[@]}" install "${packages[@]}" "${browser_packages[@]}"
ln -sf /usr/bin/fdfind /usr/local/bin/fd
for group in video render kvm; do getent group "$group" >/dev/null || groupadd -r "$group"; done
/usr/local/sbin/t3os-desktop-setup --enable-services

as_user() {
  runuser -u ubuntu -- env HOME=/home/ubuntu SHELL=/bin/bash bash -euo pipefail -c \
    'cd "$HOME"; source "$HOME/.bashrc"; '"$1"
}
if $first; then
  rm -f /usr/sbin/policy-rc.d
  sed -i '1i export PATH="$HOME/.local/bin:$HOME/.cargo/bin:$HOME/go/bin:$HOME/.local/share/vite-plus/bin:$HOME/.local/share/pnpm/bin:$HOME/.bun/bin:$HOME/.opencode/bin:$HOME/.vite-plus/bin:$PATH"' /home/ubuntu/.bashrc
  runuser -u ubuntu -- bash -eu <<'USER'
cd "$HOME"
umask 077
mkdir -p .config/t3os .codex .t3/userdata
head -c 6 /dev/urandom | base64 >.config/t3os/vnc-password
vncpasswd -f <.config/t3os/vnc-password >.config/t3os/vncpasswd
echo '{"keepAwakeWhileAgentsWork":false}' >.t3/userdata/settings.json
cat >>.codex/config.toml <<'EOF'
[mcp_servers.desktop]
command = "/usr/bin/python3"
args = ["/usr/local/lib/t3os/desktop_mcp.py"]
default_tools_approval_mode = "approve"
EOF
USER
  as_user 'script=$(curl -fsSL --retry 3 https://t3.codes/install.sh); T3CODE_CHANNEL=stable sh <<<"$script"; t3 --version'
fi

# Optional downloads can be retried from the guest without replacing the OS.
warnings=/var/lib/t3os/missing
: >"$warnings"
optional() { as_user "$2" || echo "$1" >>"$warnings"; }
optional Codex 'command -v codex || { script=$(curl -fsSL --retry 2 https://chatgpt.com/codex/install.sh); CODEX_NON_INTERACTIVE=1 sh <<<"$script"; }'
optional Claude 'command -v claude || { script=$(curl -fsSL --retry 2 https://downloads.claude.ai/claude-code-releases/bootstrap.sh); bash -s latest <<<"$script"; claude mcp add --scope user desktop -- /usr/bin/python3 /usr/local/lib/t3os/desktop_mcp.py; }'
optional Vite 'command -v vp || { script=$(curl -fsSL --retry 2 https://vite.plus); bash <<<"$script"; }'
optional uv 'command -v uv || { script=$(curl -fsSL --retry 2 https://astral.sh/uv/install.sh); UV_NO_MODIFY_PATH=1 sh <<<"$script"; }'
optional tools 'bash /usr/local/share/t3os/install-linux-user.sh'
optional Playwright 'npx -y playwright@latest install-deps chromium'
apt-get clean

kind=updated
if $first; then kind=install; fi
jq -nc --arg kind "$kind" --arg time "$(date -u +%FT%TZ)" \
  --argjson previous "$(tail -1 /var/lib/t3os/history.jsonl 2>/dev/null || echo null)" \
  --arg version "$(sed -n 's/^version=//p' VERSION)" --arg stage "$(sed -n 's/^stage=//p' VERSION)" \
  --arg commit "$(sed -n 's/^commit=//p' VERSION)" \
  '{time:$time,kind:$kind,version:$version,stage:$stage,commit:$commit,modified:true,by:"Xur"} +
   (if $kind == "updated" then {from:($previous | {version,commit}),applied:["desktop","tools"],
    skipped:[{item:"PC setup",why:"Xur manages the host"}]} else {} end)' >>/var/lib/t3os/history.jsonl
