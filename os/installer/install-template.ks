text
lang en_US.UTF-8
keyboard us
timezone UTC --utc
rootpw --lock
selinux --enforcing
firewall --enabled --port=8080:tcp --port=8443:tcp --port=8443:udp --port=3773:tcp
bootloader --append="bluetooth.disable_ertm=1 console=tty1"
bootc --source-imgref registry:ghcr.io/ublue-os/bazzite-nvidia-open:stable --target-imgref ghcr.io/ublue-os/bazzite-nvidia-open:stable
%onerror
touch /run/xur/install-failed
%end
%post --nochroot --erroronfail --log=/tmp/xur-post.log
set -eu
umask 077
printf 'post\n' > /run/xur/install-phase
target=/mnt/sysroot
test -d "$target/var"
mkdir -p "$target/var/lib/xur" "$target/var/lib/tailscale"
chmod 700 "$target/var/lib/xur" "$target/var/lib/tailscale"
cp /run/xur/install-operation.json "$target/var/lib/xur/install-operation.json"
if test -f /run/xur/bootstrap-token; then install -m 600 /run/xur/bootstrap-token "$target/var/lib/xur/bootstrap-token"; fi
if test -f /run/xur/timezone; then
  zone=$(cat /run/xur/timezone)
  test -f "/usr/share/zoneinfo/$zone"
  test -f "$target/usr/share/zoneinfo/$zone"
  ln -sfn "/usr/share/zoneinfo/$zone" "$target/etc/localtime"
  install -m 600 /run/xur/timezone "$target/var/lib/xur/timezone"
  if test -f /run/xur/timezone-mode; then install -m 600 /run/xur/timezone-mode "$target/var/lib/xur/timezone-mode"; fi
fi
/usr/bin/bash /usr/libexec/xur-install-manager "$target"
# Publish only after the installed manager and configuration have been copied.
# The USB menu searches the separate /boot filesystem for this completion marker.
mountpoint -q "$target/boot"
test -s "$target/boot/grub2/grub.cfg"
# bootc can leave the separate boot filesystem read-only after deployment.
# Open it only for the completion marker and restore its original protection.
case ",$(findmnt -n -o OPTIONS --target "$target/boot")," in
  *,ro,*)
    mount -o remount,rw "$target/boot"
    trap 'mount -o remount,ro "$target/boot"' EXIT
    ;;
esac
mkdir -p "$target/boot/xur"
printf 'Xur installation configured\n' > "$target/boot/xur/installed"
touch "$target/var/lib/xur/installed"
sync -f "$target/boot"
%end
