namespace Xur.Domain;

public enum StorageShareKind { Mounted, Unmounted, Hosted }
public record ShareCapacity(long Bytes,long Used,long Available)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool Low=>Available<Bytes/10m;
    [System.Text.Json.Serialization.JsonIgnore] public decimal UsedPercent=>100m*Used/Bytes;
}

// A share can expose the same space as other shares or a local disk. Keep
// these readings separate from the filesystems used for the local totals.
public record StorageShare(string Id,string Name,string Path,StorageShareKind Kind,ShareCapacity? Space)
{
    public static StorageShare[] Build(NetworkSharesStatus status,StorageMount[] mounts)=>Build(status.Connections,status.Hosted,mounts);
    public static StorageShare[] Build(SmbConnectionStatus[] connections,SmbHostedShare[] hosted,StorageMount[] mounts)=>
        [..connections.Select(c=>For(c,mounts)),..hosted.Select(h=>For(h,mounts))];

    static ShareCapacity? Capacity(StorageMount? m)=>
        m is {UsageAvailable:true,Bytes:>0,Used:>=0,Available:>=0} && m.Used<=m.Bytes-m.Available?new(m.Bytes,m.Used,m.Available):null;

    public static StorageShare For(SmbConnectionStatus status,StorageMount[] mounts)
    {
        var c=status.Connection;
        var mount=status.Mounted?mounts.FirstOrDefault(m=>m.Path==status.Path && m.Type=="cifs" && m.Source=="//"+c.Server+"/"+c.Share):null;
        return new(c.Id,c.Name,status.Path,status.Mounted?StorageShareKind.Mounted:StorageShareKind.Unmounted,Capacity(mount));
    }

    public static StorageShare For(SmbHostedShare share,StorageMount[] mounts)
    {
        // Check the innermost mount before comparing UUIDs. A replacement
        // disk or nested mount must never fall back to an enclosing drive.
        var mount=mounts.Where(m=>share.Path==m.Path || share.Path.StartsWith(m.Path.TrimEnd('/')+"/",StringComparison.Ordinal))
            .MaxBy(m=>m.Path.Length);
        var matches=mount is {Type:"ext4" or "xfs" or "btrfs"} && !string.IsNullOrEmpty(mount.Uuid) && mount.Uuid==share.FilesystemUuid;
        return new(share.Id,share.Name,share.Path,StorageShareKind.Hosted,matches?Capacity(mount):null);
    }
}
