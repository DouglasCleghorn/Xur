namespace Xur.Util;

// Estimate the next boot payload from the largest installed pair, including
// locally rebuilt initramfs images. Only OSTree itself writes to /boot.
public sealed record BootSpace(string Stateroot, int Images, long Available, long Required)
{
    const long MiB = 1 << 20;
    public bool Low => Available < Required;
    public string Description => $"/boot has {Available / MiB} MiB free. Allow {(Required + MiB - 1) / MiB} MiB for another boot image.";

    public static BootSpace? Read()
    {
        try
        {
            // Never infer /boot space from the root filesystem on a missing mount.
            var mount = DriveInfo.GetDrives().FirstOrDefault(d => d.Name == "/boot");
            return mount?.DriveFormat == "ext4" ? Measure("/boot/ostree", mount.AvailableFreeSpace) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static BootSpace? Measure(string directory, long available)
    {
        if (new DirectoryInfo(directory).LinkTarget != null) return null;
        string? root = null;
        long largest = 0;
        var count = 0;
        foreach (var folder in new DirectoryInfo(directory).EnumerateDirectories())
        {
            var split = folder.Name.LastIndexOf('-');
            if (split < 1 || !Checksum(folder.Name[(split + 1)..]) || folder.LinkTarget != null) return null;
            root ??= folder.Name[..split];
            if (root != folder.Name[..split]) return null;
            var kernels = folder.GetFiles("vmlinuz-*");
            var images = folder.GetFiles("initramfs-*.img");
            if (kernels.Length != 1 || images.Length != 1 ||
                images[0].Name != "initramfs-" + kernels[0].Name["vmlinuz-".Length..] + ".img") return null;
            if (Linux.Inspect(kernels[0].FullName) is not { Regular: true, Size: > 0 } kernel ||
                Linux.Inspect(images[0].FullName) is not { Regular: true, Size: > 0 } image) return null;
            largest = Math.Max(largest, checked((long)(kernel.Size + image.Size)));
            count++;
        }
        // Round up to MiB and leave room for boot loader entries.
        return root == null ? null : new(root, count, available, ((largest + MiB - 1) / MiB + 1) * MiB);
    }

    internal static bool Checksum(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
