using System.Text.Json;
using Xur.Agent;
using Xur.Domain;

static class ModelDeletionTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(".build/evidence/model-deletion-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var state=Path.Combine(root,"state");var models=Path.Combine(state,"models");var volumes=Path.Combine(root,"volumes");
            var hash=new string('a',64);var gguf=Path.Combine(models,hash+".gguf");
            void Write(string path,string text="GGUFfixture"){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,text);}
            Write(gguf);var other=Path.Combine(models,"other.gguf");Write(other);
            var privateFile=Path.Combine(state,"private.gguf");Write(privateFile);
            var traversal=Path.Combine(models,"..","private.gguf");
            var outside=Path.Combine(root,"external","external.gguf");Write(outside);
            var link=Path.Combine(models,"linked.gguf");File.CreateSymbolicLink(link,outside);
            var linkedDirectory=Path.Combine(models,"linked-directory");Directory.CreateSymbolicLink(linkedDirectory,Path.GetDirectoryName(outside)!);
            var repository=Path.Combine(volumes,"xur-cache-test","_data","huggingface","hub","models--owner--fixture");
            var blob=Path.Combine(repository,"blobs","weights");Write(blob,"weights");
            var first=Path.Combine(repository,"snapshots","revision-1");var second=Path.Combine(repository,"snapshots","revision-2");
            Directory.CreateDirectory(first);Directory.CreateDirectory(second);
            File.CreateSymbolicLink(Path.Combine(first,"model.safetensors"),"../../blobs/weights");
            File.CreateSymbolicLink(Path.Combine(second,"model.safetensors"),"../../blobs/weights");
            // Recursive deletion must unlink a child link, never its outside target.
            Directory.CreateSymbolicLink(Path.Combine(repository,"outside-link"),Path.GetDirectoryName(outside)!);
            var sharedRepo=Path.Combine(models,"huggingface","hub","models--shared--fixture");
            var sharedSnapshot=Path.Combine(sharedRepo,"snapshots","rev");
            Write(Path.Combine(sharedSnapshot,"model.safetensors"));
            Write(Path.Combine(models,"root.safetensors"));
            var prior=new ModelScanStatus(null,false,[new("External",outside,"GGUF",11,1,"Attached storage"),new("Traversal",traversal,"GGUF",11,1,"Xur model storage")],[],[]);
            File.WriteAllText(Path.Combine(state,"model-library.json"),JsonSerializer.Serialize(prior));
            var library=new ModelLibrary(state,volumes:volumes);library.Load();
            var deadline=DateTime.UtcNow.AddSeconds(10);
            while(library.Status().Scanning&&DateTime.UtcNow<deadline)await Task.Delay(10);
            check(!library.Status().Scanning,"Model inventory finishes before deletion tests");
            ModelFolder Entry(string path)=>library.Status().Models.Single(m=>m.Path==path);
            check(Entry(models) is {External:false,DeletePath:null},"A loose tensor at the shared library root cannot make the whole root movable or deletable");
            ModelDeleteRequest Request(string path)=>new(path,Entry(path).DeletePath??path,true);
            async Task Reject(ModelDeleteRequest request,Workload[]? workloads=null)
            {
                var rejected=false;try{await library.Delete(request,workloads??[]);}catch(InvalidOperationException){rejected=true;}
                check(rejected,"Model deletion rejects unsafe, unconfirmed, stale or in-use request: "+request.Path);
            }
            check(Entry(gguf).DeletePath==gguf,"Managed GGUF inventory exposes its deletion path");
            check(Entry(sharedSnapshot).DeletePath==sharedRepo,"Shared model storage deletes the confirmed repository and its blobs together");
            check(Entry(first).DeletePath==repository&&Entry(second).DeletePath==repository,"All HF snapshots identify the entire repository including blobs for deletion");
            check(Entry(outside) is {External:true}&&Entry(outside).DeletePath==outside&&Entry(traversal).DeletePath==null&&Entry(link).DeletePath==null,
                "External models require review while traversal paths and symbolic links remain blocked");
            await Reject(Request(outside));await Reject(Request(traversal));await Reject(Request(link));
            await Reject(new(Path.Combine(linkedDirectory,"external.gguf"),linkedDirectory,true));
            await Reject(Request(gguf) with{Confirm=false});await Reject(Request(gguf) with{DeletePath=models});
            await Reject(new(privateFile,privateFile,true));
            var recipe=new Recipe("fixture","Fixture","mirror.gcr.io/library/alpine:latest",[],0,"","CPU",0,0,"Fixture",new("https://example.test/fixture",hash,11,"MIT","fixture","revision"));
            var workload=new Workload("test","Using model",recipe,[],"fixture");
            await Reject(Request(gguf),[workload]);await Reject(Request(first),[workload]);
            await Reject(Request(gguf),[workload with{Recipe=UnslothWorkload.Recipe}]);
            var t3=workload with{Id="t3-service",Name="T3 Code",Recipe=T3CodeTests.Recipe()};
            await Reject(Request(gguf),[t3,workload]);
            // Recipes may mount a model set made from the same cached assets.
            ModelFile[] files=[new("fixture.gguf",recipe.Model!)];
            var set=Path.Combine(state,"model-sets",Canonical.Hash(files));
            var setFile=Path.Combine(set,"fixture.gguf");Directory.CreateDirectory(set);
            var hardlink=await Processes.Run("ln",[gguf,setFile],5);
            check(hardlink.ExitCode==0,"Model-set fixture shares the cached weights through a hard link");
            library.Start(false);
            deadline=DateTime.UtcNow.AddSeconds(10);while(library.Status().Scanning&&DateTime.UtcNow<deadline)await Task.Delay(10);
            await Reject(Request(setFile),[workload with{Recipe=recipe with{Model=null,Files=files}}]);
            var runtimeDirectory=Path.Combine(state,"runtime");Directory.CreateDirectory(runtimeDirectory);
            File.WriteAllText(Path.Combine(runtimeDirectory,"test.json"),JsonSerializer.Serialize(workload));
            File.WriteAllText(Path.Combine(runtimeDirectory,"t3-service.json"),JsonSerializer.Serialize(t3));
            var runtime=new WorkloadRuntime(runtimeDirectory,new RecipeCatalog("catalog"),dataStorage:new DataStorage(state));
            var rejected=false;try{await runtime.DeleteModel(library,Request(gguf));}catch(InvalidOperationException){rejected=true;}
            check(rejected&&File.Exists(gguf),"Runtime deletion checks saved workload ownership before touching weights");
            File.Delete(Path.Combine(runtimeDirectory,"test.json"));
            await runtime.DeleteModel(library,Request(gguf));
            check(runtime.SavedWorkloads().Single().Id==t3.Id,"Running T3 Code does not block deleting an unused GGUF or require stopping its service");
            check(!File.Exists(gguf)&&File.Exists(other)&&File.ReadAllText(setFile)=="GGUFfixture"&&library.Status().Models.All(m=>m.Path!=gguf),"Deleting GGUF removes only the selected file, preserves hard-linked copies and updates inventory immediately");
            await library.Delete(Request(setFile),[t3]);
            check(!File.Exists(setFile),"A remaining model-set location can be deleted independently");
            await Reject(new(gguf,gguf,true));
            await library.Delete(Request(first),[t3]);
            check(!Directory.Exists(repository)&&File.Exists(outside)&&library.Status().Models.All(m=>!m.Path.StartsWith(repository)),"HF deletion frees blobs and all revisions without following nested directory links");
            var saved=JsonSerializer.Deserialize<ModelScanStatus>(File.ReadAllText(Path.Combine(state,"model-library.json")))!;
            check(saved.Models.All(m=>m.Path!=gguf&&!m.Path.StartsWith(repository)),"Deleted model locations are removed from the persisted inventory");
            // Replace a previously inventoried folder after scanning.
            var moved=Path.Combine(root,"retained-models");Directory.Move(models,moved);Directory.CreateSymbolicLink(models,Path.GetDirectoryName(outside)!);
            await Reject(new(other,other,true));
            check(File.Exists(outside)&&File.Exists(privateFile),"Rejected deletions preserve private and external files");
            await External(root,check);
            await ModelImportTests.Run(root,check);
            await ModelStorageEndpointTests.Run(root,check);
        }
        finally{Directory.Delete(root,true);}
    }

    static async Task External(string root,Action<bool,string> check)
    {
        var state=Directory.CreateDirectory(root+"/external-state").FullName;
        var folder=Directory.CreateDirectory(root+"/attached/weights & notes").FullName;
        var single=folder+"/one.gguf";
        var nested=Directory.CreateDirectory(folder+"/nested").FullName+"/other.gguf";
        var tensor=folder+"/part.safetensors";
        var torch=folder+"/pytorch_model-1.bin";
        var notes=folder+"/keep.txt";
        foreach(var file in new[]{single,nested,tensor,torch,notes})File.WriteAllText(file,"GGUFtest");
        var repo=root+"/attached/hub/models--owner--model";
        var blob=Directory.CreateDirectory(repo+"/blobs").FullName+"/weights";
        File.WriteAllText(blob,"weights");
        var first=repo+"/snapshots/first";
        var second=repo+"/snapshots/second";
        foreach(var path in new[]{first,second})
        {
            Directory.CreateDirectory(path);
            File.CreateSymbolicLink(path+"/model.safetensors","../../blobs/weights");
        }
        var quantized=first+"/model.gguf";
        File.WriteAllText(repo+"/blobs/gguf","GGUFtest");
        File.CreateSymbolicLink(quantized,"../../blobs/gguf");
        var cacheFile=repo+"/local notes";
        File.WriteAllText(cacheFile,"local");
        var scanned=new Dictionary<string,ModelFolder>();var count=0;
        ModelLibrary.Scan(root+"/attached","Attached storage",scanned,[],[],ref count,DateTime.UtcNow.AddSeconds(10));
        var inventory=state+"/model-library.json";
        File.WriteAllText(inventory,JsonSerializer.Serialize(new ModelScanStatus(null,false,scanned.Values.ToArray(),[],[])));
        var library=new ModelLibrary(state,new DataStorage(state),root+"/empty-volumes");
        library.Load();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        ModelDeleteRequest Request(string path)=>new(path,library.Status().Models.Single(m=>m.Path==path).DeletePath!);
        ModelDeleteRequest Confirm(ModelDeleteReview review)=>new(review.Path,review.DeletePath,true,review.Digest);
        async Task Reject(ModelDeleteRequest request,Workload[]? workloads=null)
        {
            var rejected=false;
            try{await library.Delete(request,workloads??[]);}
            catch(InvalidOperationException){rejected=true;}
            check(rejected,"Reject invalid or stale external deletion of "+request.Path);
        }
        void RejectReview(ModelDeleteRequest request)
        {
            var rejected=false;
            try{library.ReviewDeletion(request);}
            catch(InvalidOperationException){rejected=true;}
            check(rejected,"Reject invalid or unsafe external review of "+request.Path);
        }
        RejectReview(new(notes,notes));
        RejectReview(new(single,folder));
        var gguf=library.ReviewDeletion(Request(single));
        check(gguf.Entries.SequenceEqual([new ModelStorageEntry(single,"file",8)])&&File.Exists(single),"Review lists the sole GGUF with its size and changes nothing");
        await Reject(Request(single) with{Confirm=true});
        await Reject(Confirm(gguf) with{Confirm=false});
        await Reject(Confirm(gguf) with{DeletePath=notes});
        await Reject(Confirm(gguf),[new("studio","Studio",UnslothWorkload.Recipe,[],"studio")]);
        File.Move(single,single+".old");
        File.WriteAllText(single,"GGUFtest");
        await Reject(Confirm(gguf));
        check(File.Exists(single)&&File.Exists(single+".old"),"Same-name and same-size replacement invalidates an external review");
        File.WriteAllText(single,"not GGUF");
        RejectReview(Request(single));
        File.WriteAllText(single,"GGUFtest");
        var mixed=library.ReviewDeletion(Request(folder));
        check(mixed.Entries.Select(e=>e.Path).SequenceEqual([tensor,torch]),"A mixed directory review includes only immediate tensor weights");
        await Reject(Confirm(mixed) with{ReviewDigest=gguf.Digest});
        var added=folder+"/new.safetensors";
        File.WriteAllText(added,"extra");
        await Reject(Confirm(mixed));
        File.Delete(added);
        File.Move(tensor,tensor+".old");
        File.CreateSymbolicLink(tensor,notes);
        await Reject(Confirm(mixed));
        RejectReview(Request(folder));
        File.Delete(tensor);
        File.Move(tensor+".old",tensor);
        check(File.Exists(torch)&&File.Exists(notes),"A changed group or replaced link invalidates the entire review before deletion");
        await library.Delete(Confirm(library.ReviewDeletion(Request(folder))),[]);
        var saved=JsonSerializer.Deserialize<ModelScanStatus>(File.ReadAllText(inventory))!;
        check(!File.Exists(tensor)&&!File.Exists(torch)&&File.Exists(notes)&&File.Exists(single)&&File.Exists(nested)&&
            saved.Models.All(m=>m.Path!=folder)&&saved.Models.Any(m=>m.Path==nested)&&saved.Models.Any(m=>m.Path==single),
            "Deleting external weights preserves siblings, nested models and their persisted inventory");
        await library.Delete(Confirm(library.ReviewDeletion(Request(single))),[]);
        check(!File.Exists(single)&&File.Exists(single+".old")&&File.Exists(nested),"External GGUF deletion affects only the reviewed location");
        var review=library.ReviewDeletion(Request(first));
        check(review.DeletePath==repo&&review.Entries.Select(e=>e.Path).ToHashSet().SetEquals(Directory.EnumerateFileSystemEntries(repo,"*",SearchOption.AllDirectories).Append(repo))&&
            review.Entries.Count(e=>e.Kind=="link")==3&&review.Entries.Any(e=>e.Path==cacheFile&&e.Bytes==5),
            "External cache review lists every revision, link, blob, directory and extra file");
        var linked=library.ReviewDeletion(Request(quantized));
        check(linked.DeletePath==repo&&linked.Entries.SequenceEqual(review.Entries)&&linked.Digest!=review.Digest,
            "A cached GGUF link reviews the entire repository and binds confirmation to the selected entry");
        await Reject(Confirm(review) with{Path=second});
        File.Move(blob,blob+".old");
        RejectReview(Request(first));
        File.Move(blob+".old",blob);
        review=library.ReviewDeletion(Request(first));
        File.WriteAllText(repo+"/new-file","new");
        await Reject(Confirm(review));
        File.CreateSymbolicLink(repo+"/unsafe",notes);
        RejectReview(Request(first));
        File.Delete(repo+"/unsafe");
        check(File.Exists(blob)&&File.Exists(cacheFile)&&File.Exists(notes),"A changed cache or escaping link leaves originals in place");
        await library.Delete(Confirm(library.ReviewDeletion(Request(first))),[]);
        check(!Directory.Exists(repo)&&File.Exists(notes)&&library.Status().Models.Single().Path==nested,
            "Reviewed external cache removal clears all its snapshots and preserves unrelated models");
    }
}
