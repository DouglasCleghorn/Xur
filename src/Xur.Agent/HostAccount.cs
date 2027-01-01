using System.Runtime.InteropServices;
using Xur.Domain;

namespace Xur.Agent;

// Fedora can provide accounts via NSS altfiles. Never infer an account has
// disappeared when NSS failed to complete the lookup.
internal readonly record struct HostAccount(uint Uid, uint Gid)
{
    public static HostAccount? Find(string name)
    {
        var buffer = Marshal.AllocHGlobal(65536);
        try
        {
            int result = GetPassword(name, out var account, buffer, 65536, out var found);
            if (result != 0) throw new IOException("System account lookup failed.");
            return found == IntPtr.Zero ? null : new(account.Uid, account.Gid);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static HostAccount Require(string name) => Find(name) ??
        throw new InvalidOperationException("The workstation user is unavailable.");

    // A system service or container can share the numeric UID. The display,
    // logind scopes and Plasma's user-manager children live in the user slice.
    // Account deletion still needs the unfiltered set of processes.
    public HashSet<string> SessionProcesses(string proc = "/proc") =>
        ReadProcesses(proc, $"/user.slice/user-{Uid}.slice");

    public HashSet<string> Processes(string proc = "/proc") => ReadProcesses(proc, null);

    // Match pgrep -u (effective UID) and -x (exact process name). Read both
    // from one status file. Processes can exit during enumeration. Permission
    // failures or malformed credentials must block a release or account removal.
    HashSet<string> ReadProcesses(string proc, string? slice)
    {
        using var span = RequestTrace.Source.StartActivity("Read account processes");
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateDirectories(proc))
        {
            if (!int.TryParse(Path.GetFileName(path), out _)) continue;
            try
            {
                var status = File.ReadAllLines(Path.Combine(path, "status"));
                var ids = status.FirstOrDefault(s => s.StartsWith("Uid:", StringComparison.Ordinal))?
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (ids is not {Length: 5} || !uint.TryParse(ids[2], out var effective))
                    throw new IOException("Could not verify process ownership.");
                if (effective != Uid) continue;
                if (slice != null)
                {
                    var group = File.ReadAllLines(Path.Combine(path, "cgroup"))
                        .FirstOrDefault(line => line.StartsWith("0::/", StringComparison.Ordinal))
                        ?? throw new IOException("Could not verify the process's systemd slice.");
                    var scope = group[3..];
                    if (scope != slice && !scope.StartsWith(slice + "/", StringComparison.Ordinal)) continue;
                }
                names.Add(status.First(s => s.StartsWith("Name:", StringComparison.Ordinal))[5..].Trim());
            }
            catch (IOException) when (!Directory.Exists(path)) { }
        }
        return names;
    }

    [StructLayout(LayoutKind.Sequential)]struct PasswordEntry
    {public IntPtr Name,Password;public uint Uid,Gid;public IntPtr Gecos,Home,Shell;}
    [DllImport("libc",EntryPoint="getpwnam_r")]
    private static extern int InteropGetPassword([MarshalAs(UnmanagedType.LPUTF8Str)]string name,out PasswordEntry account,IntPtr buffer,nuint length,out IntPtr found);
    static int GetPassword(string name,out PasswordEntry account,IntPtr buffer,nuint length,out IntPtr found)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.getpwnam_r"); return InteropGetPassword(name, out account, buffer, length, out found); }
}
