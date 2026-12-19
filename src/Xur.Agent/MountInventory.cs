using Xur.Domain;
using Xur.Util;

namespace Xur.Agent;

public static partial class StorageMounts
{
    static readonly DisplaySnapshot<StorageMount[]> display = new(TimeSpan.FromSeconds(2));

    // Sharing is limited to page reads. Transfers, drive selection, mounts,
    // migrations and TRIM still use fresh, independently verified observations.
    internal static Task<StorageMount[]> ForDisplay(Func<string,string[],int,Task<ProcessResult>>? runner = null,
        CancellationToken cancellation = default) => runner != null ? Read(runner, cancellation) :
        display.Read(async () =>
        {
            try
            {
                if (LocalMounts(File.ReadLines("/proc/self/mountinfo")) is { } local) return local;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return await Read();
        }, cancellation);

    internal static string Unescape(string path) => path.Replace(@"\040", " ").Replace(@"\011", "\t")
        .Replace(@"\012", "\n").Replace(@"\134", "\\");

    internal static StorageMount[]? LocalMounts(IEnumerable<string> lines)
    {
        using var span = RequestTrace.Source.StartActivity("Read local mount inventory");
        var mounts = new List<StorageMount>();
        var devices = new Dictionary<string, string>();
        const string uuidLinks = "/dev/disk/by-uuid";
        if (Directory.Exists(uuidLinks))
            foreach (var link in Directory.EnumerateFiles(uuidLinks))
                if (File.ResolveLinkTarget(link, true) is { } target) devices[target.FullName] = Path.GetFileName(link);
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            int split = Array.IndexOf(fields, "-");
            if (split < 6 || fields.Length < split + 4 || !ulong.TryParse(fields[0], out var id)) return null;
            var type = fields[split + 1];
            // Network I/O must remain bounded by the subprocess deadline. Use
            // util-linux for remote, stacked and ambiguous mount topologies.
            if (type is "cifs" or "nfs" or "nfs4") return null;
            var source = Unescape(fields[split + 2]);
            if (!source.StartsWith("/dev/", StringComparison.Ordinal)) continue;
            var path = Unescape(fields[4]);
            if (fields[3] != "/" || !path.StartsWith('/') || mounts.Any(m => m.Path == path)) return null;
            var number = fields[2];
            var meta = Linux.Inspect(source);
            if (meta == null || (meta.Value.Mode & 0xf000) != 0x6000 ||
                number != $"{meta.Value.SpecialMajor}:{meta.Value.SpecialMinor}") return null;
            var device = Directory.ResolveLinkTarget("/sys/dev/block/" + number, true)?.FullName;
            if (device == null) return null;
            if (File.Exists(device + "/partition")) device = Path.GetDirectoryName(device)!;
            var queue = device + "/queue/";
            var ssd = File.ReadAllText(queue + "rotational").Trim() == "0";
            if (!long.TryParse(File.ReadAllText(queue + "discard_max_bytes"), out var discard)) return null;
            string uuid = devices.GetValueOrDefault(source, "");
            if (uuid.Length == 0 && type != "squashfs") return null;
            var drive = new DriveInfo(path);
            long bytes = drive.TotalSize;
            if (bytes == 0) continue;
            var readOnly = fields[5].Split(',').Contains("ro");
            var trim = ssd && discard > 0 && type is "ext4" or "xfs" or "btrfs" or "f2fs" && !readOnly;
            mounts.Add(new StorageMount(Canonical.Hash(new { source, path, uuid }), path, source, type, bytes,
                bytes - drive.TotalFreeSpace, drive.AvailableFreeSpace, ssd, trim, readOnly, uuid) { MountId = id });
        }
        return mounts.OrderBy(m => m.Path, StringComparer.Ordinal).ToArray();
    }
}
