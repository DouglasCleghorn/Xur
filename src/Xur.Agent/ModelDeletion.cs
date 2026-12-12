using System.Text.Json;
using Xur.Domain;
namespace Xur.Agent;

public sealed partial class ModelLibrary
{
    static bool Within(string path,string root)=>path.StartsWith(root.TrimEnd('/')+"/",StringComparison.Ordinal);
    static bool Overlaps(string a,string b)=>a==b||Within(a,b)||Within(b,a);
    string ModelsRoot=>storage?.PathFor("models","models")??Path.Combine(directory,"models");
    string SetsRoot=>storage?.PathFor("models","model-sets")??Path.Combine(directory,"model-sets");
    const string MountRequired="Mount this drive with write access and scan storage again.";
    (string Path,bool External) DeleteTarget(ModelFolder model)
    {
        var path=model.Path;
        if(path.StartsWith("/dev/",StringComparison.Ordinal))throw new InvalidOperationException(MountRequired);
        if(!Path.IsPathFullyQualified(path)||path=="/"||Path.GetFullPath(path)!=path||Path.GetFileName(path).Length==0)
            throw new InvalidOperationException("Invalid model location. Scan storage again.");
        string target=path;
        bool external=false;
        var hub=Path.Combine(ModelsRoot,"huggingface","hub");
        if(path==ModelsRoot||path==SetsRoot||path==hub||path==Path.GetDirectoryName(hub))
            throw new InvalidOperationException("Shared storage roots cannot be moved or deleted as a model.");
        var moved=storage?.Bindings().FirstOrDefault(p=>p.Value.Path==path||Within(path,p.Value.Path));
        if(moved is {Key:not null} placement)
        {
            if(placement.Key.StartsWith(StorageItem.HubPrefix,StringComparison.Ordinal))target=placement.Value.Path;
        }
        else if(Within(path,hub))
        {
            var repo=Path.GetRelativePath(hub,path).Split('/')[0];
            if(repo.StartsWith("models--",StringComparison.Ordinal))target=Path.Combine(hub,repo);
        }
        else if(!Within(path,ModelsRoot)&&!Within(path,SetsRoot))
        {
            var relative=Path.GetRelativePath(volumes,path).Split('/');
            if(relative.Length>=4&&relative[0].StartsWith("xur-cache-",StringComparison.Ordinal)&&relative[1]=="_data"&&Within(path,volumes))
            {
                // Removing a snapshot alone leaves its weight blobs in the cache.
                var repository=Array.FindIndex(relative,2,p=>p.StartsWith("models--",StringComparison.Ordinal));
                if(repository>=0)target=Path.Combine(volumes,Path.Combine(relative[..(repository+1)]));
            }
            else
            {
                external=true;
                target=ExternalRepository(model.Format=="GGUF"?Path.GetDirectoryName(path)!:path)??path;
            }
        }
        return (target,external);
    }
    static void CheckTarget(string target)
    {
        // Recheck every ancestor, including a moved storage root. Never follow
        // a caller-controlled directory link into unrelated host files.
        for(FileSystemInfo? entry=Directory.Exists(target)?new DirectoryInfo(target):new FileInfo(target);entry!=null;
            entry=entry is DirectoryInfo folder?folder.Parent:((FileInfo)entry).Directory)
            if(entry.LinkTarget!=null)throw new InvalidOperationException("This model location contains a symbolic link. Search storage again or manage the original location directly.");
        if(!File.Exists(target)&&!Directory.Exists(target))throw new InvalidOperationException("This model is no longer available. Search storage again.");
    }
    ModelFolder DeletionInfo(ModelFolder model)
    {
        try
        {
            var target=DeleteTarget(model);
            CheckTarget(target.Path);
            return model with{DeletePath=target.Path,DeleteUnavailableReason=null,External=target.External};
        }
        catch(Exception error) when(error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {return model with{DeletePath=null,DeleteUnavailableReason=error.Message};}
    }
    void RequireUnused(string target,Workload[] workloads)
    {
        var physical=target;
        // T3 Code's shared storage access does not make it an owner of every
        // model. Protect actual recipe assets and workload-specific caches.
        foreach(var (key,item) in storage?.Bindings()??[])
            if(Overlaps(target,item.Path)){target=storage!.BasePath(key,storage.Config());break;}
        foreach(var w in workloads)
        {
            var assets=(w.Recipe.Model is {} asset?new[]{asset}:[]).Concat(w.Recipe.Files?.Select(f=>f.Asset)??[]);
            var used=storage!=null&&(w.NetworkShares??[]).Any(m=>Overlaps(physical,storage.NetworkShares.MountPath(m.ConnectionId)))||
                assets.Any(a=>Overlaps(target,Path.Combine(ModelsRoot,a.Sha256+".gguf")))||
                w.Recipe.Files!=null&&Overlaps(target,Path.Combine(SetsRoot,Canonical.Hash(w.Recipe.Files)))||
                Overlaps(target,Path.Combine(volumes,"xur-cache-"+w.Id,"_data"))||
                w.Recipe.Engine=="audio.cpp"&&Overlaps(target,Path.Combine(ModelsRoot,"audio.cpp",w.Id))||
                UnslothWorkload.Is(w.Recipe)||w.Recipe.Kind=="Model"&&Overlaps(target,Path.Combine(ModelsRoot,"huggingface"));
            if(used)throw new InvalidOperationException("Stop or disable '"+w.Name+"' before moving or deleting this model. Unload its profile if it is profile-managed.");
        }
    }
    ModelFolder ListedModel(string path)
    {
        lock(gate)return snapshot.Models.SingleOrDefault(m=>m.Path==path)
            ??throw new InvalidOperationException("This model is no longer listed. Search storage again.");
    }
    public async Task Delete(ModelDeleteRequest request,Workload[] workloads)
    {
        lock(gate)
        {
            RequireIdle();
            deleting=true;
        }
        try
        {
            if(!request.Confirm)throw new InvalidOperationException("Confirm permanent model deletion first.");
            var model=ListedModel(request.Path);
            var (target,external)=DeleteTarget(model);
            if(target!=request.DeletePath)throw new InvalidOperationException("The model location changed. Refresh the page and confirm its new location.");
            if(!external&&storage!=null)await storage.RequireModelPath(model.Path);
            CheckTarget(target);
            RequireUnused(target,workloads);
            if(external)
            {
                DeleteExternal(model,target,request.ReviewDigest);
            }
            else
            {
                if(!string.IsNullOrEmpty(request.ReviewDigest))
                    throw new InvalidOperationException("The storage location changed. Review the model again.");
                if(Directory.Exists(target))Directory.Delete(target,true);else File.Delete(target);
                if(storage!=null)await storage.ForgetDeletedModel(target);
            }
            lock(gate)
            {
                import=null;
                // One HF repository may appear as several snapshots or files.
                var removeChildren=!external||target!=model.Path;
                snapshot=snapshot with{CapturedAt=DateTimeOffset.UtcNow,Models=snapshot.Models.Where(m=>m.Path!=target&&!(removeChildren&&Within(m.Path,target))).ToArray()};
                SaveInventory();
            }
        }
        finally{lock(gate)deleting=false;}
    }
    void SaveInventory()
    {
        Directory.CreateDirectory(directory);
        using(var file=new FileStream(Path.Combine(directory,"model-library.json.tmp"),FileMode.Create,FileAccess.Write))
        {JsonSerializer.Serialize(file,snapshot);file.Flush(true);}
        File.Move(Path.Combine(directory,"model-library.json.tmp"),Path.Combine(directory,"model-library.json"),true);
    }
}
