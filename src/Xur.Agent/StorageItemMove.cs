using System.Security.Cryptography;
using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class DataStorage
{
    sealed record ItemPlan(Bundle[] Bundles,StorageEstimate Estimate,string? Uuid);
    public async Task<StorageEstimate> Estimate(DataStorageRequest request)=>(await PlanItems(request,Config())).Estimate;

    async Task<ItemPlan> PlanItems(DataStorageRequest request,DataStorageConfig config)
    {
        if(request.Group!="items"||request.Items is not {Length:>0 and <=128} ids || ids.Any(id=>id is not {Length:64}) ||
            ids.Distinct().Count()!=ids.Length || !request.RemoveSource)
            throw new InvalidOperationException("Confirm a move of 1 to 128 distinct items, including removal of the verified originals.");
        var mounts=await StorageMounts.Read(run);
        var uuid=request.Destination=="system"?null:request.Destination;
        var drive=DataDrives(mounts).FirstOrDefault(m=>m.Uuid==uuid);
        if(uuid!=null&&drive==null || string.IsNullOrEmpty(request.Destination))
            throw new InvalidOperationException("Select an available local data drive.");
        var inventory=Discover(config,mounts,[]).ToDictionary(b=>b.Item.Id);
        var selected=ids.Select(id=>inventory.TryGetValue(id,out var bundle)?bundle:
            throw new InvalidOperationException("A selected item changed or is no longer available. Refresh usage and review the move again.")).ToArray();
        if(selected.Any(b=>b.Trees.Any(t=>t.Drive==request.Destination)))
            throw new InvalidOperationException("Choose a different drive from the current location.");
        if(selected.Any(b=>b.Trees.Select(t=>Path.GetFileName(t.Path)).Distinct().Count()!=b.Trees.Length))
            throw new InvalidOperationException("Linked files have conflicting names. Move the whole library instead.");
        var bytes=selected.Sum(b=>b.Item.Bytes);
        var free=uuid==null?Free(state):drive!.Available;
        CheckAvailable(free,bytes);
        return new(selected,new(bytes,free,RequiredSpace(bytes)),uuid);
    }

    async Task MoveItems(DataStorageRequest request,string id,List<string> retained,Func<string,string,string,Task> report)
    {
        var old=Config();
        var plan=await PlanItems(request,old);
        var next=old with{Items=new(old.Items)};
        var trees=plan.Bundles.SelectMany(b=>b.Trees).ToArray();
        foreach(var group in trees.Where(t=>!old.Items.ContainsKey(t.Key)).Select(t=>GroupFor(t.Key)).Distinct())
        {
            await Require(group);
            if(group=="unsloth"&&!old.Locations.ContainsKey(group))
                await ContainerLibrary.VerifyVolume(UnslothWorkload.Mounts[0].Volume,run,PathFor(group,"workspace",old));
        }
        var root=LocalRoot(plan.Uuid,old.Installation);
        if(plan.Uuid!=null)await Mount(plan.Uuid);
        NoLinks(root);
        var generation=Path.Combine(root,id);
        if(Path.Exists(generation))throw new InvalidOperationException("The destination already exists.");
        Directory.CreateDirectory(generation);
        NoLinks(generation);
        CheckAvailable(Free(generation),plan.Estimate.Bytes);
        retained.AddRange(trees.Select(t=>t.Path));
        var verified=new Dictionary<string,string>();
        for(var i=0;i<plan.Bundles.Length;i++)
        {
            var bundle=plan.Bundles[i];
            var destination=Path.Combine(generation,bundle.Item.Id);
            var detail=$"{bundle.Item.Name} ({i+1} of {plan.Bundles.Length})";
            await report("Copying","Copying "+detail+". Originals remain in place.",generation);
            Directory.CreateDirectory(destination);
            await Checked("cp",["--archive","--one-file-system","--reflink=auto","--",..bundle.Item.Paths,destination],86400,"Copy failed. The original locations remain selected.");
            await report("Verifying","Checking every file in "+detail+".",generation);
            var links=new Dictionary<(uint,uint,ulong),DirectoryTree.Metadata>();
            foreach(var tree in bundle.Trees)
            {
                var target=Path.Combine(destination,Path.GetFileName(tree.Key));
                var copy=await VerifyTree(tree,target,links);
                verified[tree.Key]=ManifestId([copy]);
                next.Items[tree.Key]=new(plan.Uuid,target,IsDirectory:copy.Nodes[0].Stat.Kind=="folder");
            }
        }
        await Checked("sync",["-f",generation],300,"Could not flush the copied data.");
        // Recheck the mount and the complete source manifest just before the one
        // durable commit. Never remount a missing destination over a partial copy.
        var mounts=await StorageMounts.Read(run);
        foreach(var uuid in trees.Select(t=>t.Drive).Append(request.Destination).Where(d=>d!="system").Distinct())
            if(!mounts.Any(m=>m.Path==Path.Combine(mountRoot,uuid)&&m.Uuid==uuid&&Candidate(m)))
                throw new InvalidOperationException("A drive changed during the move. Original locations remain selected.");
        foreach(var bundle in plan.Bundles)
        {
            var budget=250000;
            var current=bundle.Trees.Select(t=>ReadTree(t.Key,t.Path,t.Drive,ref budget)).ToArray();
            if(ManifestId(current)!=bundle.Item.Id)throw new InvalidOperationException("Source data changed during the move. The original locations remain selected.");
            foreach(var tree in bundle.Trees)
            {
                var location=next.Items[tree.Key];
                ValidateLocation(tree.Key,location,next);
                var remaining=tree.Nodes.Count;
                var copy=ReadTree(tree.Key,location.Path,tree.Drive,ref remaining);
                if(ManifestId([copy])!=verified[tree.Key])throw new InvalidOperationException("A verified copy changed before the move finished. The original locations remain selected.");
            }
        }
        await Save(ConfigPath,next);
        // A failure here must never roll back to a partially removed source tree.
        // Unlink only entries seen in the verified manifest, children first.
        await report("Cleaning","Locations saved. Removing verified originals…",generation);
        foreach(var tree in trees)
        {
            try
            {
                using var rootFolder=new DirectoryTree(Path.GetDirectoryName(tree.Path)!);
                foreach(var node in tree.Nodes.AsEnumerable().Reverse())
                {
                    var (parent,name)=rootFolder.Parent(Path.Combine(Path.GetFileName(tree.Path),node.Relative));
                    using(parent)
                    {
                        var now=DirectoryTree.Inspect(parent,name);
                        if(!node.Stat.SameFile(now)||node.Stat.Kind!="folder"&&!node.Stat.Unchanged(now))
                            throw new IOException("The source changed.");
                        DirectoryTree.Delete(parent,name,node.Stat.Kind=="folder");
                    }
                }
                retained.Remove(tree.Path);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ /* List any remaining source paths for inspection. */ }
        }
        await report("Complete",retained.Count==0?"Move verified. Profiles now use the new locations.":"Move verified. Some originals could not be removed. Inspect the remaining paths before deleting anything.",generation);
    }

    static async Task<Tree> VerifyTree(Tree source,string target,Dictionary<(uint,uint,ulong),DirectoryTree.Metadata> links)
    {
        var budget=source.Nodes.Count;
        var copy=ReadTree(source.Key,target,source.Drive,ref budget);
        if(budget!=0)throw new InvalidOperationException("Copied directory entries differ.");
        using var left=new DirectoryTree(Path.GetDirectoryName(source.Path)!);
        using var right=new DirectoryTree(Path.GetDirectoryName(target)!);
        foreach(var (a,b) in source.Nodes.Zip(copy.Nodes))
        {
            if(a.Relative!=b.Relative||a.Stat.Mode!=b.Stat.Mode||a.Stat.Uid!=b.Stat.Uid||a.Stat.Gid!=b.Stat.Gid||a.Link!=b.Link)
                throw new InvalidOperationException("Copied names, permissions, ownership or links differ.");
            if(a.Stat.Kind!="file")continue;
            if(a.Stat.Size!=b.Stat.Size)throw new InvalidOperationException("Copied file size differs.");
            if(a.Stat.Links>1)
            {
                var inode=(a.Stat.DeviceMajor,a.Stat.DeviceMinor,a.Stat.Inode);
                if(links.TryGetValue(inode,out var first))
                {
                    if(!first.SameFile(b.Stat))throw new InvalidOperationException("Copied hard links differ.");
                    continue; // Already checked both file contents through the first name.
                }
                links.Add(inode,b.Stat);
            }
            using var input=left.Open(Path.Combine(Path.GetFileName(source.Path),a.Relative));
            using var output=right.Open(Path.Combine(Path.GetFileName(target),b.Relative));
            DirectoryTree.Verify(a.Stat,input);
            DirectoryTree.Verify(b.Stat,output);
            await using var original=new FileStream(input,FileAccess.Read);
            await using var copied=new FileStream(output,FileAccess.Read);
            var checksum=await SHA256.HashDataAsync(original);
            var verified=await SHA256.HashDataAsync(copied);
            if(!checksum.SequenceEqual(verified))throw new InvalidOperationException("Copied file checksum differs.");
        }
        return copy;
    }
}
