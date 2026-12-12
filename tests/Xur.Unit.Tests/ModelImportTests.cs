using System.Security.Cryptography;
using System.Text.Json;
using Xur.Agent;
using Xur.Domain;

static class ModelImportTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var state=Directory.CreateDirectory(root+"/import-state").FullName;
        var libraryPath=Directory.CreateDirectory(state+"/data/custom/models").FullName;
        Directory.CreateDirectory(state+"/data/custom/model-sets");
        var config=new DataStorageConfig("test",null,[],new(){["models"]=new(null,state+"/data/custom")});
        var configPath=state+"/storage-locations.json";
        File.WriteAllText(configPath,JsonSerializer.Serialize(config));
        var connection="smb-"+new string('a',32);
        var shares=new NetworkShares(state,mountRoot:root+"/incoming");
        var source=Directory.CreateDirectory(shares.MountPath(connection)).FullName;
        var single=source+"/sample.gguf";
        var mixed=Directory.CreateDirectory(source+"/checkpoint").FullName;
        var weights=mixed+"/part.safetensors";
        var extra=mixed+"/config.json";
        var side=mixed+"/readme.md";
        var other=mixed+"/different.gguf";
        foreach(var f in new[]{single,weights,extra,side,other})File.WriteAllText(f,"GGUF"+Path.GetFileName(f));
        var name=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(single)))+".gguf";
        var repository=source+"/models--test--one";
        var blob=Directory.CreateDirectory(repository+"/blobs").FullName+"/weights";
        File.WriteAllText(blob,"content");
        var first=Directory.CreateDirectory(repository+"/snapshots/a").FullName;
        var second=Directory.CreateDirectory(repository+"/snapshots/b").FullName;
        foreach(var rev in new[]{first,second})File.CreateSymbolicLink(rev+"/model.safetensors","../../blobs/weights");
        File.WriteAllText(repository+"/root.safetensors","root");
        File.WriteAllText(repository+"/blobs/gguf","GGUFtest");
        var cachedGguf=first+"/model.gguf";
        File.CreateSymbolicLink(cachedGguf,"../../blobs/gguf");
        var scanned=new Dictionary<string,ModelFolder>();var count=0;
        ModelLibrary.Scan(source,"Attached storage",scanned,[],[],ref count,DateTime.UtcNow.AddSeconds(5));
        var inventory=state+"/model-library.json";
        File.WriteAllText(inventory,JsonSerializer.Serialize(new ModelScanStatus(null,false,scanned.Values.ToArray(),[],[])));
        long free=1L<<40;
        Action? checkingSpace=null;
        var storage=new DataStorage(state,available:_=>{checkingSpace?.Invoke();return free;},networkShares:shares);
        Directory.CreateDirectory(state+"/model-avatars");
        File.Copy("src/Xur.Control/wwwroot/icons/xur-icon-32.png",state+"/model-avatars/test.avatar");
        var lib=new ModelLibrary(state,storage,root+"/empty-volumes",new ModelAvatarCache(state));lib.Load();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while(lib.Status() is {Scanning:true} or {AvatarsPending:true})await Task.Delay(10,timeout.Token);
        ModelImportRequest Approve(ModelImportReview plan)=>new(plan.Path,plan.Destination,plan.Digest,true);
        async Task Reject(Func<Task> operation,string reason)
        {
            var rejected=false;
            try{await operation();}catch(InvalidOperationException){rejected=true;}
            check(rejected,reason);
        }
        await Reject(()=>lib.ReviewImport(side),"Unlisted files cannot enter the model library");
        free=0;
        await Reject(()=>lib.ReviewImport(single),"Insufficient space blocks a model move");
        free=1L<<40;
        var gguf=await lib.ReviewImport(single);
        Workload[] connected=[new("reader","Reader",new("reader","Reader","",[],0,"","CPU",0,0,"",Kind:"Container"),[],"reader",
            NetworkShares:[new(connection)])];
        await Reject(()=>lib.ReviewImport(single,connected),"Preview blocks a model on a share mounted by an active workload");
        await Reject(()=>Task.FromResult(lib.ReviewDeletion(new(single,single),connected)),"Deletion preview protects the same share");
        var deletion=lib.ReviewDeletion(new(single,single));
        await Reject(()=>lib.Delete(new(single,single,true,deletion.Digest),connected),"Confirmation rechecks newly assigned shares");
        await lib.Import(Approve(gguf),connected);
        check(lib.Status().Import?.Error==true&&File.Exists(single),"A share assignment after preview prevents moving a model");
        check(gguf.Destination==libraryPath+"/"+name&&gguf.Entries.Single().Destination==gguf.Destination&&
            !File.Exists(gguf.Destination)&&File.Exists(single),"Preview targets the configured library using the runtime GGUF checksum without moving any files");
        await Reject(()=>lib.Import(Approve(gguf) with{Confirm=false},[]),"Import requires confirmation");
        await Reject(()=>lib.Import(Approve(gguf) with{ReviewDigest=null},[]),"Import requires a review");
        await lib.Import(Approve(gguf) with{Destination=source+"/elsewhere"},[]);
        check(lib.Status().Import?.Error==true&&File.Exists(single)&&!File.Exists(source+"/elsewhere"),"Browser cannot redirect a move");
        await lib.Import(Approve(gguf) with{ReviewDigest=lib.ReviewDeletion(new(single,single)).Digest},[]);
        check(lib.Status().Import?.Error==true&&File.Exists(single),"Deletion approval cannot authorize an import");
        var binding="models/"+name;
        config.Items[binding]=new(null,state+"/data/another/"+name);
        File.WriteAllText(configPath,JsonSerializer.Serialize(config));
        await Reject(()=>lib.ReviewImport(single),"A relocated asset reserves its key even when the default library path is empty");
        config.Items.Clear();
        File.WriteAllText(configPath,JsonSerializer.Serialize(config));
        File.CreateSymbolicLink(gguf.Destination,"missing.gguf");
        await Reject(()=>lib.ReviewImport(single),"A broken destination link cannot be overwritten");
        File.Delete(gguf.Destination);
        File.WriteAllText(gguf.Destination,"keep");
        await lib.Import(Approve(gguf),[]);
        check(File.Exists(single)&&File.ReadAllText(gguf.Destination)=="keep"&&lib.Status().Import?.Error==true,"A late destination conflict never overwrites data");
        File.Delete(gguf.Destination);
        await lib.Import(Approve(gguf),[new("studio","Studio",UnslothWorkload.Recipe,[],"studio")]);
        check(lib.Status().Import?.Error==true&&File.Exists(single),"Workload ownership blocks an import");
        var runtime=new WorkloadRuntime(state+"/runtime",new RecipeCatalog("catalog"),dataStorage:storage);
        var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new ManualResetEventSlim();
        checkingSpace=()=>{blocked.TrySetResult();resume.Wait(timeout.Token);};
        try
        {
            await runtime.ImportModel(lib,Approve(gguf));
            await blocked.Task.WaitAsync(timeout.Token);
            lib.Start(false);
            check(runtime.StorageMoveBusy&&lib.Status() is {Scanning:false,Import.Busy:true},"A background import excludes concurrent scans");
            await Reject(()=>runtime.DeleteModel(lib,new(single,single,true)),"Runtime excludes concurrent deletion during import");
            await Reject(()=>lib.ReviewImport(single),"An active import cannot be reviewed a second time");
        }
        finally{checkingSpace=null;resume.Set();}
        while(runtime.StorageMoveBusy)await Task.Delay(10,timeout.Token);
        check(lib.Status().Import is {Busy:false,Error:false}&&!File.Exists(single)&&File.ReadAllText(gguf.Destination)=="GGUFsample.gguf"&&
            lib.Status().Models.Single(m=>m.Path==gguf.Destination) is {External:false},"Runtime verifies and moves a GGUF into the managed cache");
        await Reject(()=>lib.ReviewImport(gguf.Destination),"Already managed files cannot be imported again");
        File.Move(extra,extra+".old");
        File.CreateSymbolicLink(extra,"config.json.old");
        await Reject(()=>lib.ReviewImport(mixed),"Linked companions cannot be moved as regular files");
        check(lib.ReviewDeletion(new(mixed,mixed)).Entries.Single().Path==weights,"A linked companion stays outside a weights-only deletion");
        File.Delete(extra);
        File.Move(extra+".old",extra);
        var tensors=await lib.ReviewImport(mixed);
        check(tensors.Entries.Select(e=>e.Path).ToHashSet().SetEquals([weights,extra])&&
            tensors.Entries.All(e=>e.Destination==tensors.Destination+"/"+Path.GetFileName(e.Path)),"Checkpoint move identifies the weights and their configuration without unrelated files");
        File.WriteAllText(extra,"edited");
        await lib.Import(Approve(tensors),[]);
        check(lib.Status().Import?.Error==true&&File.Exists(weights)&&!Directory.Exists(tensors.Destination),"A changed companion invalidates a move before any cleanup");
        await lib.Import(Approve(await lib.ReviewImport(mixed)),[]);
        check(lib.Status().Import?.Error==false&&File.Exists(tensors.Destination+"/part.safetensors")&&File.ReadAllText(tensors.Destination+"/config.json")=="edited"&&
            File.Exists(other)&&File.Exists(side)&&!File.Exists(weights)&&!File.Exists(extra),"Only reviewed checkpoint files move and unrelated files remain");
        var ancillary=second+"/config.json";
        File.CreateSymbolicLink(ancillary,"../../blobs/missing");
        await Reject(()=>lib.ReviewImport(first),"An unselected revision cannot bring a dangling link into the managed cache");
        File.Delete(ancillary);
        File.CreateSymbolicLink(ancillary,"../../../models--test--one/blobs/weights");
        await Reject(()=>lib.ReviewImport(first),"Cache links cannot route through the parent outside the reviewed repository");
        File.Delete(ancillary);
        Directory.CreateSymbolicLink(second+"/jump","../../blobs");
        File.CreateSymbolicLink(ancillary,"jump/../../other");
        await Reject(()=>lib.ReviewImport(first),"Chained links with a directory detour cannot escape a cache during import");
        await Reject(()=>Task.FromResult(lib.ReviewDeletion(new(first,repository))),"Deletion review also rejects chained directory links");
        File.Delete(ancillary);
        File.Delete(second+"/jump");
        var cache=await lib.ReviewImport(first);
        check(cache.Destination==libraryPath+"/huggingface/hub/models--test--one"&&cache.Entries.All(e=>e.Destination==cache.Destination+e.Path[repository.Length..]),
            "The cache preview maps every entry to the shared managed repository");
        checkingSpace=()=>File.WriteAllText(repository+"/unexpected","keep");
        await lib.Import(Approve(cache),[]);
        checkingSpace=null;
        check(lib.Status().Import?.Error==true&&File.Exists(repository+"/unexpected")&&File.Exists(blob)&&
            !Directory.Exists(cache.Destination)&&!Directory.EnumerateDirectories(libraryPath,".xur-import-*").Any(),
            "Source changes during import discard the private staging copy before publication");
        File.Delete(repository+"/unexpected");
        var linked=await lib.ReviewImport(cachedGguf);
        check(linked.Destination==cache.Destination&&linked.Source==repository,"A cached GGUF moves as a full repository");
        await lib.Import(Approve(linked),[]);
        var saved=JsonSerializer.Deserialize<ModelScanStatus>(File.ReadAllText(inventory))!;
        check(lib.Status().Models.Count(m=>m.Path.StartsWith(cache.Destination+"/")&&m.AvatarPublisher=="test")==3,
            "The cached publisher follows all imported revisions without another scan");
        check(saved.Models.Any(m=>m.Path==cache.Destination)&&saved.Models.All(m=>m.Path!=repository)&&
            new FileInfo(cache.Destination+"/snapshots/a/model.gguf").LinkTarget=="../../blobs/gguf",
            "An entry at the cache root moves with the linked GGUF and every revision");
        check(lib.Status().Import?.Error==false&&!Directory.Exists(repository)&&File.ReadAllText(cache.Destination+"/snapshots/b/model.safetensors")=="content"&&
            new FileInfo(cache.Destination+"/snapshots/a/model.safetensors").LinkTarget=="../../blobs/weights"&&
            saved.Models.Count(m=>m.Path.StartsWith(cache.Destination+"/"))==3&&saved.Models.Any(m=>m.Path==other)&&
            !Directory.EnumerateDirectories(libraryPath,".xur-import-*").Any(),"A verified cache import preserves internal links, updates all revisions and leaves no staging folders");
        var restarted=new ModelLibrary(state,storage,root+"/empty-volumes");restarted.Load();
        while(restarted.Status().Scanning)await Task.Delay(10,timeout.Token);
        check(restarted.Status().Models.Single(m=>m.Path==gguf.Destination) is {Name:"sample.gguf",External:false}&&
            restarted.Status().Models.Single(m=>m.Path==cache.Destination+"/snapshots/a").DeletePath==cache.Destination,
            "Managed GGUF display name and repository boundaries survive a library restart");
        var relocated=Directory.CreateDirectory(state+"/data/moved").FullName+"/"+name;
        File.Move(gguf.Destination,relocated);
        config.Items[binding]=new(null,relocated,IsDirectory:false);
        File.WriteAllText(configPath,JsonSerializer.Serialize(config));
        restarted.Start(false);
        while(restarted.Status().Scanning)await Task.Delay(10,timeout.Token);
        check(restarted.Status().Models.Single(m=>m.Path==relocated) is {Name:"sample.gguf",External:false},
            "An imported GGUF keeps its display name when its managed storage placement changes");
        await Recovery(root,check);
    }

    static async Task Recovery(string root,Action<bool,string> check)
    {
        var state=Directory.CreateDirectory(root+"/recovery-state").FullName;
        var source=Directory.CreateDirectory(root+"/recovery-source").FullName;
        var single=source+"/original.gguf";
        var weight=source+"/model.safetensors";
        var extra=source+"/tokenizer.json";
        foreach(var path in new[]{single,weight,extra})File.WriteAllText(path,"GGUFtest");
        var scanned=new Dictionary<string,ModelFolder>();var count=0;
        ModelLibrary.Scan(source,"Attached storage",scanned,[],[],ref count,DateTime.UtcNow.AddSeconds(5));
        var inventory=state+"/model-library.json";
        File.WriteAllText(inventory,JsonSerializer.Serialize(new ModelScanStatus(null,false,scanned.Values.ToArray(),[],[])));
        var storage=new DataStorage(state,execute:(exe,args,seconds)=>exe=="sync"?
            Task.FromResult(new ProcessResult(1,"flush failed")):Processes.Run(exe,args,seconds));
        var library=new ModelLibrary(state,storage,root+"/empty-volumes");library.Load();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        var plan=await library.ReviewImport(single);
        check(!Directory.Exists(state+"/models"),"The first preview works before the default library is created");
        await library.Import(new(single,plan.Destination,plan.Digest,true),[]);
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        check(library.Status().Import is {Error:true} error&&error.Message.Contains("flush")&&File.Exists(single)&&
            library.Status().Models.Single(m=>m.Path==plan.Destination).Name=="original.gguf",
            "A failed flush keeps the original and the display name of the published copy after rescanning");

        var budget=10;
        var originals=new[]{DataStorage.ReadTree(source,weight,"external",ref budget),DataStorage.ReadTree(source,extra,"external",ref budget)};
        File.WriteAllText(extra,"changed since review");
        bool interrupted=false;
        try{library.RemoveOriginals(scanned[source],source,originals);}
        catch(InvalidOperationException e){interrupted=e.Message.Contains("1 of 2 reviewed paths");}
        var saved=JsonSerializer.Deserialize<ModelScanStatus>(File.ReadAllText(inventory))!;
        check(interrupted&&!File.Exists(weight)&&File.Exists(extra)&&saved.Models.All(m=>m.Path!=source)&&saved.Models.Any(m=>m.Path==single),
            "Interrupted original removal reports outstanding paths and clears the empty external checkpoint without losing siblings");
    }
}
