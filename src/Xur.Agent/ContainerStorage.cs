using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class DataStorage
{
    // Podman records absolute paths in its database. Keep GraphRoot and VolumePath
    // stable, including for stopped containers and native services using volumes.
    string GraphRoot=>Path.GetDirectoryName(volumes)!;
    string GraphParent=>Path.GetDirectoryName(GraphRoot)!;
    string OriginalStore=>GraphRoot+".xur-original";
    readonly SemaphoreSlim containerMount=new(1,1);
    public Func<bool> ContainerJobsBusy {get;set;}=()=>false;

    string StoreRoot(string? uuid)=>uuid==null?GraphParent:Path.Combine(mountRoot,uuid);

    string StoreBase(DataStorageConfig config,string? uuid)
    {
        if(!Guid.TryParseExact(config.Installation,"N",out _)||uuid!=null&&!Uuid(uuid))
            throw new InvalidOperationException("Invalid container storage location.");
        return uuid==null?Path.Combine(GraphParent,".xur"):LocalRoot(uuid,config.Installation);
    }

    string StorePath(DataStorageConfig config,string? uuid,string generation)
    {
        if(!Guid.TryParseExact(generation,"N",out _))throw new InvalidOperationException("Invalid container storage location.");
        return Path.Combine(StoreBase(config,uuid),generation,"containers");
    }

    static DirectoryTree.Metadata Identity(string path)
    {
        using var tree=new DirectoryTree(path);
        return tree.Identity;
    }

    // The bind mount and its backing directory have different mount IDs.
    static bool SameDirectory(DirectoryTree.Metadata x,DirectoryTree.Metadata y)=>
        x.DeviceMajor==y.DeviceMajor&&x.DeviceMinor==y.DeviceMinor&&x.Inode==y.Inode;
    static bool SameDirectory(string a,string b)=>SameDirectory(Identity(a),Identity(b));

    static void CheckStore(string path)
    {
        using var store=new DirectoryTree(path);
        var file=DirectoryTree.Inspect(store.Root,"storage.lock");
        if(!store.Within(file)||file.Kind!="file")
            throw new InvalidOperationException("The expected Podman storage lock is missing. Inspect the selected container store.");
    }

    void CheckLocation(DataStorageConfig config,StorageLocation location)
    {
        var generation=Path.GetFileName(Path.GetDirectoryName(location.Path));
        if(location.ConnectionId!=null||generation==null||location.Path!=StorePath(config,location.Uuid,generation))
            throw new InvalidOperationException("Invalid container storage location.");
        CheckStoreParents(location,StoreCheck.Existing);
        CheckStore(location.Path);
    }

    // Keep root-owned Podman data out of directories where another account
    // could replace a path component during a copy or a future boot.
    enum StoreCheck { Review, Create, Existing }
    DriveProtection? CheckStoreParents(StorageLocation location,StoreCheck check,string? mountedAt=null)
    {
        var root=StoreRoot(location.Uuid);
        var parts=DirectoryTree.Parts(Path.GetRelativePath(root,location.Path));
        var path=mountedAt??root;
        var owner=Identity(state);
        using var tree=new DirectoryTree(path);
        DriveProtection? protection=null;
        void Trusted(DirectoryTree folder,bool driveRoot=false)
        {
            var entry=folder.Identity;
            if(!tree.Within(entry))throw new InvalidOperationException($"Container storage cannot cross another mount at {path}.");
            var mode=(UnixFileMode)entry.Mode;
            if(entry.Uid!=owner.Uid)
                throw new InvalidOperationException($"Container storage requires {path} to be owned by UID {owner.Uid}. It belongs to UID {entry.Uid}. Choose another drive or correct this folder's owner.");
            var problem=mode.HasFlag(UnixFileMode.OtherWrite)?"is writable by everyone":
                mode.HasFlag(UnixFileMode.GroupWrite)&&entry.Gid!=owner.Gid?$"is writable by group {entry.Gid}":
                folder.HasNamedWriter()?"grants write access through its access control list":null;
            if(problem==null)return;
            // Only the drive root may be shared. With the sticky bit, other
            // users cannot replace the root-owned Xur directory beneath it.
            if(driveRoot&&location.Uuid is {} uuid)
            {
                if(mode.HasFlag(UnixFileMode.StickyBit))return;
                if(check==StoreCheck.Review)
                {
                    protection=PlanProtection(uuid,path,entry);
                    return;
                }
            }
            throw new InvalidOperationException($"Container storage cannot use {path} because it {problem}. Restrict write access to root on this folder or choose another drive.");
        }
        Trusted(tree,driveRoot:true);
        foreach(var part in parts)
        {
            path=Path.Combine(path,part);
            if(check==StoreCheck.Review)
            {
                // Only a missing component ends the review. Links and inaccessible
                // folders must fail before the active workloads are interrupted.
                FileAttributes attributes;
                try{attributes=File.GetAttributes(path);}
                catch(FileNotFoundException){return protection;}
                if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new InvalidOperationException($"Container storage requires a local folder at {path}. Check for a file or symbolic link there.");
            }
            if(check==StoreCheck.Create&&!Path.Exists(path))Directory.CreateDirectory(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            using var child=new DirectoryTree(path);
            Trusted(child);
        }
        return protection;
    }

    DriveProtection? ReviewStoreDestination(DataStorageConfig config,StorageMount? drive,StorageMount[] mounts)
    {
        // A desktop may have mounted this drive before Xur. Inspect the existing
        // mount without mounting it or creating a destination during review.
        if(drive!=null)
        {
            var managed=StoreRoot(drive.Uuid);
            // findmnt appends [/subfolder] for binds of a subtree. Such a
            // mount cannot establish the permissions at the filesystem root.
            var mounted=mounts.FirstOrDefault(m=>m.Path==managed)??
                mounts.FirstOrDefault(m=>m.Uuid==drive.Uuid&&Candidate(m)&&!m.Source.EndsWith(']'));
            if(mounted==null||mounted.Uuid!=drive.Uuid||!Candidate(mounted)||mounted.Source.EndsWith(']'))
                throw new InvalidOperationException("Mount the selected drive at its filesystem root with write access before moving container storage.");
            drive=mounted;
        }
        return CheckStoreParents(new(drive?.Uuid,StoreBase(config,drive?.Uuid)),StoreCheck.Review,drive?.Path);
    }

    DataStorageGroup ContainerStatus(DataStorageConfig config,StorageMount[] mounts)
    {
        var location=config.Locations.GetValueOrDefault("containers");
        var drive=location?.Uuid;
        DataStorageGroup Row(long? free,string? error)=>new("containers","Container storage",drive??"system",[location?.Path??GraphRoot],free,error);
        try
        {
            if(location!=null)
            {
                if(drive!=null&&!mounts.Any(m=>m.Path==Path.Combine(mountRoot,drive)&&m.Uuid==drive&&Candidate(m)))
                    return Row(null,"Reconnect the selected container drive and refresh usage. Containers need this drive to start.");
                CheckLocation(config,location);
                if(!SameDirectory(GraphRoot,location.Path))return Row(null,"Container storage is offline. Refresh usage to reconnect it.");
            }
            else if(Guarded(GraphRoot)||Directory.Exists(GraphRoot)&&Identity(GraphRoot).Mount!=Identity(GraphParent).Mount)
                return Row(null,"Container storage is interrupted or mounted outside Xur. Check the mount and refresh usage.");
            return Row(Free(Directory.Exists(GraphRoot)?GraphRoot:state),null);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {return Row(null,"Container storage is unavailable. Check the selected drive and refresh usage.");}
    }

    async Task<StorageEstimate> EstimateContainers(DataStorageRequest request,DataStorageConfig config)
    {
        if(!request.RemoveSource||request.Items!=null||string.IsNullOrEmpty(request.Destination))
            throw new InvalidOperationException("Confirm removal of the original container store after verification.");
        var mounts=await StorageMounts.Read(run);
        var current=ContainerStatus(config,mounts);
        if(current.Error!=null)throw new InvalidOperationException(current.Error);
        if(current.Selection==request.Destination)throw new InvalidOperationException("Container storage already uses this drive.");
        var drive=DataDrives(mounts).FirstOrDefault(d=>d.Uuid==request.Destination);
        if(request.Destination!="system"&&drive==null)throw new InvalidOperationException("Choose a writable local ext4 or XFS drive.");
        if(!Directory.Exists(GraphRoot))throw new InvalidOperationException("There is no container store to move.");
        if(ContainerJobsBusy())throw new InvalidOperationException("Wait for container preparation to finish and stop t3os if it is running before moving storage.");
        var protection=ReviewStoreDestination(config,drive,mounts);
        try{await Checked("rsync",["--version"],15,"Check rsync on the server.");}
        catch(System.ComponentModel.Win32Exception){throw new InvalidOperationException("Install rsync on the server before moving container storage.");}
        CheckStore(GraphRoot);
        var size=await run("du",["--summarize","--one-file-system","--block-size=1","--",GraphRoot],120);
        if(size.ExitCode!=0||!long.TryParse(size.StandardOutput.Split('\t')[0],out var bytes)||bytes<0)
            throw new InvalidOperationException("Could not measure container storage. Wait for container changes to finish and retry.");
        var free=drive?.Available??Free(GraphParent);
        CheckAvailable(free,bytes);
        return new(bytes,free,RequiredSpace(bytes),protection);
    }

    // A plain empty mount point would let Podman silently initialize a second
    // store before the drive comes back. Both its lock and volume paths must
    // fail closed, even between a reboot and the first agent start.
    const string GuardMarker="Xur container storage mount point\n";
    static bool Guarded(string path)=>Directory.Exists(path+"/storage.lock")&&
        File.Exists(path+"/volumes")&&new FileInfo(path+"/volumes").LinkTarget==null&&File.ReadAllText(path+"/volumes")==GuardMarker;

    async Task ExchangeOriginal()
    {
        using var parent=new DirectoryTree(GraphParent);
        DirectoryTree.Exchange(parent.Root,Path.GetFileName(GraphRoot),Path.GetFileName(OriginalStore));
        await FlushCopy(GraphParent);
    }

    sealed record StoreMount(string Id,string Device,string Root,string Target);

    static IEnumerable<StoreMount> StoreMounts()
    {
        // mountinfo includes bind roots, unlike findmnt --df. Normalize directory
        // boundaries so paths with common prefixes cannot match each other.
        static string Folder(string value)=>value.Replace(@"\040"," ").Replace(@"\011","\t")
            .Replace(@"\012","\n").Replace(@"\134","\\").TrimEnd('/')+"/";
        foreach(var line in File.ReadLines("/proc/self/mountinfo"))
        {
            var fields=line.Split(' ',6);
            yield return new(fields[0],fields[2],Folder(fields[3]),Folder(fields[4]));
        }
    }

    static void NoSubmounts(string path)
    {
        var prefix=path+"/";
        if(StoreMounts().Any(m=>m.Target!=prefix&&m.Target.StartsWith(prefix,StringComparison.Ordinal)))
            throw new InvalidOperationException("Unmount nested filesystems before moving container storage.");
    }

    // Xur's UUID mount can coexist with a desktop automount. Translate the
    // detached directory into every path by which a process could have opened it.
    static string[] StoreAliases(string source)
    {
        var mounts=StoreMounts().ToArray();
        var id=Identity(source).Mount.ToString();
        var owner=mounts.SingleOrDefault(m=>m.Id==id);
        if(owner==null||!source.StartsWith(owner.Target,StringComparison.Ordinal))
            throw new InvalidOperationException("The container storage mount changed.");
        var directory=owner.Root+source[owner.Target.Length..]+"/";
        var paths=new List<string>();
        foreach(var mount in mounts.Where(m=>m.Device==owner.Device))
        {
            if(mount.Root.StartsWith(directory,StringComparison.Ordinal))
                throw new InvalidOperationException("A container folder is still mounted elsewhere. Unmount it before moving storage.");
            if(directory.StartsWith(mount.Root,StringComparison.Ordinal))
                paths.Add(mount.Target+directory[mount.Root.Length..]);
        }
        return paths.ToArray();
    }

    // Renaming the original system directory does not close handles held by
    // host processes. Check after detaching and again before removing it.
    static void NoOpenWriters(string source)
    {
        var prefixes=StoreAliases(source);
        foreach(var process in Directory.EnumerateDirectories("/proc"))
        {
            if(!int.TryParse(Path.GetFileName(process),out _))continue;
            try
            {
                foreach(var fd in Directory.EnumerateFiles(process+"/fd"))
                {
                    if(new FileInfo(fd).LinkTarget is not {} path||!prefixes.Any(prefix=>path.StartsWith(prefix,StringComparison.Ordinal)))continue;
                    var flags=File.ReadLines(process+"/fdinfo/"+Path.GetFileName(fd))
                        .FirstOrDefault(line=>line.StartsWith("flags:",StringComparison.Ordinal));
                    if(flags==null||(Convert.ToUInt32(flags[6..].Trim(),8)&3)!=0)
                        throw new InvalidOperationException("A host process still has container files open for writing. Stop it before moving storage.");
                }
            }
            catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            { /* The process exited, closed the descriptor, or is outside our visibility. */ }
        }
    }

    async Task DetachStore(StorageLocation? location)
    {
        NoSubmounts(GraphRoot);
        if(location==null)
        {
            if(Identity(GraphRoot).Mount!=Identity(GraphParent).Mount)
                throw new InvalidOperationException("The Podman store is already a separate mount.");
            NoLinks(OriginalStore);
            if(!Path.Exists(OriginalStore))
            {
                Directory.CreateDirectory(OriginalStore+"/storage.lock");
                File.WriteAllText(OriginalStore+"/volumes",GuardMarker);
                await FlushCopy(GraphParent);
            }
            if(!Guarded(OriginalStore))throw new InvalidOperationException("Inspect the previous container move before retrying.");
            await ExchangeOriginal();
        }
        else
        {
            if(!SameDirectory(GraphRoot,location.Path))throw new InvalidOperationException("The container mount changed.");
            await Checked("umount",["--",GraphRoot],30,"Container storage is still in use.");
        }
        if(!Guarded(GraphRoot))throw new InvalidOperationException("The protected container mount point is missing.");
    }

    async Task AttachStore(DataStorageConfig config)
    {
        if(!config.Locations.TryGetValue("containers",out var location))
        {
            if(!Guarded(GraphRoot))return;
            CheckStore(OriginalStore);
            await ExchangeOriginal();
            return;
        }
        if(location.Uuid!=null)await Mount(location.Uuid);
        CheckLocation(config,location);
        if(SameDirectory(GraphRoot,location.Path))return;
        if(!Guarded(GraphRoot)||Identity(GraphParent).Mount!=Identity(GraphRoot).Mount)
            throw new InvalidOperationException("Refusing to cover an unexpected container storage directory.");
        await Checked("mount",["--bind",location.Path,GraphRoot],30,"Could not attach the selected container store.");
        if(!SameDirectory(GraphRoot,location.Path))throw new InvalidOperationException("Container mount verification failed.");
    }

    async Task RestoreContainerMount()
    {
        if(!await containerMount.WaitAsync(0))return;
        try{if(!Busy)await AttachStore(Config());}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {Console.Error.WriteLine("Could not restore container storage: "+Redaction.Logs(e.Message));}
        finally{containerMount.Release();}
    }

    async Task CheckPodman()
    {
        var info=await run("podman",["info","--format","{{.Store.GraphRoot}} {{.Store.GraphDriverName}} {{.Store.VolumePath}}"],60);
        if(info.ExitCode!=0||info.StandardOutput.Trim()!=GraphRoot+" overlay "+volumes)
            throw new InvalidOperationException("Moving containers requires Podman's standard local overlay store and volume path.");
        var running=await run("podman",["ps","--quiet"],60);
        if(running.ExitCode!=0||!string.IsNullOrWhiteSpace(running.StandardOutput))
            throw new InvalidOperationException("Stop all running Podman containers before moving their storage.");
    }

    async Task MoveContainers(DataStorageRequest request,string id,List<string> retained,Func<string,string,string,Task> report)
    {
        await containerMount.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.Combine(state,"app"));
            using var maintenance=File.Open(Path.Combine(state,"app","storage-maintenance.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
            var old=Config();
            var estimate=await EstimateContainers(request,old);
            if(estimate.Protection!=null)throw new InvalidOperationException("Review shared drive protection in Storage manager before moving containers.");
            var previous=old.Locations.GetValueOrDefault("containers");
            var source=previous?.Path??OriginalStore;
            var uuid=request.Destination=="system"?null:request.Destination;
            var destination=StorePath(old,uuid,id);
            var next=old with{Locations=new(old.Locations){["containers"]=new(uuid,destination)}};
            if(uuid!=null)await Mount(uuid);
            if(Path.Exists(destination))throw new InvalidOperationException("The destination already exists.");
            CheckStoreParents(next.Locations["containers"],StoreCheck.Create);
            using var target=new DirectoryTree(destination);
            CheckAvailable(Free(destination),estimate.Bytes);
            await CheckPodman();
            if(previous?.Uuid!=null)await Mount(previous.Uuid);
            var active=Identity(GraphRoot);
            retained.Add(source);
            await report("Copying","Copying images, container layers and named volumes. Containers are offline.",destination);
            var saving=false;
            try
            {
                await DetachStore(previous);
                using var original=new DirectoryTree(source);
                var stat=original.Identity;
                if(!SameDirectory(active,stat))
                    throw new InvalidOperationException("The original container directory changed.");
                CheckStore(source);
                NoSubmounts(source);
                NoOpenWriters(source);
                // Keep hard links, holes, ACLs, numeric owners, device nodes and
                // extended attributes (including overlay whiteouts and SELinux).
                string[] options=["-aHAXSx","--numeric-ids","--modify-window=-1"];
                string[] paths=["--",source+"/",destination+"/"];
                await Checked("rsync",[..options,..paths],86400,"Container copy failed.");
                await report("Verifying","Checking file contents, links and metadata before switching container storage.",destination);
                await FlushCopy(destination);
                var verify=await run("rsync",[..options,"--dry-run","--checksum","--itemize-changes","--delete",..paths],86400);
                if(verify.ExitCode!=0||!string.IsNullOrWhiteSpace(verify.StandardOutput))
                    throw new InvalidOperationException("The container copy did not match the original. Inspect the destination before retrying.");
                NoSubmounts(source);
                NoSubmounts(destination);
                NoOpenWriters(source);
                if(!stat.SameFile(Identity(source))||!target.Identity.SameFile(Identity(destination)))
                    throw new InvalidOperationException("Storage changed during the move.");
                CheckLocation(next,next.Locations["containers"]);
                // The saved selection is the recovery point. At every earlier
                // interruption the guard can be replaced by the original store.
                saving=true;
                await Save(ConfigPath,next);
                await AttachStore(next);
                await CheckPodman();
                await FlushCopy(destination);
            }
            catch
            {
                if(saving)
                {
                    if(Directory.Exists(destination)&&SameDirectory(GraphRoot,destination))await DetachStore(next.Locations["containers"]);
                    await Save(ConfigPath,old);
                }
                await AttachStore(old);
                retained.Clear();
                retained.Add(previous?.Path??GraphRoot);
                throw;
            }

            await report("Cleaning","Podman opened the verified copy. Removing the original container store…",destination);
            try
            {
                if(previous?.Uuid!=null)await Mount(previous.Uuid);
                if(uuid!=null)await Mount(uuid);
                if(previous!=null)CheckLocation(old,previous);
                if(!SameDirectory(active,Identity(source))||
                    !target.Identity.SameFile(Identity(destination))||!SameDirectory(GraphRoot,destination)||SameDirectory(source,destination))
                    throw new InvalidOperationException("Container storage changed during cleanup.");
                NoSubmounts(source);
                NoOpenWriters(source);
                await Checked("rm",["--recursive","--force","--one-file-system","--preserve-root=all","--",source],86400,"Could not remove the original container store.");
                retained.Clear();
            }
            catch(Exception e)
            {
                await report("Complete","Container storage moved. Inspect the old location for remaining files. "+Redaction.Logs(e.Message),destination);
                return;
            }
            await report("Complete","Container storage moved and verified. The original store was removed.",destination);
        }
        finally{containerMount.Release();}
    }
}
