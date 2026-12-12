using Xur.Domain;

namespace Xur.Control;

// A chart row represents one mounted filesystem. The disk table also includes
// unmounted devices and shared backing disks, which must not inflate capacity.
public sealed record StorageDrive(StorageFilesystem Filesystem,string Name,string? Id,int Color)
{
    public string Mount=>Filesystem.Mounts.FirstOrDefault()??Filesystem.Source;
    public decimal UsedPercent=>100m*Filesystem.Used/Filesystem.Bytes;
    public bool Low=>Filesystem.Available<Filesystem.Bytes/10m;
    public string ColorStyle=>$"--drive:var(--drive-{Color%12})";

    // Use the random suffix of the saved GUID, just as Files does for SMB mount paths.
    public static string ShareColorStyle(string id)
    {
        var key=id.Length==36 && Guid.TryParseExact(id.AsSpan(4),"N",out _)?id[^8..]:Canonical.Hash(id)[..8];
        return $"--drive:var(--drive-{Convert.ToUInt32(key,16)%12})";
    }

    public static StorageDrive[] Build(StorageUsageSnapshot usage,DataStorageStatus? locations)
    {
        var rows=StorageUsageRow.Build(usage).Where(row=>row.Filesystem is {Bytes:>0}).ToArray();
        var system=rows.SelectMany(row=>row.Filesystem!.Mounts.Select(path=>(path,row.Filesystem.Source)))
            .Where(m=>m.path=="/"||m.path=="/var/lib/xur"||"/var/lib/xur".StartsWith(m.path+"/",StringComparison.Ordinal))
            .OrderByDescending(m=>m.path.Length).FirstOrDefault().Source;
        var drives=rows.Select((row,index)=>{
            var fs=row.Filesystem!;
            var mount=locations?.Drives.FirstOrDefault(m=>fs.Mounts.Contains(m.Path)||m.Source.Split('[')[0]==fs.Source);
            var id=fs.Source==system?"system":mount?.Uuid;
            var name=string.Join(", ",row.Disks.Select(d=>d.Model).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct());
            return new StorageDrive(fs,name.Length>0?name:fs.Source,id,index);
        }).ToArray();
        return drives.Select(d=>drives.Count(other=>other.Name==d.Name)>1
                ?d with{Name=d.Name+" · "+Path.GetFileName(d.Filesystem.Source)}:d)
            .OrderByDescending(d=>d.UsedPercent).ToArray();
    }
}
