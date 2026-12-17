using System.Text.Json;
using Xur.Agent;
using Xur.Domain;
static partial class DataStorageTests
{
    public static async Task Run(Action<bool,string> check)
    {
        using(var f=new Fixture())
        {
            var storage=f.Storage;
            check(storage.PathFor("models","models")==f.Root+"/state/models"&&!storage.Selected("unsloth"),"Unconfigured storage keeps existing models and Unsloth volumes");
            await storage.Move(new("default",Fixture.Uuid));
            var config=storage.Config();await storage.Require("unsloth");await storage.Require("models");
            check(config.Locations.Count==2&&config.DefaultUuid==Fixture.Uuid,"The default drive moves both inheriting data groups together");
            check(File.ReadAllText(storage.PathFor("unsloth","workspace")+"/dataset.txt")=="training data"&&File.ReadAllText(storage.PathFor("unsloth","studio")+"/settings.json")=="studio settings","Unsloth downloads, datasets and Studio state survive relocation");
            check(new FileInfo(storage.PathFor("unsloth","workspace")+"/model-link").LinkTarget=="dataset.txt","Relative Hugging Face-style cache links survive relocation");
            var inode=await Processes.Run("stat",["-c","%i",storage.PathFor("models","models")+"/blob.gguf",storage.PathFor("models","model-sets")+"/snapshot/model.gguf"]);
            check(inode.Output.Split('\n',StringSplitOptions.RemoveEmptyEntries).Distinct().Count()==1,"Model blobs and snapshot hard links remain deduplicated across directories");
            check(File.Exists(f.Root+"/state/models/blob.gguf")&&File.Exists(f.Workspace+"/dataset.txt"),"Successful storage migration retains every original");
            var status=await storage.Status();check(status.Job?.Stage=="Complete"&&status.Job.RetainedPaths.Length==4&&!status.Busy,"Completed migrations expose their retained sources");
            File.WriteAllText(f.Root+"/state/storage-move.json",JsonSerializer.Serialize(status.Job! with{Stage="Verifying"}));
            check(storage.LastJob is {Stage:"Interrupted"} committed&&committed.Message.Contains("verified and saved"),
                "A restart after a whole-library commit reports the new locations and retained originals");
            f.Present=false;
            await Reject(()=>storage.Require("unsloth"),"A missing selected drive fails closed",check);
            check((await storage.Status()).Groups.All(g=>g.Id=="containers"?g.Selection=="system":g.Available==null&&g.Error!=null),"A missing data drive never reports system disk space as available and the default leaves containers on the system disk");
            f.Present=true;f.WrongIdentity=true;
            await Reject(()=>storage.Require("models"),"A different filesystem at the selected mount is rejected",check);
            f.WrongIdentity=false;f.ReadOnly=true;
            await Reject(()=>storage.Require("unsloth"),"A read-only selected drive cannot start a workload",check);
            f.ReadOnly=false;
            await storage.Move(new("unsloth","system"));
            check(storage.Config().Overrides["unsloth"]=="system"&&storage.Config().Locations["unsloth"].Uuid==null&&storage.Config().Locations["models"].Uuid==Fixture.Uuid,"A workload override moves only its data while other workloads retain the default");
            await storage.Move(new("default","system"));
            check(storage.Config().Locations.Values.All(l=>l.Uuid==null)&&Directory.GetFiles(f.Root+"/state/storage-moves").Length==3,"Returning to system storage preserves migration history and explicit overrides");
            await storage.Move(new("unsloth","inherit"));
            check(!storage.Config().Overrides.ContainsKey("unsloth"),"A workload can return to inheriting the default without rewriting its data");
        }
        using(var f=new Fixture())
        {
            await f.Storage.Move(new("unsloth","system"));
            await f.Storage.Move(new("default",Fixture.Uuid));
            check(!f.Storage.Selected("unsloth")&&f.Storage.Selected("models"),"Default changes respect an explicit system-disk override");
        }
        using(var f=new Fixture())
        {
            f.FailCopy=true;
            await Reject(()=>f.Storage.Move(new("default",Fixture.Uuid)),"Copy errors abort the storage change",check);
            check(!f.Storage.Selected("models")&&!f.Storage.Selected("unsloth")&&File.Exists(f.Root+"/state/models/blob.gguf"),"A later group failing cannot partially commit an earlier verified group");
            check((await f.Storage.Status()).Job?.Stage=="Failed","Copy failures remain visible after the HTTP request finishes");
            f.FailCopy=false;await f.Storage.Move(new("default",Fixture.Uuid));
            check((await f.Storage.Status()).Job?.Stage=="Complete","Retry uses a fresh destination without destroying the partial copy");
        }
        using(var f=new Fixture())
        {
            f.Corrupt=true;
            await Reject(()=>f.Storage.Move(new("models",Fixture.Uuid)),"A same-length checksum mismatch aborts switching",check);
            check(!f.Storage.Selected("models"),"Unverified model copies are never selected");
        }
        using(var f=new Fixture())
        {
            f.Free=100;
            await Reject(()=>f.Storage.Move(new("default",Fixture.Uuid)),"Migration capacity includes headroom before copying",check);
            check(f.Copies==0&&!f.Storage.Selected("models"),"Insufficient space does not begin the copy");
            f.Free=100L<<30;f.Block=new(TaskCreationOptions.RunContinuationsAsynchronously);f.Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var move=f.Storage.Move(new("models",Fixture.Uuid));await f.Reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Reject(()=>f.Storage.Move(new("default","system")),"Concurrent migrations cannot interleave configuration writes",check);
            check(f.Storage.Busy,"Long copies expose busy state for update coordination");
            f.Block.SetResult();await move;
        }
        using(var f=new Fixture())
        {
            f.WrongVolume=true;
            await Reject(()=>f.Storage.Move(new("default",Fixture.Uuid)),"Unexpected legacy volume locations are not silently replaced with empty folders",check);
            check(f.Copies==0&&!f.Storage.Selected("unsloth"),"Volume identity is verified before any source is copied");
        }
        using(var f=new Fixture())
        {
            f.Free=20L<<30;f.Measured=3L<<30;
            await Reject(()=>f.Storage.Move(new("default",Fixture.Uuid)),"Capacity preflight sums both groups on the same drive",check);
            check(f.Copies==0,"The entire move fits before copying its first group");
        }
        using(var f=new Fixture())
        {
            Directory.CreateSymbolicLink(f.Root+"/mounts/"+Fixture.Uuid,f.Root+"/state");
            await Reject(()=>f.Storage.Move(new("models",Fixture.Uuid)),"A symlink cannot redirect the managed mount point",check);
        }
        using(var f=new Fixture())
        {
            await File.WriteAllTextAsync(f.Root+"/state/storage-move.json",JsonSerializer.Serialize(new DataStorageJob("old","Verifying","copying",DateTimeOffset.UtcNow,[f.Workspace])));
            check((await f.Storage.Status()).Job?.Stage=="Interrupted"&&!f.Storage.Selected("models"),"An interrupted process reports the unfinished move and keeps original locations");
            await Reject(()=>f.Storage.Move(new("default","../../wrong")),"Storage requests cannot supply arbitrary paths",check);
        }
        await Items(check);
        await ContainerStorage(check);
        await MoveWithServices(check);
        await WorkspaceRecovery(check);
        await StorageTransferTests.Run(check);
        await NetworkStorage(check);
        await Reject(()=>{DataStorage.CheckAvailable(20L<<30,19L<<30);return Task.CompletedTask;},"Download capacity reserves working space",check);
    }
    static async Task MoveWithServices(Action<bool,string> check)
    {
        foreach(var scenario in new[]{"Success","Copy failure","Restart failure"})
        {
            using var f=new Fixture{Block=new(TaskCreationOptions.RunContinuationsAsynchronously),Reached=new(TaskCreationOptions.RunContinuationsAsynchronously)};
            var serviceRuntime=new PersistedComputeTests.Runtime();
            var compute=new PersistedCompute(f.Root+"/state",serviceRuntime);
            compute.Register("t3-code",new("saved-t3","T3 Code",T3CodeTests.Recipe(),[],"coding"));
            await compute.Reconcile();
            var runtime=new WorkloadRuntime(f.Root+"/state/workloads",new RecipeCatalog("catalog"),dataStorage:f.Storage){Compute=compute};
            var review=runtime.StorageStatus(await f.Storage.Status());
            var request=new DataStorageRequest("default",Fixture.Uuid);
            await Reject(()=>runtime.MoveStorage(request),"An unreviewed move cannot stop a service",check);
            compute.Retry("t3-code");
            await Reject(()=>runtime.MoveStorage(request,approved:review.Services),"The agent rejects a changed service revision under the workload lock",check);
            f.FailCopy=scenario=="Copy failure";
            var id=await runtime.MoveStorage(request,approved:compute.StorageServices());
            await f.Reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var concurrent=compute.Reconcile();
            check(!concurrent.IsCompleted&&runtime.StorageMoveBusy&&serviceRuntime.Instances.Count==0&&serviceRuntime.Stops==1,
                "Background reconciliation cannot restart services while data is moving");
            var t3=new T3PersistedService(compute,new RecipeCatalog("catalog"),runtime,new ContainerLibrary(f.Root+"/state"));
            check(await t3.Status() is {State:"Paused for storage",Enabled:true},"T3 shows the temporary pause without switching off Auto-run");
            check(new PersistedCompute(f.Root+"/state",serviceRuntime).Services().Single() is {Enabled:true,Revision:2},
                "The saved Auto-run setting stays enabled across agent recovery");
            serviceRuntime.Fail=scenario=="Restart failure";
            f.Block.SetResult();
            await concurrent.WaitAsync(TimeSpan.FromSeconds(5));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while(runtime.StorageMoveBusy)await Task.Delay(10,timeout.Token);
            var job=runtime.StorageMove().Job!;
            check(job.Id==id&&job.Stage==(f.FailCopy?"Failed":"Complete")&&serviceRuntime.Starts==2&&!compute.PausedForStorage&&
                (serviceRuntime.Fail?job.RestartError?.Contains("T3 Code")==true:job.RestartError==null&&serviceRuntime.Instances.Count==1&&job.Message.Contains("Restarted T3 Code.")),
                "Storage reports the copy and service restart outcomes separately after "+scenario);
        }
    }
    static async Task WorkspaceRecovery(Action<bool,string> check)
    {
        using var f=new Fixture{Mounted=true};
        var storage=f.Storage;
        var dataset=(await storage.Inventory()).Items.Single(i=>i.Name=="dataset.txt");
        var request=new DataStorageRequest("items",Fixture.Uuid,[dataset.Id],true);
        await storage.Move(request);
        var path=f.Root+"/mounts/"+Fixture.Uuid;
        Directory.Move(path,f.Root+"/detached");
        f.Mounted=false;
        async Task<ProcessResult> Reboot(string exe,string[] args,int seconds)
        {
            var result=await f.Run(exe,args,seconds);
            if(exe=="mount"&&result.ExitCode==0)
            {
                Directory.Delete(path);
                Directory.Move(f.Root+"/detached",path);
            }
            return result;
        }
        var restarted=new DataStorage(f.Root+"/state",Reboot,f.Root+"/mounts",f.Root+"/volumes",_=>f.Free,inventoryLimit:12);
        check(!(await restarted.Inventory()).CanMove&&!f.Mounted,"A passive scan does not mount drives or offer unusable move links");
        await restarted.RestoreLocalMounts();
        Directory.CreateDirectory(f.Workspace+"/aaa");
        for(int i=0;i<20;i++)File.WriteAllText(f.Workspace+"/aaa/"+i,"sample");
        File.WriteAllText(f.Workspace+"/z-small.csv","labels");
        var inventory=await restarted.Inventory();
        var moved=inventory.Items.Single(i=>i.Name=="dataset.txt");
        check(f.Mounted&&inventory.CanMove&&moved.Drive==Fixture.Uuid,"A drive used only by a moved workspace item is restored without launching Studio");
        check(inventory.Warnings.Any(w=>w.Contains("aaa"))&&inventory.Items.Any(i=>i.Name=="blob.gguf")&&inventory.Items.Any(i=>i.Name=="z-small.csv"),
            "An oversized dataset does not exhaust the budget for the next item or hide the model library");
        await restarted.Move(new("items","system",[moved.Id],true));
        check(File.ReadAllText(restarted.ItemPath("workspace/dataset.txt"))=="training data","An existing placement remains movable beside an oversized dataset");
    }
    static async Task Items(Action<bool,string> check)
    {
        using var f=new Fixture{Mounted=true};
        var storage=f.Storage;
        var sameDisk=new DataStorage(f.Root+"/mounts/"+Fixture.Uuid+"/state",f.Run,f.Root+"/mounts",f.Root+"/volumes",_=>f.Free);
        check((await sameDisk.Status()).Drives.Length==0,"A writable system filesystem cannot be chosen again under its device UUID");
        var models=f.Root+"/state/models";
        var sha=new string('b',64);
        var asset=new ModelAsset("https://example.test/asset",sha,11,"MIT","owner/model","main");
        ModelFile[] files=[new("model.gguf",asset)];
        var key="model-sets/"+Canonical.Hash(files);
        var blobKey="models/"+sha+".gguf";
        Directory.Move(f.Root+"/state/model-sets/snapshot",storage.ItemPath(key));
        File.Move(models+"/blob.gguf",storage.ItemPath(blobKey));
        File.WriteAllText(models+"/other.gguf","GGUF not moved");
        Directory.CreateDirectory(models+"/Evaluation data");
        File.WriteAllText(models+"/Evaluation data/labels.csv","labels");
        var repo="models/huggingface/hub/models--owner--example";
        var hub=storage.ItemPath(repo);
        Directory.CreateDirectory(hub+"/snapshots/main");
        Directory.CreateDirectory(hub+"/blobs");
        File.WriteAllText(hub+"/blobs/weights","weights");
        File.CreateSymbolicLink(hub+"/snapshots/main/model.safetensors","../../blobs/weights");
        var data=f.Workspace+"/First dataset";
        Directory.CreateDirectory(data);
        File.WriteAllText(data+"/labels.json","training data");
        Directory.CreateSymbolicLink(f.Workspace+"/outside",models);
        var inventory=await storage.Inventory();
        var folder=inventory.Items.Single(i=>i.Name=="Evaluation data");
        check(folder.Kind=="Library folder"&&folder.Bytes==6&&folder.BrowsePath(folder.Paths[0])==folder.Paths[0],"A non-model library folder can be browsed and moved as one item");
        check(inventory.Warnings.Any(w=>w.Contains("outside"))&&inventory.Items.All(i=>!i.Name.Contains("outside")),"Storage discovery blocks symlink escapes");
        var set=inventory.Items.Single(i=>i.Kind=="GGUF set");
        check(set.Keys.SequenceEqual([key,blobKey])&&set.Files==1&&set.Bytes==11,"A GGUF snapshot moves with its hard-linked cache blob and counts it once");
        var hf=inventory.Items.Single(i=>i.Kind=="Hugging Face");
        var dataset=inventory.Items.Single(i=>i.Name=="First dataset");
        var request=new DataStorageRequest("items",Fixture.Uuid,[set.Id,hf.Id,dataset.Id],true);
        await Reject(()=>storage.Estimate(request with{Items=["../../outside"]}),"No source paths are accepted",check);
        await Reject(()=>storage.Estimate(request with{Items=[set.Id,set.Id]}),"Repeated items cannot be double counted",check);
        await Reject(()=>storage.Estimate(request with{RemoveSource=false}),"A move requires confirmation of source removal",check);
        await Reject(()=>storage.Estimate(request with{Destination="system"}),"Items do not copy onto their own drive",check);
        f.Free=10L<<30;
        await Reject(()=>storage.Estimate(request),"The preview reserves working space for the whole selection",check);
        f.Free=80L<<30;
        check((await storage.Estimate(request)).Bytes==31&&f.Copies==0,"Review measures real bytes without copying");
        f.FailCopy=true;
        await Reject(()=>storage.Move(request),"Failure in the last selected item prevents the whole switch",check);
        check(storage.Config().Items.Count==0&&File.Exists(data+"/labels.json")&&File.Exists(storage.ItemPath(blobKey)),"All originals remain active when any copy fails");
        f.FailCopy=false;
        await storage.Move(request);
        var loaded=new DataStorage(f.Root+"/state",f.Run,f.Root+"/mounts",f.Root+"/volumes",_=>f.Free);
        var recipe=new Recipe("fixture","Fixture","mirror.gcr.io/library/alpine:latest",[],0,"","CPU",0,0,"",Files:files);
        await loaded.RequireItems(recipe);
        var target=loaded.ItemPath(key);
        var inode=await Processes.Run("stat",["-c","%i",target+"/model.gguf",loaded.ItemPath(blobKey)]);
        check(inode.ExitCode==0&&inode.Output.Trim().Split('\n').Distinct().Count()==1&&File.ReadAllText(target+"/model.gguf")=="model bytes","After restart, set and blob resolve to the same verified inode on the destination");
        check(!Directory.Exists(data)&&!Directory.Exists(hub)&&!File.Exists(models+"/"+sha+".gguf")&&File.Exists(models+"/other.gguf")&&File.Exists(f.Workspace+"/dataset.txt"),"Successful item cleanup only removes verified sources");
        check(File.ReadAllText(loaded.ItemPath(repo)+"/snapshots/main/model.safetensors")=="weights","A repository retains internal cache links at its new location");
        var args=loaded.ItemArguments(UnslothWorkload.Recipe,"/shared-models/huggingface");
        check(args.Contains(target+":/"+key+":ro,z")&&args.Contains(loaded.ItemPath("workspace/First dataset")+":/workspace/First dataset:rw,z")&&args.Contains(loaded.ItemPath(repo)+":/shared-models/huggingface/hub/models--owner--example:rw,z"),"Unsloth sees moved files under the original logical paths");
        check((await new T3Storage(f.Root+"/state",loaded).Arguments()).Contains(target+":/"+key+":rw,rbind,rslave"),"T3 uses the same relocated model paths");
        check((await loaded.Inventory()).Items.Count(i=>i.Drive==Fixture.Uuid)==3,"Dashboard lists active placements once after restart");
        var job=loaded.LastJob!;
        File.WriteAllText(f.Root+"/state/storage-move.json",JsonSerializer.Serialize(job with{Stage="Cleaning"}));
        check((await loaded.Status()).Job is {Stage:"Interrupted"} interrupted&&interrupted.Message.Contains("Cleanup")&&
            File.Exists(loaded.ItemPath(blobKey)),"Interrupted cleanup preserves the committed destination and reports the remaining work");
        await Reject(()=>loaded.Move(request),"Obsolete item selections fail closed",check);
        f.Present=false;
        await Reject(()=>loaded.RequireItems(recipe),"A missing item drive blocks dependent workloads",check);
        await loaded.RequireItems(recipe with{Files=null,Model=asset with{Sha256=new string('c',64)}});
        f.Present=true;
        var moved=(await loaded.Inventory()).Items.Single(i=>i.Kind=="GGUF set");
        await loaded.Move(new("items","system",[moved.Id],true));
        check(File.ReadAllText(loaded.ItemPath(key)+"/model.gguf")=="model bytes"&&!Directory.Exists(target),"A selected set moves back to system storage without rewriting profiles");
        var library=new ModelLibrary(f.Root+"/state",loaded,f.Root+"/volumes");
        library.Start(false);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        var repository=loaded.ItemPath(repo);
        var snapshot=library.Status().Models.Single(m=>m.Path==repository+"/snapshots/main");
        check(snapshot.DeletePath==repository,"Model discovery follows a moved repository and preserves its deletion boundary");
        var deletion=new ModelDeleteRequest(snapshot.Path,repository,true);
        f.Present=false;
        await Reject(()=>library.Delete(deletion,[]),"Deletion rechecks the selected drive even when a cached model path still exists",check);
        var local=models+"/local.gguf";
        File.WriteAllText(local,"GGUF local");
        library.Start(false);
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        var offline=library.Status();
        check(offline.Warnings.Any(w=>w.Contains(Fixture.Uuid))&&offline.Models.Any(m=>m.Path==local)&&offline.Models.All(m=>m.Path!=snapshot.Path),
            "A disconnected item drive does not hide local models or leave stale snapshots in the library");
        await library.Delete(new(local,local,true),[]);
        check(!File.Exists(local)&&Directory.Exists(repository),"An offline item drive does not block deletion of an unrelated local model");

        var scanning=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ProcessResult> DelayedScan(string exe,string[] args,int seconds)
        {
            var result=await f.Run(exe,args,seconds);
            if(exe=="findmnt"&&scanning.TrySetResult())await release.Task.WaitAsync(timeout.Token);
            return result;
        }
        library=new ModelLibrary(f.Root+"/state",new DataStorage(f.Root+"/state",DelayedScan,f.Root+"/mounts",f.Root+"/volumes"),f.Root+"/volumes");
        library.Start(false);
        await scanning.Task.WaitAsync(timeout.Token);
        f.Present=true;
        library.Invalidate();
        release.SetResult();
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        check(library.Status().Models.Any(m=>m.Path==snapshot.Path),"A storage change during a scan queues a second pass with the new locations");
        await Reject(()=>library.Delete(deletion,[new("studio","Studio",UnslothWorkload.Recipe,[],"studio")]),"A running Studio still protects moved models",check);
        await library.Delete(deletion,[]);
        check(!loaded.Config().Items.ContainsKey(repo)&&!Directory.Exists(repository)&&!Directory.Exists(hub),
            "Deleting a moved repository forgets its binding and empty mount point so a future download can start");
        f.ChangeAfterVerification=true;
        await Reject(()=>loaded.Move(new("items",Fixture.Uuid,[folder.Id],true)),"A destination changed after hashing fails the final manifest check",check);
        check(File.ReadAllText(folder.Paths[0]+"/labels.csv")=="labels"&&loaded.LastJob?.CopyPath!=null,"A failed move leaves the original active and exposes the partial copy for inspection");
        f.ChangeAfterVerification=false;
        await loaded.Move(new("items",Fixture.Uuid,[folder.Id],true));
        var relocated=loaded.ItemPath(folder.Keys[0]);
        await loaded.Move(new("models",Fixture.Uuid));
        check(loaded.ItemPath(folder.Keys[0])==relocated&&File.ReadAllText(relocated+"/labels.csv")=="labels","Changing the library default preserves individual placements");
        await loaded.Move(new("models","system"));
        models=loaded.PathFor("models","models");
        var other=(await loaded.Inventory()).Items.Single(i=>i.Name=="other.gguf");
        File.AppendAllText(models+"/other.gguf","changed");
        await Reject(()=>loaded.Move(new("items",Fixture.Uuid,[other.Id],true)),"Changes since review invalidate an item move",check);
        f.Corrupt=true;
        other=(await loaded.Inventory()).Items.Single(i=>i.Name=="other.gguf");
        await Reject(()=>loaded.Move(new("items",Fixture.Uuid,[other.Id],true)),"A same-size item checksum mismatch leaves the source in place",check);
        check(File.ReadAllText(models+"/other.gguf")=="GGUF not movedchanged","Failed verification never cleans the original");
    }
    static async Task NetworkStorage(Action<bool,string> check)
    {
        using var f=new Fixture();var offline=false;var wrong=false;var readOnlyMount=false;var legacy=false;
        const string id="smb-11111111111111111111111111111111";
        var connection=new SmbConnection(id,"Models","nas.test","models","user","",1000,1000,ReadOnly:false);
        Directory.CreateDirectory(f.Root+"/state/network-shares");
        void Save(SmbConnection c)=>File.WriteAllText(f.Root+"/state/network-shares/settings.json",JsonSerializer.Serialize(new{Server=new SmbServerSettings(),Hosted=Array.Empty<SmbHostedShare>(),Connections=new[]{c}}));
        Save(connection);
        async Task<ProcessResult> Run(string exe,string[] args,int seconds)
        {
            if(exe=="systemd-escape")return new(0,"network.mount");
            if(exe=="systemctl")return new(0,"");
            if(exe=="podman")return new(offline?1:0,"");
            if(exe=="findmnt"&&args.Contains("--mountpoint"))return new(0,JsonSerializer.Serialize(new{filesystems=new[]{new{source=wrong?"//other/share":"//nas.test/models",fstype="cifs",options=legacy?"rw,vers=3":readOnlyMount?"ro,vers=3,mfsymlinks":"rw,vers=3,mfsymlinks"}}}));
            return await f.Run(exe,args,seconds);
        }
        var shares=new NetworkShares(f.Root+"/state",f.Root+"/units",f.Root+"/network",Run);
        Directory.CreateDirectory(shares.MountPath(id));
        var storage=new DataStorage(f.Root+"/state",Run,f.Root+"/mounts",f.Root+"/volumes",_=>100L<<30,shares);
        f.Mounted=true;
        var asset=new ModelAsset("https://example.test/asset",new string('c',64),9,"MIT","owner/model","main");
        ModelFile[] files=[new("weights.gguf",asset)];
        var recipe=new Recipe("local","Local weights","mirror.gcr.io/library/alpine:latest",[],0,"","CPU",0,0,"",Files:files);
        var blobKey="models/"+asset.Sha256+".gguf";
        var setKey="model-sets/"+Canonical.Hash(files);
        Directory.CreateDirectory(storage.ItemPath(setKey));
        File.WriteAllText(storage.ItemPath(blobKey),"GGUF test");
        var link=await Processes.Run("ln",[storage.ItemPath(blobKey),storage.ItemPath(setKey)+"/weights.gguf"]);
        check(link.ExitCode==0,"Local model set shares its blob before the SMB default changes");
        var bundle=(await storage.Inventory()).Items.Single(i=>i.Keys.Contains(setKey));
        await storage.Move(new("items",Fixture.Uuid,[bundle.Id],true));
        await storage.Move(new("models",id));await storage.Require("models");
        var localSet=storage.ItemPath(setKey);
        var localBlob=storage.ItemPath(blobKey);
        check(!storage.NeedsModelLibrary(recipe)&&storage.ModelVolume(localSet,"/models").EndsWith(":ro,z")&&
            storage.ModelVolume(localBlob,"/model.gguf").EndsWith(":ro,z")&&
            storage.ModelVolume(storage.ItemPath("models/blob.gguf"),"/model.gguf").EndsWith(":ro"),
            "SELinux relabeling follows the actual local weight or set while the default uses SMB");
        storage.ItemArguments();
        var stub=storage.PathFor("models","model-sets")+"/"+Canonical.Hash(files);
        var blobStub=storage.PathFor("models","models")+"/"+asset.Sha256+".gguf";
        check(Directory.Exists(stub)&&File.Exists(blobStub),"Nested library bindings create empty mount points on the new default");
        var library=new ModelLibrary(f.Root+"/state",storage,f.Root+"/volumes");
        library.Start(false);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        var member=localSet+"/weights.gguf";
        await library.Delete(new(member,member,true),[]);
        check(!storage.Config().Items.ContainsKey(setKey)&&!Directory.Exists(localSet)&&!Directory.Exists(stub)&&File.Exists(localBlob),
            "Deleting the last weight removes its empty set binding and mount point while preserving the blob");
        await library.Delete(new(localBlob,localBlob,true),[]);
        check(!storage.Config().Items.ContainsKey(blobKey)&&!File.Exists(blobStub),"Deleting a moved blob clears its zero-length mount point");
        check(storage.Config().Locations["models"].ConnectionId==id&&File.ReadAllText(storage.PathFor("models","models")+"/blob.gguf")=="model bytes","A writable SMB connection can hold the verified model library");
        check(storage.StorageConnections().SequenceEqual(new[]{id})&&(await storage.Status()).NetworkShares!.Single().Connection.Id==id,"Selected network storage exposes its persistent connection identity for startup and the picker");
        offline=true;await Reject(()=>storage.Require("models"),"Offline model shares fail closed without using system storage",check);offline=false;
        wrong=true;await Reject(()=>storage.Require("models"),"An unrelated filesystem at the SMB mount is rejected",check);wrong=false;
        legacy=true;await Reject(()=>storage.Require("models"),"Legacy SMB mounts require reconnection before writing any model files",check);legacy=false;
        readOnlyMount=true;await Reject(()=>storage.Require("models"),"A share remounted read-only blocks model startup",check);readOnlyMount=false;
        Save(connection with{ReadOnly=true});await Reject(()=>storage.Require("models"),"Read-only network connections cannot receive model downloads",check);Save(connection);
        await Reject(()=>storage.Move(new("default",id)),"Network model storage does not move Studio accounts onto SMB",check);
        await storage.Move(new("models","system"));await storage.Require("models");
        check(storage.StorageConnections().Length==0&&File.Exists(storage.PathFor("models","models")+"/blob.gguf"),"Models can move back from SMB while retaining the original share copy");
    }
    static async Task Reject(Func<Task> action,string name,Action<bool,string> check)
    {var failed=false;try{await action();}catch(InvalidOperationException){failed=true;}check(failed,name);}
    sealed class Fixture:IDisposable
    {
        public const string Uuid="a111-b222";
        public string Root=Path.GetFullPath(".build/evidence/storage/"+Guid.NewGuid().ToString("N"));
        public DataStorage Storage;public bool Present=true,Mounted,WrongIdentity,ReadOnly,FailCopy,Corrupt,WrongVolume;public int Copies;public long Free=100L<<30;public long? Measured;
        public TaskCompletionSource? Block,Reached;
        public bool ChangeAfterVerification;
        public string Workspace=>Root+"/volumes/"+UnslothWorkload.Mounts[0].Volume+"/_data";
        public Fixture()
        {
            Directory.CreateDirectory(Root+"/state/models");Directory.CreateDirectory(Root+"/state/model-sets/snapshot");Directory.CreateDirectory(Root+"/mounts");
            File.WriteAllText(Root+"/state/models/blob.gguf","model bytes");
            var link=Processes.Run("ln",[Root+"/state/models/blob.gguf",Root+"/state/model-sets/snapshot/model.gguf"]).GetAwaiter().GetResult();if(link.ExitCode!=0)throw new Exception(link.Output);
            foreach(var mount in UnslothWorkload.Mounts)Directory.CreateDirectory(Root+"/volumes/"+mount.Volume+"/_data");
            File.WriteAllText(Workspace+"/dataset.txt","training data");File.CreateSymbolicLink(Workspace+"/model-link","dataset.txt");
            File.WriteAllText(Root+"/volumes/"+UnslothWorkload.Mounts[1].Volume+"/_data/settings.json","studio settings");
            Storage=new(Root+"/state",Run,Root+"/mounts",Root+"/volumes",_=>Free);
        }
        public async Task<ProcessResult> Run(string exe,string[] args,int seconds)
        {
            if(exe=="findmnt")return new(0,JsonSerializer.Serialize(new{filesystems=Present&&Mounted?new[]{new Dictionary<string,object>{{"source","/dev/fake"},{"target",Root+"/mounts/"+Uuid},{"fstype","ext4"},{"size",200L<<30},{"used",10L<<30},{"avail",Free},{"options",ReadOnly?"ro":"rw"},{"maj:min","9:1"}}}:[]}));
            if(exe=="lsblk")return new(0,JsonSerializer.Serialize(new{blockdevices=new[]{new Dictionary<string,object>{{"path","/dev/fake"},{"uuid",WrongIdentity?"c333-d444":Uuid},{"rota",false},{"disc-max",1000},{"maj:min","9:1"}}}}));
            if(exe=="mount"){if(!Present)return new(1,"Drive missing");Mounted=true;return new(0,"");}
            if(exe=="podman"&&args[1]=="inspect")return new(0,JsonSerializer.Serialize(new[]{new{Labels=new Dictionary<string,string>{{"io.xur.volume",args[^1]}},Mountpoint=WrongVolume?Root+"/elsewhere":Root+"/volumes/"+args[^1]+"/_data"}}));
            if(exe=="podman")return new(0,"");
            if(exe=="du"&&Measured is {} bytes)return new(0,bytes+"\t"+args[^1]);
            if(exe=="sync"&&ChangeAfterVerification&&args[^1].StartsWith(Root+"/mounts/"))
                File.WriteAllText(Directory.EnumerateFiles(args[^1],"labels.csv",SearchOption.AllDirectories).Single(),"edited");
            if(exe=="cp")
            {
                Copies++;if(Block!=null){Reached!.TrySetResult();await Block.Task;}
                if(FailCopy&&args.Any(a=>a.Contains("volumes")))return new(1,"Injected copy failure");
                var result=await Processes.Run(exe,args,seconds);
                if(Corrupt&&File.Exists(args[^1]+"/other.gguf"))File.WriteAllText(args[^1]+"/other.gguf","GGUF not movedCHANGED");
                else if(Corrupt)File.WriteAllText(args[^1]+"/models/blob.gguf","model wrong");
                return result;
            }
            return await Processes.Run(exe,args,seconds);
        }
        public void Dispose(){if(Directory.Exists(Root))Directory.Delete(Root,true);}
    }
}
