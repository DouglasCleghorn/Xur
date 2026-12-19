using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Xur.IO;

// Keep operation names independent of paths, user input, arguments and output.
// Other processes can subscribe through ActivitySource without referencing the web app.
public static class PlatformTrace
{
    public const string Commands = "Xur.IO.Commands";
    public const string NativeCalls = "Xur.IO.Native";
    static readonly ActivitySource commands = new(Commands);
    static readonly ActivitySource native = new(NativeCalls);

    public static Activity? Command(string executable)
    {
        if (!commands.HasListeners()) return null;
        var name = Path.GetFileName(executable);
        return commands.StartActivity(name switch
        {
            "bash" or "sh" or "python" or "python3" or "node" or "runuser" or "nsenter" or "xurutil" or "storage-maintenance" or
            "nvidia-smi" or "nvidia-ctk" or "nvidia-modprobe" or "podman" or "rpm" or "uname" or
            "systemctl" or "systemd-run" or "systemd-inhibit" or "systemd-escape" or "journalctl" or
            "busctl" or "hostnamectl" or "timedatectl" or "loginctl" or "chronyc" or "chronyd" or
            "tailscale" or "nmcli" or "firewall-cmd" or "sshd" or "semanage" or "restorecon" or
            "lsblk" or "lspci" or "smartctl" or "udevadm" or "modprobe" or "bootc" or "openssl" or
            "stat" or "findmnt" or "blockdev" or "fstrim" or "sync" or "du" or "mount" or "umount" or
            "losetup" or "find" or "getfacl" or "rsync" or "cp" or "ln" or "chown" or "chcon" or
            "id" or "pgrep" or "pkill" or "useradd" or "userdel" or "chvt" or "v4l2-ctl" => name,
            _ => "Run command"
        });
    }

    // Some tools return a stream or an interactive session. The span belongs
    // to the child process and may outlive the method which launched it.
    public static Process Start(ProcessStartInfo info)
    {
        var parent = Activity.Current;
        var span = Command(info.FileName);
        try
        {
            var process = Process.Start(info) ?? throw new IOException("Could not start command.");
            if (span != null)
            {
                process.Exited += (_, _) =>
                {
                    try { if (process.ExitCode != 0) span.SetStatus(ActivityStatusCode.Error); }
                    catch (InvalidOperationException) { /* Already disposed by the caller. */ }
                    finally { span.Dispose(); }
                };
                process.EnableRaisingEvents = true;
            }
            return process;
        }
        catch
        {
            span?.SetStatus(ActivityStatusCode.Error);
            span?.Dispose();
            throw;
        }
        finally { if (span != null) Activity.Current = parent; }
    }

    public static NativeScope Native(string operation)
    {
        if (!native.HasListeners()) return default;
        var error = Marshal.GetLastPInvokeError();
        var span = native.StartActivity(operation);
        Marshal.SetLastPInvokeError(error);
        return new(span);
    }

    // Listener callbacks can themselves use interop. Preserve errno for the
    // caller, including when checking for EOF or retrying an interrupted call.
    public readonly ref struct NativeScope(Activity? span)
    {
        // For APIs like NVML which return a nonzero error code.
        public int Result(int code)
        {
            if (code != 0) span?.SetStatus(ActivityStatusCode.Error);
            return code;
        }

        public void Dispose()
        {
            if (span == null) return;
            var error = Marshal.GetLastPInvokeError();
            span.Dispose();
            Marshal.SetLastPInvokeError(error);
        }
    }
}
