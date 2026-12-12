using System.Security.Cryptography;
using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class ModelLibrary
{
    static void VerifyImport(string path,List<DataStorage.Node> expected)
    {
        var budget=expected.Count;
        var actual=DataStorage.ReadTree("",path,"managed",ref budget);
        if(budget!=0||actual.Nodes.Zip(expected).Any(pair=>pair.First.Relative!=pair.Second.Relative||
            pair.First.Link!=pair.Second.Link||!pair.First.Stat.SameFile(pair.Second.Stat)||
            pair.First.Stat.Kind=="file"&&!pair.First.Stat.Unchanged(pair.Second.Stat)))
            throw new InvalidOperationException("The managed copy changed during the move.");
    }

    // Stage a single file or directory on the destination filesystem. Pin the
    // parent folders for all writes and publish with an atomic no-replace rename.
    async Task CopyImport(ImportPlan plan,Action published)
    {
        if(storage!=null)await storage.Require("models");
        if(ModelsRoot!=plan.Root)throw new InvalidOperationException(Changed);
        Directory.CreateDirectory(plan.Root);
        using var root=new DirectoryTree(plan.Root);
        if(plan.Cache)
        {
            foreach(var path in new[]{"huggingface","huggingface/hub"})
            {
                var (folder,name)=root.Parent(path);
                using(folder)
                    if(!Directory.Exists(DirectoryTree.ChildPath(folder,name)))DirectoryTree.CreateDirectory(folder,name);
            }
        }
        using var destination=root.Open(plan.Cache?"huggingface/hub":"",true);
        var staging=".xur-import-"+Guid.NewGuid().ToString("N")+".partial";
        DirectoryTree.CreateDirectory(root.Root,staging,0x1c0); // 0700
        using var stage=root.Open(staging,true);
        var created=new List<DataStorage.Node>();
        var committed=false;
        try
        {
            if(!plan.Cache&&!plan.Single)
            {
                DirectoryTree.CreateDirectory(stage,"model");
                created.Add(new("",DirectoryTree.Inspect(stage,"model"),null));
            }
            foreach(var tree in plan.Trees)
            {
                using var inputRoot=new DirectoryTree(Path.GetDirectoryName(tree.Path)!);
                foreach(var entry in tree.Nodes)
                {
                    var relative=plan.Single||plan.Cache?entry.Relative:Path.GetFileName(tree.Path);
                    var (parent,name)=DirectoryTree.Parent(stage,Path.Combine("model",relative));
                    using(parent)
                    {
                        var output=DirectoryTree.ChildPath(parent,name);
                        if(entry.Stat.Kind=="folder")DirectoryTree.CreateDirectory(parent,name);
                        else if(entry.Link!=null)File.CreateSymbolicLink(output,entry.Link);
                        else
                        {
                            await using var input=OpenWeight(inputRoot,Path.Combine(Path.GetFileName(tree.Path),entry.Relative),entry.Stat);
                            await using var copy=new FileStream(output,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                            created.Add(new(relative,DirectoryTree.Inspect(copy.SafeFileHandle),null));
                            using var sha=SHA256.Create();
                            await using(var stream=new CryptoStream(copy,sha,CryptoStreamMode.Write,leaveOpen:true))
                                await input.CopyToAsync(stream);
                            copy.Flush(true);
                            copy.Position=0;
                            var verified=await SHA256.HashDataAsync(copy);
                            if((ulong)copy.Length!=entry.Stat.Size||!sha.Hash!.SequenceEqual(verified)||
                                plan.Single&&Path.GetFileName(plan.Destination)!=Convert.ToHexStringLower(sha.Hash!)+".gguf")
                                throw new InvalidOperationException("The copied weights failed checksum verification.");
                            created[^1]=new(relative,DirectoryTree.Inspect(copy.SafeFileHandle),null);
                            continue;
                        }
                        created.Add(new(relative,DirectoryTree.Inspect(parent,name),entry.Link));
                    }
                }
            }
            if((await PlanImport(plan.Model.Path,plan.Destination,CancellationToken.None,staged:true)).Digest!=plan.Digest)
                throw new InvalidOperationException(Changed);
            using(var current=new DirectoryTree(ModelsRoot))DirectoryTree.Verify(root.Identity,current.Root);
            DirectoryTree.Verify(DirectoryTree.Inspect(root.Root,staging),stage);
            VerifyImport(Path.Combine(plan.Root,staging,"model"),created);
            DirectoryTree.Move(stage,"model",destination,Path.GetFileName(plan.Destination));
            committed=true;
            published();
            await (storage??new DataStorage(directory)).FlushCopy(plan.Root);
            // Verify the published location, including every directory and link,
            // before allowing even one original to be unlinked.
            if(ExternalPlan(plan.Model,plan.Source,moving:true).Digest!=plan.Manifest)throw new InvalidOperationException(Changed);
            VerifyImport(plan.Destination,created);
        }
        finally
        {
            // Never recursively remove a staging path that another process may
            // have replaced. A crash can leave hidden partial files for inspection.
            if(!committed)foreach(var entry in created.AsEnumerable().Reverse())
            {
                try
                {
                    var (parent,name)=DirectoryTree.Parent(stage,Path.Combine("model",entry.Relative));
                    using(parent)
                        if(entry.Stat.SameFile(DirectoryTree.Inspect(parent,name)))DirectoryTree.Delete(parent,name,entry.Stat.Kind=="folder");
                }
                catch(IOException){ /* Continue cleaning up the other known entries. */ }
            }
            try
            {
                if(DirectoryTree.Inspect(stage).SameFile(DirectoryTree.Inspect(root.Root,staging)))DirectoryTree.Delete(root.Root,staging,true);
            }
            catch(IOException){ /* Retain unexpected entries. */ }
        }
    }
}
