using System.Text.Json;
using Xur.Domain;
namespace Xur.Agent;
public static partial class StorageMounts
{
    public static async Task<StorageMount[]> Read(Func<string,string[],int,Task<ProcessResult>>? runner=null,CancellationToken cancellation=default)
    {
        async Task<string> ReadOutput(string exe,string columns,params string[] options)
        {
            cancellation.ThrowIfCancellationRequested();
            string[] args=["--json","--list",..options,"--bytes","--output",columns];
            var result=runner==null?await Processes.Run(exe,args,15,cancellation):await runner(exe,args,15).WaitAsync(cancellation);
            if(result.ExitCode!=0)throw new InvalidOperationException("Could not read mounted storage devices.");
            return result.StandardOutput;
        }
        try
        {
            var mounts=await ReadOutput("findmnt","SOURCE,TARGET,FSTYPE,SIZE,USED,AVAIL,OPTIONS,MAJ:MIN,UUID,ID","--df");
            var disks=await ReadOutput("lsblk","PATH,UUID,ROTA,DISC-MAX,MAJ:MIN");
            return Parse(mounts,disks);
        }
        catch(Exception e) when(e is JsonException or KeyNotFoundException || e is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            throw new InvalidOperationException("Could not read mounted storage devices.",e);
        }
    }
    static string S(JsonElement e,string key)=>e.TryGetProperty(key,out var v)?v.ToString():"";
    static long N(JsonElement e,string key)=>long.TryParse(S(e,key),out var n)?n:0;
    public static StorageMount[] Parse(string mounts,string disks)
    {
        using var fs=JsonDocument.Parse(mounts);using var dev=JsonDocument.Parse(disks);
        var nodes=dev.RootElement.GetProperty("blockdevices").EnumerateArray().ToArray();
        return fs.RootElement.GetProperty("filesystems").EnumerateArray().Where(e=>(S(e,"source").StartsWith("/dev/")||S(e,"fstype") is "cifs" or "nfs" or "nfs4")&&S(e,"target").StartsWith('/')&&N(e,"size")>0).Select(e=>{
            var number=S(e,"maj:min");
            var node=nodes.FirstOrDefault(n=>number.Length>0 && S(n,"maj:min")==number);
            var known=node.ValueKind==JsonValueKind.Object;
            var source=S(e,"source");var path=S(e,"target");var type=S(e,"fstype");var opts=S(e,"options").Split(',');
            // Btrfs subvolumes may have anonymous device numbers. Prefer the
            // mount's UUID and fall back to the device without inferring TRIM support.
            var uuid=type=="btrfs"?S(e,"uuid"):"";
            if(uuid.Length==0 && known)uuid=S(node,"uuid");
            if(uuid.Length==0 && type=="btrfs")
            {
                var device=source.Split('[')[0];
                uuid=nodes.Where(n=>S(n,"path")==device).Select(n=>S(n,"uuid")).FirstOrDefault()??"";
            }
            var ssd=known&&S(node,"rota") is "False" or "false" or "0";
            var hasUsed=long.TryParse(S(e,"used"),out var used);
            var hasFree=long.TryParse(S(e,"avail"),out var available);
            return new StorageMount(Canonical.Hash(new{source,path,uuid}),path,source,type,N(e,"size"),used,available,ssd,
                ssd&&N(node,"disc-max")>0&&type is "ext4" or "xfs" or "btrfs" or "f2fs"&&!opts.Contains("ro")&&!opts.Contains("X-fstrim.notrim"),opts.Contains("ro"),uuid,hasUsed&&hasFree)
                {MountId=(ulong)N(e,"id")};
        }).DistinctBy(m=>m.Path).OrderBy(m=>m.Path,StringComparer.Ordinal).ToArray();
    }
}
