using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class ModelLibrary
{
    static bool ManagedGgufName(string name)=>Regex.IsMatch(name,@"\A[a-f0-9]{64}\.gguf\z");
    sealed record ImportPlan(ModelFolder Model,string Source,string Root,string Destination,string Digest,string Manifest,
        DataStorage.Tree[] Trees,bool Single,bool Cache)
    {
        public string Target(DataStorage.Tree tree)=>Single||Cache?Destination:Path.Combine(Destination,Path.GetFileName(tree.Path));
        public ModelImportReview Review()=>new(Model.Path,Source,Destination,Trees.SelectMany(t=>t.Nodes.Select(n=>
            new ModelStorageEntry(Path.Combine(t.Path,n.Relative),n.Stat.Kind,n.Stat.Kind=="file"?(long)n.Stat.Size:0,
                Path.Combine(Target(t),n.Relative)))).ToArray(),Digest);
    }

    static FileStream OpenWeight(DirectoryTree parent,string name,DirectoryTree.Metadata expected)
    {
        var handle=parent.Open(name);
        try
        {
            if(!expected.Unchanged(DirectoryTree.Inspect(handle)))throw new InvalidOperationException(Changed);
            DirectoryTree.PrepareForSeeking(handle);
            return new FileStream(handle,FileAccess.Read);
        }
        catch{handle.Dispose();throw;}
    }

    async Task<ImportPlan> PlanImport(string path,string? reviewedDestination,CancellationToken token,bool staged=false,Workload[]? workloads=null)
    {
        var model=ListedModel(path);
        var (source,external)=DeleteTarget(model);
        if(!external)throw new InvalidOperationException("Select an external model to move into the library.");
        if(workloads!=null)RequireUnused(source,workloads);
        CheckTarget(source);
        if(storage!=null)await storage.Require("models");
        var root=ModelsRoot;
        var cache=source!=path;
        var single=!cache&&model.Format=="GGUF";
        if(Overlaps(source,root))throw new InvalidOperationException("The source and model library overlap.");
        var (trees,manifest)=ExternalPlan(model,source,moving:true);
        string key;
        if(single)
        {
            // Runtime downloads look up GGUF assets by content hash. Compute it
            // for the preview and verify it again as the file is copied.
            string name;
            if(reviewedDestination==null)
            {
                using var parent=new DirectoryTree(Path.GetDirectoryName(path)!);
                await using var input=OpenWeight(parent,Path.GetFileName(path),trees[0].Nodes[0].Stat);
                name=Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token))+".gguf";
            }
            else name=Path.GetFileName(reviewedDestination);
            if(!ManagedGgufName(name))throw new InvalidOperationException(Changed);
            key="models/"+name;
        }
        else key=cache?StorageItem.HubPrefix+Path.GetFileName(source):"models/imported-"+Path.GetFileName(source);
        if(!DataStorage.Supported(key))throw new InvalidOperationException("This model name cannot be used in managed storage.");
        var destination=Path.Combine(root,key["models/".Length..]);
        if(workloads!=null)RequireUnused(destination,workloads);
        var parentPath=Path.GetDirectoryName(destination)!;
        DataStorage.NoLinks(parentPath);
        if(storage?.Config().Items.ContainsKey(key)==true||Path.Exists(destination)||new FileInfo(destination).LinkTarget!=null)
            throw new InvalidOperationException("A managed item already uses "+destination+". No files were moved.");
        if(reviewedDestination!=null&&destination!=reviewedDestination)throw new InvalidOperationException(Changed);
        var existing=Directory.Exists(root)?root:directory;
        using var library=new DirectoryTree(existing);
        var bytes=trees.SelectMany(t=>t.Nodes).Where(n=>n.Stat.Kind=="file").Sum(n=>checked((long)n.Stat.Size));
        if(!staged)DataStorage.CheckAvailable(storage?.Free(existing)??new DriveInfo(existing).AvailableFreeSpace,bytes);
        var digest=Canonical.Hash(new{Action="import",path,source,destination,manifest,library.Identity.Mount,library.Identity.DeviceMajor,library.Identity.DeviceMinor});
        return new(model,source,root,destination,digest,manifest,trees,single,cache);
    }

    public async Task<ModelImportReview> ReviewImport(string path,Workload[]? workloads=null,CancellationToken token=default)
    {
        lock(gate)RequireIdle();
        return (await PlanImport(path,null,token,workloads:workloads)).Review();
    }

    // Keep both locations until cleanup has finished. In particular, a rescan
    // after a flush failure needs the original display name of a hashed GGUF.
    void RecordPublished(ImportPlan plan)
    {
        lock(gate)
        {
            ModelFolder Managed(ModelFolder m)
            {
                var path=m.Path==plan.Source?plan.Destination:Path.Combine(plan.Destination,Path.GetRelativePath(plan.Source,m.Path));
                if(plan.Cache)avatarScan?.Relocate(m.Path,path);
                var name=plan.Cache||plan.Single?m.Name:Path.GetFileName(path);
                return m with{Path=path,Name=name,Source="Xur model storage",External=false,DeletePath=null,DeleteUnavailableReason=null};
            }
            var copies=snapshot.Models.Where(m=>m.Path==plan.Source||plan.Cache&&Within(m.Path,plan.Source)).Select(Managed);
            var models=snapshot.Models.Where(m=>m.Path!=plan.Destination&&!Within(m.Path,plan.Destination)).Concat(copies);
            snapshot=snapshot with{CapturedAt=DateTimeOffset.UtcNow,Models=models.ToArray()};
            SaveInventory();
        }
    }

    // Reserve the library synchronously so a scan cannot start between accepting
    // a move and the background worker opening the first file.
    public Task Import(ModelImportRequest request,Workload[] workloads)
    {
        if(!request.Confirm||string.IsNullOrEmpty(request.ReviewDigest)||string.IsNullOrEmpty(request.Destination))
            throw new InvalidOperationException("Review and confirm the external model move first.");
        lock(gate)
        {
            RequireIdle();
            ListedModel(request.Path);
            import=new("Checking the reviewed model files…",true);
        }
        return Task.Run(async()=>{
            var published=false;
            ModelImportStatus result;
            try
            {
                var plan=await PlanImport(request.Path,request.Destination,CancellationToken.None,workloads:workloads);
                if(plan.Digest!=request.ReviewDigest)throw new InvalidOperationException(Changed);
                lock(gate)import=new("Copying and verifying "+plan.Model.Name+"…",true);
                await CopyImport(plan,()=>{published=true;RecordPublished(plan);});
                lock(gate)import=new("Removing verified originals of "+plan.Model.Name+"…",true);
                RemoveOriginals(plan.Model,plan.Source,plan.Trees);
                lock(gate)
                {
                    var models=snapshot.Models.Where(m=>m.Path!=plan.Source&&!(plan.Cache&&Within(m.Path,plan.Source)));
                    snapshot=snapshot with{CapturedAt=DateTimeOffset.UtcNow,Models=models.ToArray()};
                    SaveInventory();
                }
                result=new("Moved "+plan.Model.Name+" to "+plan.Destination+".",false);
            }
            catch(Exception error)
            {
                Console.Error.WriteLine("Model import failed: "+Redaction.Logs(error.Message));
                var reason=error is InvalidOperationException?error.Message:"Check available space and storage permissions.";
                result=new((published?"The managed copy was created. Check both locations for remaining files. ":"The original files were kept. ")+reason,false,true);
            }
            lock(gate)
            {
                import=result;
                if(published&&result.Error)Start(false);
            }
        });
    }
}
