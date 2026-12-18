using Xur.Agent;
using Xur.Domain;

static partial class DataStorageTests
{
    static readonly DataStorageRequest containers=new("containers",Fixture.Uuid,RemoveSource:true);
    const UnixFileMode SharedDriveMode=UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute|
        UnixFileMode.GroupRead|UnixFileMode.GroupWrite|UnixFileMode.GroupExecute|
        UnixFileMode.OtherRead|UnixFileMode.OtherWrite|UnixFileMode.OtherExecute;

    static async Task ContainerStorage(Action<bool,string> check)
    {
        using var f=new Fixture{Mounted=true};
        var graph=f.Root+"/containers/storage";
        var data=graph+"/volumes/t3/_data";
        var drive=Directory.CreateDirectory(f.Root+"/mounts/"+Fixture.Uuid);
        Directory.CreateDirectory(data);
        File.WriteAllText(graph+"/storage.lock","lock");
        File.WriteAllText(data+"/save","contents");
        var running=false;var corrupt=false;var copy=false;var measurements=0;
        var serviceRuntime=new PersistedComputeTests.Runtime();
        async Task<ProcessResult> Run(string exe,string[] args,int seconds)
        {
            if(exe=="du")measurements++;
            if(exe=="podman")return new(0,args[0]=="info"?graph+" overlay "+graph+"/volumes":running||serviceRuntime.Instances.Count>0?"busy":"");
            if(exe=="rsync")
            {
                if(args[0]=="--version")return new(0,"");
                check(args.Contains("-aHAXSx")&&args.Contains("--numeric-ids"),"Container migration preserves links, ACLs, device nodes and extended attributes");
                if(args.Contains("--dry-run"))
                {
                    check(args.Contains("--checksum")&&args.Contains("--delete")&&args.Contains("--itemize-changes"),"Verification checks file contents and detects extra entries");
                    return new(0,corrupt?">fc........ volumes/t3/_data/save":"");
                }
                copy=true;
                check(Directory.Exists(graph+"/storage.lock")&&File.Exists(graph+"/volumes"),"The Podman path rejects new writes while the old store is detached");
                return await Processes.Run("cp",["-a",args[^2]+".",args[^1]]);
            }
            if(exe=="mount"&&args[0]=="--bind")return new(1,"Injected mount failure");
            if(exe=="rm")throw new Exception("The source must survive a failed move");
            return await f.Run(exe,args,seconds);
        }
        var storage=new DataStorage(f.Root+"/state",Run,f.Root+"/mounts",graph+"/volumes",_=>f.Free);
        foreach(var invalid in new[]{"inherit","system","smb-"+new string('a',32),"../../data","bad0-1111"})
            await Reject(()=>storage.Estimate(containers with{Destination=invalid}),"Container moves reject invalid or unavailable targets: "+invalid,check);
        await Reject(()=>storage.Move(containers with{RemoveSource=false}),"Container moves require explicit removal consent",check);
        f.ReadOnly=true;
        await Reject(()=>storage.Move(containers),"Container moves reject read-only targets",check);
        f.ReadOnly=false;f.Free=100;
        await Reject(()=>storage.Move(containers),"Container moves reserve destination working space",check);
        f.Free=100L<<30;
        var estimate=await storage.Estimate(containers);
        check(estimate.Bytes>0&&estimate.Available==f.Free&&estimate.Required>estimate.Bytes,"Container preview measures allocated space and reserves headroom");
        var xur=Path.Combine(drive.FullName,"xur");
        check(!Path.Exists(xur),"Reviewing a fresh drive does not create storage folders");
        async Task RejectUnsafeFolder(DataStorage agent,DirectoryInfo folder)
        {
            var before=measurements;
            var mode=folder.UnixFileMode;
            folder.UnixFileMode=mode|UnixFileMode.OtherWrite;
            string? error=null;
            try{await agent.Estimate(containers);}
            catch(InvalidOperationException e){error=e.Message;}
            finally{folder.UnixFileMode=mode;}
            check(error!=null&&error.Contains(folder.FullName)&&error.Contains("writable by everyone")&&measurements==before,
                "Container review identifies the writable folder before measuring the store: "+folder.Name);
        }
        var originalMode=drive.UnixFileMode;
        drive.UnixFileMode=SharedDriveMode;
        var protection=(await storage.Estimate(containers)).Protection!;
        drive.Refresh();
        check(protection is {CurrentMode:"0777",ProtectedMode:"1777"}&&protection.Path==drive.FullName&&
            drive.UnixFileMode==SharedDriveMode&&!Path.Exists(xur),"Review proposes the sticky bit on a shared drive without changing permissions");
        await Reject(()=>storage.ProtectContainerDrive(new("system",protection!.Digest)),"Drive protection cannot target the system drive",check);
        await Reject(()=>storage.ProtectContainerDrive(new(Fixture.Uuid,protection!.Digest)),"A stale mount listing cannot change a folder on the system drive",check);
        drive.UnixFileMode|=UnixFileMode.StickyBit;
        check((await storage.Estimate(containers)).Protection==null,"A protected shared drive needs no new permission change");
        var shared=Directory.CreateDirectory(xur);
        await RejectUnsafeFolder(storage,shared);
        var desktop=new DataStorage(f.Root+"/state",Run,f.Root+"/other-mounts",graph+"/volumes",_=>f.Free);
        await RejectUnsafeFolder(desktop,shared);
        check((await desktop.Estimate(containers)).Bytes==estimate.Bytes&&!Directory.Exists(f.Root+"/other-mounts"),
            "A desktop mount alias can be reviewed without mounting the drive again");
        check(!shared.EnumerateFileSystemInfos().Any(),"Review leaves the shared Xur directory untouched");
        shared.Delete();
        Directory.CreateSymbolicLink(xur,f.Root+"/state");
        await Reject(()=>storage.Estimate(containers),"Container review rejects linked Xur directories",check);
        Directory.Delete(xur);
        drive.UnixFileMode=originalMode;
        storage.ContainerJobsBusy=()=>true;
        await Reject(()=>storage.Move(containers),"Image preparation excludes container moves",check);
        storage.ContainerJobsBusy=()=>false;
        drive.UnixFileMode|=UnixFileMode.OtherWrite;
        await Reject(()=>storage.Move(containers),"World-writable paths cannot take over root-owned Podman storage",check);
        drive.UnixFileMode&=~UnixFileMode.OtherWrite;
        running=true;
        await Reject(()=>storage.Move(containers),"Unmanaged running containers block relocation",check);
        check(!copy&&File.Exists(data+"/save"),"Preflight failures leave the live store in place");
        running=false;
        using(var writer=File.Open(data+"/save",FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
            await Reject(()=>storage.Move(containers),"An open writer survives a directory rename and prevents migration",check);
        check(!copy&&File.Exists(data+"/save"),"A busy store is restored before copying starts");
        corrupt=true;
        var compute=new PersistedCompute(f.Root+"/state",serviceRuntime);
        compute.Register("t3-code",new("saved-t3","T3 Code",T3CodeTests.Recipe(),[],"coding"));
        await compute.Reconcile();
        var runtime=new WorkloadRuntime(f.Root+"/state/workloads",new RecipeCatalog("catalog"),dataStorage:storage){Compute=compute};
        var id=await runtime.MoveStorage(containers,approved:compute.StorageServices());
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(runtime.StorageMoveBusy)await Task.Delay(10,timeout.Token);
        check(storage.LastJob is {Stage:"Failed",RestartError:null} job&&job.Id==id&&job.Message.Contains("did not match")&&
            serviceRuntime.Stops==1&&serviceRuntime.Starts==2&&serviceRuntime.Instances.Count==1,
            "A container checksum mismatch restores T3 after the original store is reattached");
        check(copy&&!storage.Selected("containers")&&File.ReadAllText(data+"/save")=="contents","Verification failure restores the untouched system store");
        compute.SetEnabled("t3-code",false);
        await compute.Reconcile();
        corrupt=false;
        await Reject(()=>storage.Move(containers),"An unsuccessful bind mount rolls back the committed selection",check);
        check(!storage.Selected("containers")&&File.ReadAllText(data+"/save")=="contents"&&storage.LastJob?.Stage=="Failed","A failed switch restores the old store and records failure");
        // Simulate a process exit after the atomic exchange but before commit.
        Directory.Move(graph,graph+".temp");
        Directory.Move(graph+".xur-original",graph);
        Directory.Move(graph+".temp",graph+".xur-original");
        await storage.RestoreLocalMounts();
        check(File.ReadAllText(data+"/save")=="contents","Restart recovers the original Podman directory before a selection is committed");
    }

    // Opt-in Linux smoke test. Run as root in a private mount namespace.
    // Only hardware discovery is simulated. Podman uses a disposable graph root.
    public static async Task ContainerSmoke(Action<bool,string> check,string filesystem)
    {
        using var f=new Fixture{Mounted=true};
        var graph=f.Root+"/containers/storage";
        var drive=f.Root+"/mounts/"+Fixture.Uuid;
        Directory.CreateDirectory(drive);
        Directory.CreateDirectory(graph);
        async Task<ProcessResult> Run(string exe,string[] args,int seconds)
        {
            if(exe=="podman")return await Processes.Run("podman",["--root",graph,"--runroot",f.Root+"/run","--storage-driver","overlay",..args],seconds);
            if(exe is "findmnt" or "lsblk"||exe=="mount"&&args.Contains("--uuid"))return await f.Run(exe,args,seconds);
            return await Processes.Run(exe,args,seconds);
        }
        async Task<string> Command(string exe,params string[] args)
        {
            var result=await Run(exe,args,60);
            if(result.ExitCode!=0)throw new Exception(exe+" failed: "+result.Output);
            return result.StandardOutput.Trim();
        }
        DataStorage Agent()=>new(f.Root+"/state",Run,f.Root+"/mounts",graph+"/volumes",_=>f.Free);
        var disk=f.Root+"/drive.img";
        using(var image=File.Create(disk))image.SetLength(512L<<20);
        await Command(filesystem=="xfs"?"mkfs.xfs":"mkfs.ext4","-q",disk);
        await Command("mount","-o","loop,nodev,nosuid",disk,drive);
        try
        {
            File.WriteAllText(f.Root+"/witness","inside the image");
            await Command("tar","-C",f.Root,"-cf",f.Root+"/layer.tar","witness");
            await Command("podman","import",f.Root+"/layer.tar","localhost/xur-storage-smoke");
            await Command("podman","volume","create","t3");
            var data=graph+"/volumes/t3/_data";
            File.WriteAllText(data+"/save","contents");
            await Command("ln",data+"/save",data+"/link");
            File.CreateSymbolicLink(data+"/symlink","save");
            await Command("setfattr","-n","user.test","-v","preserved",data+"/save");
            await Command("mkfifo",data+"/fifo");
            var storage=Agent();
            File.SetUnixFileMode(drive,SharedDriveMode);
            var xur=Directory.CreateDirectory(drive+"/xur",UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            var previous=xur.UnixFileMode;
            await Command("setfacl","-m","u:65534:rwx",xur.FullName);
            await Reject(()=>storage.Estimate(containers),"A named ACL writer blocks review even on a root-owned Xur folder",check);
            await Command("setfacl","-m","m::r-x",xur.FullName);
            check((await storage.Estimate(containers)).Protection!=null,"An ACL mask that denies writes keeps the Xur folder eligible");
            await Command("setfacl","-b",xur.FullName);
            File.SetUnixFileMode(drive,SharedDriveMode&~UnixFileMode.OtherWrite);
            await Command("setfacl","-m","g:65534:r-x",drive);
            check((await storage.Estimate(containers)).Protection==null,"A read-only ACL entry does not trigger protection on a root-group writable drive");
            await Command("setfacl","-m","g:65534:rwx",drive);
            check((await storage.Estimate(containers)).Protection is {CurrentMode:"0775",ProtectedMode:"1775"},
                "A drive shared through a named group offers the same sticky-bit protection");
            await Command("setfacl","-b",drive);
            File.SetUnixFileMode(drive,SharedDriveMode);
            var protection=(await storage.Estimate(containers)).Protection!;
            await Reject(()=>storage.Move(containers),"Direct moves cannot silently change shared drive permissions",check);
            await Command("chown","65534",xur.FullName);
            await Reject(()=>storage.ProtectContainerDrive(new(Fixture.Uuid,protection.Digest)),"A changed Xur folder owner blocks drive protection before chmod",check);
            check(File.GetUnixFileMode(drive)==SharedDriveMode,"Unsafe child folders leave the drive root untouched");
            await Command("chown","0",xur.FullName);
            File.SetUnixFileMode(drive,SharedDriveMode&~UnixFileMode.OtherRead);
            await Reject(()=>storage.ProtectContainerDrive(new(Fixture.Uuid,protection.Digest)),"A permission change invalidates drive protection approval",check);
            File.SetUnixFileMode(drive,SharedDriveMode);
            protection=(await storage.Estimate(containers)).Protection!;
            await storage.ProtectContainerDrive(new(Fixture.Uuid,protection.Digest));
            xur.Refresh();
            check(File.GetUnixFileMode(drive)==(SharedDriveMode|UnixFileMode.StickyBit)&&xur.UnixFileMode==previous&&
                (await storage.Estimate(containers)).Protection==null,"Only the sticky bit changes on a shared drive, preserving private Xur folders");
            Task<ProcessResult> OtherUser(params string[] args)=>Run("env",["--chdir="+drive,"setpriv","--reuid=65534","--regid=65534","--clear-groups","--no-new-privs",..args],10);
            check((await OtherUser("mkdir","user-data")).ExitCode==0&&(await OtherUser("rmdir","user-data")).ExitCode==0&&
                (await OtherUser("mv","xur","replaced")).ExitCode!=0&&Directory.Exists(xur.FullName),
                "Another user can manage their own files but cannot replace Xur's folder");
            await Reject(()=>storage.ProtectContainerDrive(new(Fixture.Uuid,protection.Digest)),"Replaying drive protection approval is rejected",check);
            await storage.Move(containers);
            var external=storage.Config().Locations["containers"].Path;
            check(!Directory.Exists(graph+".xur-original")&&File.ReadAllText(external+"/volumes/t3/_data/save")=="contents","Podman switched to the managed drive and the old system copy was removed");
            check((await storage.Status()).Groups.Single(g=>g.Id=="unsloth").CurrentDrive==Fixture.Uuid,"Unsloth data in Podman volumes reports the container drive");
            var instance=await Command("podman",["create","--pull=never","--network=none",..T3CodeRuntime.ContainerArguments(),
                "--volume","t3:/home/node","localhost/xur-storage-smoke","/bin/true"]);
            check(instance.Length>0,"Podman accepts T3 runtime mounts and the relocated home volume");
            await Command("podman","rm",instance);
            var imagePath=await Command("podman","image","mount","localhost/xur-storage-smoke");
            try
            {
                check(File.ReadAllText(imagePath+"/witness")=="inside the image","Podman can mount the relocated overlay image and read its contents");
                await Reject(()=>storage.Move(containers with{Destination="system"}),"A mounted image prevents a second move",check);
            }
            finally{await Command("podman","image","unmount","localhost/xur-storage-smoke");}
            await Command("umount",graph);
            await Command("umount",drive);
            f.Present=false;
            storage=Agent();
            await storage.RestoreLocalMounts();
            var status=(await storage.Status()).Groups.Single(g=>g.Id=="containers");
            check(status.Selection==Fixture.Uuid&&status.Available==null&&status.Error!=null&&(await Run("podman",["ps"],60)).ExitCode!=0,"A missing drive blocks Podman without creating a replacement store");
            await Command("mount","-o","loop,nodev,nosuid",disk,drive);
            f.Present=true;
            await storage.RestoreLocalMounts();
            check((await Command("podman","volume","inspect","--format","{{.Mountpoint}}","t3"))==data,"A reconnected drive restores the original named volume path");
            var alias=Directory.CreateDirectory(f.Root+"/other mount").FullName;
            await Command("mount","--bind",drive,alias);
            try
            {
                var aliasFile=Path.Combine(alias,Path.GetRelativePath(drive,external),"volumes/t3/_data/save");
                using var writer=File.Open(aliasFile,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);
                await Reject(()=>storage.Move(containers with{Destination="system"}),"A writer on another mount of the same drive blocks the move",check);
                check(storage.Config().Locations["containers"].Path==external&&File.Exists(data+"/save"),"A blocked move keeps the current store attached");
            }
            finally{await Command("umount",alias);}
            await Command("mount","--bind",external+"/volumes/t3/_data",alias);
            try
            {
                await Reject(()=>storage.Move(containers with{Destination="system"}),"A volume still mounted outside Podman blocks the move",check);
            }
            finally{await Command("umount",alias);}
            await storage.Move(containers with{Destination="system"});
            check(!Directory.Exists(external)&&File.ReadAllText(data+"/symlink")=="contents"&&
                (await Command("stat","-c","%i",data+"/save",data+"/link")).Split('\n').Distinct().Count()==1&&
                (await Command("getfattr","--only-values","-n","user.test",data+"/save"))=="preserved"&&
                (await Command("stat","-c","%F",data+"/fifo"))=="fifo","Moving back preserves links, special files and extended attributes");
            await Command("umount",graph);
            await Agent().RestoreLocalMounts();
            check(await Command("podman","volume","inspect","--format","{{.Mountpoint}}","t3")==data,"A managed system store reattaches after restart");
        }
        finally
        {
            await Run("umount",[graph],30);
            await Command("umount",drive);
        }
    }
}
