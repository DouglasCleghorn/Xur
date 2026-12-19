using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
namespace Xur.Agent;

// Configuration stays on the system disk. Each move writes a fresh generation;
// the only commit point is the durable, atomic replacement of storage-locations.json.
public sealed partial class DataStorage(string state,Func<string,string[],int,Task<ProcessResult>>? execute=null,string mountRoot="/var/mnt/xur",string volumes="/var/lib/containers/storage/volumes",Func<string,long>? available=null,NetworkShares? networkShares=null,int inventoryLimit=250000)
{
    readonly Func<string,string[],int,Task<ProcessResult>> run=execute??((exe,args,seconds)=>Processes.Run(exe,args,seconds));
    public NetworkShares NetworkShares {get;}=networkShares??new(state,runner:execute);
    readonly SemaphoreSlim mounting=new(1,1);
    readonly object sync=new();bool busy;
    static readonly string[] groups=["models","unsloth"];
    string ConfigPath=>Path.Combine(state,"storage-locations.json");
    string JobPath=>Path.Combine(state,"storage-move.json");
    public bool Busy {get{lock(sync)return busy;}}
    public DataStorageConfig Config()=>File.Exists(ConfigPath)?JsonSerializer.Deserialize<DataStorageConfig>(File.ReadAllText(ConfigPath))??throw new InvalidOperationException("Storage configuration is invalid."):new(Guid.NewGuid().ToString("N"),null,[],[]);
    static string[] Parts(string group)=>group switch{"models"=>["models","model-sets"],"unsloth"=>["workspace","studio"],_=>throw new InvalidOperationException("Select Models or Unsloth storage.")};
    public string PathFor(string group,string part,DataStorageConfig? config=null)
    {
        if(!Parts(group).Contains(part))throw new InvalidOperationException("Unknown storage folder.");
        if((config??Config()).Locations.TryGetValue(group,out var location))return Path.Combine(location.Path,part);
        return group=="models"?Path.Combine(state,part):Path.Combine(volumes,UnslothWorkload.Mounts[part=="workspace"?0:1].Volume,"_data");
    }
    public string[] StorageConnections()=>Config().Locations.Values.Select(l=>l.ConnectionId).OfType<string>().Distinct().ToArray();
    public string HuggingFacePath=>Path.Combine(PathFor("models","models"),"huggingface");
    public bool Selected(string group)=>Config().Locations.ContainsKey(group);
    static bool Uuid(string value)=>Regex.IsMatch(value,@"\A[a-fA-F0-9][a-fA-F0-9-]{3,63}\z");
    static bool Candidate(StorageMount mount)=>mount.Type is "ext4" or "xfs" && mount.Bytes>20L*1024*1024*1024 && !mount.ReadOnly && mount.Uuid is {} uuid && Uuid(uuid);
    StorageMount[] DataDrives(StorageMount[] mounts)
    {
        // The system filesystem may itself be ext4/XFS and have bind aliases.
        // Present it once, as "system", and deduplicate other mounts by UUID.
        var system=mounts.Where(m=>m.Path=="/"||state==m.Path||state.StartsWith(m.Path+"/",StringComparison.Ordinal))
            .OrderByDescending(m=>m.Path.Length).FirstOrDefault()?.Uuid;
        return mounts.Where(m=>Candidate(m)&&m.Uuid!=system&&m.Path!=GraphRoot).DistinctBy(m=>m.Uuid).ToArray();
    }
    async Task Checked(string exe,string[] args,int timeout,string failure)
    {var result=await run(exe,args,timeout);if(result.ExitCode!=0)throw new InvalidOperationException(failure+" "+Redaction.Logs(result.Output));}
    internal Task FlushCopy(string path)=>Checked("sync",["-f",path],300,"Could not flush the copied data.");
    async Task Save<T>(string path,T value)
    {
        Directory.CreateDirectory(state);
        using(var stream=new FileStream(path+".tmp",FileMode.Create,FileAccess.Write)){JsonSerializer.Serialize(stream,value);stream.Flush(true);}
        File.Move(path+".tmp",path,true);
        await Checked("sync",["-f",state],30,"Could not make storage configuration durable.");
    }
    async Task<string> Mount(string uuid)
    {
        if(!Uuid(uuid))throw new InvalidOperationException("Invalid storage filesystem UUID.");
        var path=Path.Combine(mountRoot,uuid);
        await mounting.WaitAsync();try
        {
            var mounted=await StorageMounts.Read(run);
            var current=mounted.SingleOrDefault(m=>m.Path==path);
            if(current==null)
            {
                // No path from the caller is passed to mount. Never create the
                // destination data directory until the exact mount is verified.
                Directory.CreateDirectory(path);NoLinks(path);
                if(Directory.EnumerateFileSystemEntries(path).Any())throw new InvalidOperationException("The storage mount point contains unexpected files.");
                await Checked("mount",["--types","ext4,xfs","--options","nodev,nosuid","--uuid",uuid,path],30,"The selected data drive is unavailable. Reconnect it; system storage will not be used as a fallback.");
                current=(await StorageMounts.Read(run)).SingleOrDefault(m=>m.Path==path);
            }
            if(current==null || current.Uuid!=uuid || !Candidate(current))throw new InvalidOperationException("The selected storage mount is missing, read only, or has the wrong filesystem identity.");
            return path;
        }finally{mounting.Release();}
    }
    // Re-establish managed paths even when a drive contains only workspace
    // items and no profile currently uses it. Never mount an unselected disk.
    public async Task RestoreLocalMounts()
    {
        if(Busy)return;
        try
        {
            var config=Config();
            await RestoreContainerMount();
            var selected=config.Locations.Values.Concat(config.Items.Values).Select(l=>l.Uuid).OfType<string>().Distinct().ToArray();
            if(selected.Length==0)return;
            var disks=await run("lsblk",["--json","--list","--output","UUID"],15);
            if(disks.ExitCode!=0)throw new IOException("Could not enumerate data drives.");
            using var doc=JsonDocument.Parse(disks.Output);
            var present=doc.RootElement.GetProperty("blockdevices").EnumerateArray()
                .Select(d=>d.GetProperty("uuid").GetString()).ToHashSet(StringComparer.Ordinal);
            foreach(var uuid in selected)
            {
                if(!present.Contains(uuid)){Console.Error.WriteLine("Storage drive unavailable: "+uuid);continue;}
                try{await Mount(uuid);}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {Console.Error.WriteLine("Could not restore storage drive "+uuid+": "+Redaction.Logs(e.Message));}
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {Console.Error.WriteLine("Storage mount discovery: "+Redaction.Logs(e.Message));}
    }
    public async Task Require(string group)
    {
        if(Config().Locations.TryGetValue(group,out var location))
        {
            if(location.ConnectionId is {} connection)
            {
                var root=await NetworkShares.RequireStorage(connection);
                if(!location.Path.StartsWith(root+"/xur/",StringComparison.Ordinal))throw new InvalidOperationException("Storage configuration has an invalid network destination.");
            }
            else if(location.Uuid is {} uuid)
            {
                var root=await Mount(uuid);
                if(!location.Path.StartsWith(root+"/xur/",StringComparison.Ordinal))throw new InvalidOperationException("Storage configuration has an invalid destination.");
            }
            else if(!location.Path.StartsWith(Path.Combine(state,"data")+"/",StringComparison.Ordinal))throw new InvalidOperationException("Storage configuration has an invalid system destination.");
            NoLinks(location.Path);
            foreach(var part in Parts(group)){NoLinks(PathFor(group,part));if(!Directory.Exists(PathFor(group,part)))throw new InvalidOperationException("Selected storage data is missing. Restore the drive or inspect the retained migration copy.");}
        }
    }
    internal static void NoLinks(string path)
    {
        for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
            if(d.LinkTarget!=null)throw new InvalidOperationException("Managed storage directories cannot be symbolic links.");
    }
    public DataStorageJob? LastJob
    {
        get
        {
            var job=File.Exists(JobPath)?JsonSerializer.Deserialize<DataStorageJob>(File.ReadAllText(JobPath)):null;
            if(Busy||job is not {Stage:"Copying" or "Verifying" or "Cleaning"})return job;
            var config=Config();
            if(job.CopyPath is {} copy&&config.Locations.GetValueOrDefault("containers")?.Path==copy)
                return job with{Stage="Interrupted",Message="The verified container store was selected. Inspect the old location for remaining files."};
            if(!job.ItemMove&&config.Locations.Values.Any(l=>Path.GetFileName(Path.GetDirectoryName(l.Path))==job.Id))
                return job with{Stage="Interrupted",Message="The new storage locations were verified and saved. The original folders were retained."};
            var committed=job.CopyPath is {} path&&config.Items.Values.Any(item=>item.Path.StartsWith(path+"/",StringComparison.Ordinal));
            return job with{Stage="Interrupted",Message=committed
                ?"The move was verified and saved. Cleanup was interrupted. Inspect the original locations before removing leftovers."
                :"The move was interrupted. Originals and any partial copies were retained. Check the selected locations before retrying."};
        }
    }
    public async Task<DataStorageStatus> Status(CancellationToken cancellation=default)
    {
        var config=Config();var mounts=await StorageMounts.ForDisplay(execute,cancellation);var network=await NetworkShares.StorageStatus();var rows=new List<DataStorageGroup>();
        var shares=StorageShare.Build(network.Connections,network.Hosted,mounts);
        var containers=ContainerStatus(config,mounts);
        foreach(var group in groups)
        {
            var paths=Parts(group).Select(p=>PathFor(group,p,config)).ToArray();string? error=null;long? free=null;
            var mount=mounts.Where(m=>paths[0]==m.Path||paths[0].StartsWith(m.Path.TrimEnd('/')+"/",StringComparison.Ordinal)).OrderByDescending(m=>m.Path.Length).FirstOrDefault();
            if(config.Locations.TryGetValue(group,out var remote) && remote.ConnectionId is {} connection && !network.Connections.Any(c=>c.Connection.Id==connection&&c.Mounted&&!c.Connection.ReadOnly))error="Selected network storage is unavailable or read only. Startup will reconnect it; system storage will not be used as a fallback.";
            else if(config.Locations.TryGetValue(group,out var location) && location.Uuid!=null && (mount?.Uuid!=location.Uuid || mount.Path!=Path.Combine(mountRoot,location.Uuid)))error="Selected drive is not mounted. Workload startup will try its UUID and fail if it is unavailable.";
            else if(mount?.ReadOnly==true)error="Selected storage is read only.";
            else if(config.Locations.ContainsKey(group)&&paths.Any(p=>!Directory.Exists(p)))error="Selected storage folders are missing. Inspect the retained migration copy.";
            else if(remote?.ConnectionId is {} id)free=shares.FirstOrDefault(s=>s.Id==id)?.Space?.Available;
            else if(mount is {UsageAvailable:true})free=mount.Available;
            var inVolume=group=="unsloth"&&!config.Locations.ContainsKey(group)&&config.Locations.ContainsKey("containers");
            rows.Add(new(group,group=="models"?"Xur model library":"Unsloth workspace and Studio",config.Overrides.GetValueOrDefault(group,"inherit"),paths,
                inVolume?containers.Available:free,inVolume?containers.Error:error,inVolume?containers.Selection:null));
        }
        rows.Add(containers);
        return new(config.DefaultUuid??"system",DataDrives(mounts),rows.ToArray(),Busy,LastJob,network.Connections,Free(state),ShareUsage:shares);
    }
    internal async Task RecordJob(DataStorageJob job)
    {
        Directory.CreateDirectory(Path.Combine(state,"storage-moves"));
        await Save(Path.Combine(state,"storage-moves",job.Id+".json"),job);
        await Save(JobPath,job);
    }
    public async Task Move(DataStorageRequest request,Guid? jobId=null)
    {
        lock(sync){if(busy)throw new InvalidOperationException("A storage move is already running.");busy=true;}
        var id=(jobId??Guid.NewGuid()).ToString("N");var retained=new List<string>();
        string? copyPath=null;
        async Task Report(string stage,string message,string? path=null)
        {
            copyPath??=path;
            var job=new DataStorageJob(id,stage,message,DateTimeOffset.UtcNow,retained.ToArray(),request.Group=="items",copyPath);
            await RecordJob(job);
        }
        try
        {
            if(request.Group=="containers")
            {
                await MoveContainers(request,id,retained,Report);
                return;
            }
            if(request.Group=="items")
            {
                await MoveItems(request,id,retained,Report);
                return;
            }
            if(request.Items!=null||request.RemoveSource||request.Group!="default"&&!groups.Contains(request.Group))throw new InvalidOperationException("Unknown storage selection.");
            var remoteSelection=Regex.IsMatch(request.Destination,@"\Asmb-[a-f0-9]{32}\z");
            if(remoteSelection&&request.Group!="models")throw new InvalidOperationException("Network storage is supported for the model library. Keep Studio settings and workspaces on a local drive.");
            if(request.Destination is not ("system" or "inherit")&&!Uuid(request.Destination)&&!remoteSelection)throw new InvalidOperationException("Select a storage drive.");
            if(request.Group=="default"&&request.Destination=="inherit")throw new InvalidOperationException("The default cannot inherit itself.");
            var old=Config();var next=old with{Overrides=new(old.Overrides),Locations=new(old.Locations)};
            if(request.Group=="default")next=next with{DefaultUuid=request.Destination=="system"?null:request.Destination};
            else if(request.Destination=="inherit")next.Overrides.Remove(request.Group);
            else next.Overrides[request.Group]=request.Destination;
            var copies=new List<(string Group,string? Uuid,string? Connection,string Root,string Destination,string[] Sources,long Bytes)>();
            foreach(var group in groups.Where(g=>request.Group==g||request.Group=="default"&&!next.Overrides.ContainsKey(g)))
            {
                var selection=next.Overrides.GetValueOrDefault(group,next.DefaultUuid??"system");var connection=selection.StartsWith("smb-")?selection:null;var uuid=selection=="system"||connection!=null?null:selection;
                var currentUuid=old.Locations.GetValueOrDefault(group)?.Uuid;
                var inVolume=group=="unsloth"&&!old.Locations.ContainsKey(group)&&old.Locations.GetValueOrDefault("containers")?.Uuid!=null;
                if(!inVolume&&uuid==currentUuid&&connection==old.Locations.GetValueOrDefault(group)?.ConnectionId)continue;
                await Require(group);
                if(group=="unsloth"&&!old.Locations.ContainsKey(group))
                {
                    await new UnslothRuntime(run).EnsureStorage();
                    foreach(var mount in UnslothWorkload.Mounts)
                        await ContainerLibrary.VerifyVolume(mount.Volume,run,PathFor(group,mount.Destination=="/workspace"?"workspace":"studio",old));
                }
                var root=connection!=null?Path.Combine(await NetworkShares.RequireStorage(connection),"xur",old.Installation):uuid==null?Path.Combine(state,"data"):Path.Combine(await Mount(uuid),"xur",old.Installation);
                NoLinks(root);
                var destination=Path.Combine(root,id,group);
                if(Directory.Exists(destination))throw new InvalidOperationException("Migration destination already exists.");
                var sources=Parts(group).Select(p=>PathFor(group,p,old)).ToArray();
                foreach(var source in sources){Directory.CreateDirectory(source);NoLinks(source);}
                long bytes=0;
                foreach(var source in sources)
                {
                    var size=await run("du",["--summarize","--bytes",..(connection!=null?new[]{"--count-links"}:Array.Empty<string>()),"--",source],300);
                    if(size.ExitCode!=0||!long.TryParse(size.Output.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),out var measured))throw new InvalidOperationException("Could not measure existing storage.");
                    bytes=checked(bytes+measured);
                    var special=await run("find",[source,"-xdev","!","-type","f","!","-type","d","!","-type","l","-print","-quit"],300);
                    if(special.ExitCode!=0||!string.IsNullOrWhiteSpace(special.Output))throw new InvalidOperationException("Storage contains a special file. Inspect it before migrating: "+source);
                }
                Directory.CreateDirectory(root);
                copies.Add((group,uuid,connection,root,destination,sources,bytes));
            }
            // Reserve the whole request's apparent size on each destination
            // filesystem before writing even the first group's partial copy.
            foreach(var batch in copies.GroupBy(c=>c.Root))
                CheckAvailable(Free(batch.Key),batch.Sum(c=>c.Bytes));
            foreach(var copy in copies)
            {
                var (group,uuid,connection,root,destination,sources,bytes)=copy;
                retained.AddRange(sources);
                await Report("Copying","Copying "+group+". Originals remain in place.");
                Directory.CreateDirectory(destination);
                // One invocation preserves hard links between model blobs and snapshots.
                if(group=="models")
                {
                    // CIFS reports the mount's forced UID/GID for every entry. Do
                    // not carry these synthetic owners back onto local storage.
                    string[] options=connection!=null?["--recursive","--no-dereference"]
                        :old.Locations.GetValueOrDefault(group)?.ConnectionId!=null?["--archive","--reflink=auto","--no-preserve=ownership"]
                        :["--archive","--reflink=auto"];
                    await Checked("cp",[..options,"--",..sources,destination],86400,"Storage copy failed; original data remains selected.");
                }
                else for(int i=0;i<sources.Length;i++)
                    await Checked("cp",["--archive","--reflink=auto","--",sources[i],Path.Combine(destination,Parts(group)[i])],86400,"Storage copy failed; original data remains selected.");
                await Report("Verifying","Verifying every file in "+group+" before switching storage.");
                for(int i=0;i<sources.Length;i++)await Verify(sources[i],Path.Combine(destination,Parts(group)[i]),connection==null);
                await FlushCopy(destination);
                next.Locations[group]=new(uuid,destination,connection);
            }
            await Save(ConfigPath,next);
            await Report("Complete","Storage changed. Originals are retained at the paths below; no files were deleted.");
        }
        catch(Exception e){await Report("Failed",Redaction.Logs(e.Message));throw;}
        finally{lock(sync)busy=false;}
    }
    internal long Free(string path)=>available?.Invoke(path)??new DriveInfo(path).AvailableFreeSpace;
    public static void CheckCapacity(string path,long bytes)
    {
        CheckAvailable(new DriveInfo(path).AvailableFreeSpace,bytes);
    }
    public static void CheckAvailable(long free,long bytes)
    {
        var required=RequiredSpace(bytes);
        if(free<required)throw new InvalidOperationException($"Insufficient storage: need {required/1e9:0.0} GB including working space, but only {free/1e9:0.0} GB is free.");
    }
    static long RequiredSpace(long bytes)=>checked(bytes+Math.Max(10L*1024*1024*1024,bytes/10));
    public static async Task Verify(string source,string target,bool permissions=true)
    {
        var left=new DirectoryInfo(source);var right=new DirectoryInfo(target);
        if(left.LinkTarget!=null||right.LinkTarget!=null)throw new InvalidOperationException("Migration roots must be directories.");
        if(permissions&&File.GetUnixFileMode(source)!=File.GetUnixFileMode(target))throw new InvalidOperationException("Copied directory permissions differ.");
        var entries=left.GetFileSystemInfos().OrderBy(f=>f.Name,StringComparer.Ordinal).ToArray();
        if(!entries.Select(f=>f.Name).SequenceEqual(right.GetFileSystemInfos().Select(f=>f.Name).Order(StringComparer.Ordinal)))throw new InvalidOperationException("Copied directory entries differ.");
        foreach(var entry in entries)
        {
            var path=Path.Combine(target,entry.Name);var other=new FileInfo(path);
            if(entry.LinkTarget!=null || other.LinkTarget!=null)
            {if(entry.LinkTarget!=other.LinkTarget)throw new InvalidOperationException("Copied symbolic link differs.");continue;}
            if(permissions&&File.GetUnixFileMode(entry.FullName)!=File.GetUnixFileMode(path))throw new InvalidOperationException("Copied file permissions differ.");
            if(entry is DirectoryInfo){await Verify(entry.FullName,path,permissions);continue;}
            if(other.Length!=((FileInfo)entry).Length)throw new InvalidOperationException("Copied file size differs.");
            await using var a=File.OpenRead(entry.FullName);await using var b=File.OpenRead(path);
            var first=await SHA256.HashDataAsync(a);var second=await SHA256.HashDataAsync(b);
            if(!first.SequenceEqual(second))throw new InvalidOperationException("Copied file checksum differs.");
        }
    }
}
