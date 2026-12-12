using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class ModelLibrary
{
    const int ReviewLimit=10000;
    const string Changed="The model files changed. Scan storage again and review the files.";

    // A folder name alone is not enough to expand a deletion to a whole cache.
    static string? ExternalRepository(string path)
    {
        var parts=path.Split('/');
        for(int i=parts.Length-3;i>0;i--)
        {
            if(parts[i+1]!="snapshots"||!parts[i].StartsWith("models--",StringComparison.Ordinal)||parts[i].Length<=8)continue;
            var repo=string.Join('/',parts[..(i+1)]);
            if(Directory.Exists(Path.Combine(repo,"blobs")))return repo;
        }
        return null;
    }

    // Loose checkpoints often share a folder with other models or training output.
    // Include only known companion names in a move. Deletion remains weights-only.
    static bool Companion(string name)=>name is "config.json" or "generation_config.json" or "tokenizer.json" or
        "tokenizer.model" or "tokenizer_config.json" or "special_tokens_map.json" or "added_tokens.json" or
        "vocab.json" or "vocab.txt" or "merges.txt" or "model.safetensors.index.json" or "pytorch_model.bin.index.json" or
        "preprocessor_config.json" or "processor_config.json" or "chat_template.jinja" or "spiece.model";
    static DataStorage.Tree[] ExternalWeights(ModelFolder model,bool moving)
    {
        // Scan groups tensor weights by their containing directory. That directory
        // can also hold documents, GGUFs, nested models or an entire mounted drive.
        var gguf=model.Format=="GGUF";
        if(model.Format is not ("GGUF" or "Safetensors" or "PyTorch")||gguf&&!model.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Changed);
        var folder=gguf?Path.GetDirectoryName(model.Path)!:model.Path;
        using var parent=new DirectoryTree(folder);
        string[] names=gguf?[Path.GetFileName(model.Path)]:DirectoryTree.Names(parent.Root).Where(n=>TensorName(n)||moving&&Companion(n))
            .Take(ReviewLimit+1).Order(StringComparer.Ordinal).ToArray();
        if(names.Length>ReviewLimit)throw new InvalidOperationException("Too many files to review safely.");
        var files=new List<DataStorage.Tree>();
        Span<byte> header=stackalloc byte[4];
        foreach(var name in names)
        {
            var stat=DirectoryTree.Inspect(parent.Root,name);
            if(!gguf&&stat.Kind=="folder")continue;
            if(!parent.Within(stat)||stat.Kind!="file")
                throw new InvalidOperationException("External weights must be regular files on the same mount. Check for symbolic links.");
            if(gguf)
            {
                using var file=DirectoryTree.Child(parent.Root,name);
                DirectoryTree.Verify(stat,file);
                if(RandomAccess.Read(file,header,0)!=4||!header.SequenceEqual("GGUF"u8))throw new InvalidOperationException(Changed);
            }
            files.Add(new(model.Path,Path.Combine(folder,name),"external",[new("",stat,null)]));
        }
        var weights=files.Where(f=>gguf||TensorName(Path.GetFileName(f.Path))).ToArray();
        if(weights.Length==0||weights.Length!=model.Files||weights.Sum(f=>(long)f.Nodes[0].Stat.Size)!=model.Bytes)
            throw new InvalidOperationException(Changed);
        return files.ToArray();
    }

    static DataStorage.Tree ExternalCache(ModelFolder model,string target)
    {
        var budget=ReviewLimit;
        var tree=DataStorage.ReadTree(model.Path,target,"external",ref budget);
        var relative=Path.GetRelativePath(target,model.Path);
        // Resolve snapshot links against the reviewed entries, never through the
        // filesystem. A leftover snapshot with missing blobs is not a complete match.
        var files=tree.Nodes.Where(n=>n.Stat.Kind=="file").ToDictionary(n=>n.Relative,StringComparer.Ordinal);
        var weights=tree.Nodes.Where(n=>n.Stat.Kind is "file" or "link" && (model.Format=="GGUF"?
            n.Relative==relative:Path.GetDirectoryName(n.Relative)==relative&&TensorName(Path.GetFileName(n.Relative)))).ToArray();
        long FileSize(DataStorage.Node entry)
        {
            if(entry.Link==null)return (long)entry.Stat.Size;
            var parent=Path.GetDirectoryName(Path.Combine(target,entry.Relative))!;
            var resolved=Path.GetFullPath(entry.Link,parent);
            // Only direct relative references to a reviewed file are portable.
            // Normalizing a detour through a directory link or outside the repo
            // could otherwise hide a different target after relocation.
            if(Path.GetRelativePath(parent,resolved)!=entry.Link||
                !files.TryGetValue(Path.GetRelativePath(target,resolved),out var blob))
                throw new InvalidOperationException("A cache link does not point directly to a file in this repository.");
            return (long)blob.Stat.Size;
        }
        foreach(var entry in tree.Nodes.Where(n=>n.Link!=null))FileSize(entry);
        if(!tree.Nodes.Any(n=>n.Relative=="blobs"&&n.Stat.Kind=="folder")||weights.Length==0||
            weights.Length!=model.Files||weights.Sum(FileSize)!=model.Bytes)
            throw new InvalidOperationException(Changed);
        return tree;
    }

    static (DataStorage.Tree[] Trees,string Digest) ExternalPlan(ModelFolder model,string target,bool moving=false)
    {
        DataStorage.Tree[] trees=target==model.Path?ExternalWeights(model,moving):[ExternalCache(model,target)];
        var mount=trees[0].Nodes[0].Stat.Mount;
        var info=File.ReadLines("/proc/self/mountinfo").FirstOrDefault(line=>line.StartsWith(mount+" ",StringComparison.Ordinal))?.Split(' ');
        if(info is not {Length:>=10}||!info[5].Split(',').Contains("rw")||info[^1].Split(',').Contains("ro"))
            throw new InvalidOperationException(MountRequired);
        // A control character can hide part of a path or split it across rows.
        foreach(var tree in trees)
        foreach(var node in tree.Nodes)
        {
            var path=Path.Combine(tree.Path,node.Relative);
            if(path.Length>4096||path.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
                throw new InvalidOperationException("A file path cannot be displayed safely. Inspect this location directly.");
        }
        return (trees,DataStorage.ManifestId(trees));
    }

    public ModelDeleteReview ReviewDeletion(ModelDeleteRequest request,Workload[]? workloads=null)
    {
        lock(gate)RequireIdle();
        var model=ListedModel(request.Path);
        var (target,external)=DeleteTarget(model);
        if(!external||request.DeletePath!=target)throw new InvalidOperationException("The model location changed. Refresh the page and review it again.");
        CheckTarget(target);
        RequireUnused(target,workloads??[]);
        var (trees,digest)=ExternalPlan(model,target);
        var entries=trees.SelectMany(t=>t.Nodes.Select(n=>new ModelStorageEntry(Path.Combine(t.Path,n.Relative),
            n.Stat.Kind,n.Stat.Kind=="file"?(long)n.Stat.Size:0))).ToArray();
        return new(model.Path,target,entries,digest);
    }

    void DeleteExternal(ModelFolder model,string target,string? digest)
    {
        if(string.IsNullOrEmpty(digest))throw new InvalidOperationException("Review the external model files before deleting them.");
        var plan=ExternalPlan(model,target);
        if(plan.Digest!=digest)throw new InvalidOperationException(Changed);
        RemoveOriginals(model,target,plan.Trees);
    }

    internal void RemoveOriginals(ModelFolder model,string target,DataStorage.Tree[] trees)
    {
        var total=trees.Sum(tree=>tree.Nodes.Count);
        var remaining=total;
        try
        {
            foreach(var tree in trees)DataStorage.RemoveTree(tree,()=>remaining--);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            // A directory may still exist after all of its weights are gone.
            // Discard only the affected rows and inspect the remaining files.
            var found=new Dictionary<string,ModelFolder>();
            var warnings=new List<string>();var count=0;
            var cache=model.Path!=target;
            if(Directory.Exists(target))
                Scan(target,model.Source,found,[],warnings,ref count,DateTimeOffset.UtcNow.AddSeconds(10),recursive:cache);
            else if(!cache&&File.Exists(target)&&model.Format=="GGUF")found[target]=model;
            lock(gate)
            {
                bool Affected(ModelFolder m)=>m.Path==target||cache&&Within(m.Path,target);
                snapshot=snapshot with{CapturedAt=DateTimeOffset.UtcNow,
                    Models=snapshot.Models.Where(m=>!Affected(m)).Concat(found.Values.Where(Affected)).ToArray(),
                    Warnings=[..snapshot.Warnings,..warnings]};
                SaveInventory();
            }
            throw new InvalidOperationException($"Stopped removing originals at {target}. Xur could not confirm removal of {remaining} of {total} reviewed paths. The source changed or access was lost. Scan storage again.",error);
        }
    }
}
