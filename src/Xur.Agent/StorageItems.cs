using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Xur.Domain;
using Xur.IO;
using static Xur.Domain.StorageItem;

namespace Xur.Agent;

public sealed partial class DataStorage
{
    static bool Workspace(string key)=>key.StartsWith(WorkspacePrefix,StringComparison.Ordinal);
    static string GroupFor(string key)=>Workspace(key)?"unsloth":"models";
    internal static bool Supported(string key)
    {
        var name=Path.GetFileName(key);
        if(name.Length==0 || name[0]=='.' || name.Contains(':') || name.Contains(',') || name.Any(char.IsControl) ||
            name.EndsWith(".partial",StringComparison.OrdinalIgnoreCase))return false;
        return key[..^name.Length] switch
        {
            HubPrefix=>Regex.IsMatch(name,@"\Amodels--[a-zA-Z0-9_.-]+\z"),
            "model-sets/"=>Regex.IsMatch(name,@"\A[a-f0-9]{64}\z"),
            // Keep shared engine internals intact. Ordinary library folders and
            // files can be moved as units, including non-model datasets.
            "models/"=>name is not ("huggingface" or "audio.cpp"),
            WorkspacePrefix=>true,
            _=>false
        };
    }
    internal string BasePath(string key,DataStorageConfig config)
    {
        var split=key.IndexOf('/');
        return Path.Combine(PathFor(GroupFor(key),key[..split],config),key[(split+1)..]);
    }
    public string ItemPath(string key,DataStorageConfig? config=null)
    {
        config??=Config();
        return config.Items.TryGetValue(key,out var item)?item.Path:BasePath(key,config);
    }
    string LocalRoot(string? uuid,string installation)=>uuid==null?Path.Combine(state,"data"):Path.Combine(mountRoot,uuid,"xur",installation);
    void ValidateLocation(string key,StorageLocation location,DataStorageConfig config)
    {
        if(!Supported(key)||location.ConnectionId!=null||location.Uuid is {} uuid&&!Uuid(uuid)||
            !location.Path.StartsWith(LocalRoot(location.Uuid,config.Installation)+"/",StringComparison.Ordinal)||
            Path.GetFullPath(location.Path)!=location.Path||Path.GetFileName(location.Path)!=Path.GetFileName(key))
            throw new InvalidOperationException("Invalid storage item location.");
        NoLinks(location.Path);
        if(!Path.Exists(location.Path))throw new InvalidOperationException("Moved data is missing. Reconnect its drive or restore "+key+".");
        using var parent=new DirectoryTree(Path.GetDirectoryName(location.Path)!);
        var stat=DirectoryTree.Inspect(parent.Root,Path.GetFileName(location.Path));
        if(!parent.Within(stat)||stat.Kind!=(location.IsDirectory==true?"folder":"file"))
            throw new InvalidOperationException("The moved item changed type or mount. Inspect "+key+".");
    }

    // Read only ordinary managed roots. Never mount a drive, scan a remote library,
    // or accept a path supplied by the browser during discovery.
    internal sealed record Node(string Relative,DirectoryTree.Metadata Stat,string? Link);
    internal sealed record Tree(string Key,string Path,string Drive,List<Node> Nodes);
    sealed record Bundle(StorageItem Item,Tree[] Trees);
    public async Task<StorageInventory> Inventory()
    {
        var warnings=new List<string>();
        var mounts=await StorageMounts.Read(run);
        var bundles=Discover(Config(),mounts,warnings);
        return new(bundles.Select(b=>b.Item).OrderByDescending(i=>i.Bytes).ToArray(),warnings.Distinct().ToArray(),DataDrives(mounts).Length>0);
    }
    Bundle[] Discover(DataStorageConfig config,StorageMount[] mounts,List<string> warnings)
    {
        var trees=new List<Tree>();
        // Prioritize existing placements. Keep at most one scan's worth of
        // manifests, with one extra scan's worth of work for rejected trees.
        var budget=Math.Clamp(inventoryLimit,1,250000);
        var work=2*budget;
        bool Online(string? uuid)=>uuid==null||mounts.Any(m=>m.Uuid==uuid&&m.Path==Path.Combine(mountRoot,uuid)&&Candidate(m));
        void Add(string key,string path,string? uuid)
        {
            var limit=Math.Min(work,budget);
            var remaining=limit;
            try
            {
                var tree=ReadTree(key,path,uuid??"system",ref remaining);
                budget-=tree.Nodes.Count;
                if(tree.Nodes.Count>1 || tree.Nodes[0].Stat.Size>0 && tree.Nodes[0].Stat.Kind=="file" || config.Items.ContainsKey(key))
                    trees.Add(tree);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {warnings.Add($"Skipped {key}. {e.Message}");}
            finally{work-=limit-Math.Max(0,remaining);}
        }
        foreach(var (key,location) in config.Items.OrderBy(p=>p.Key,StringComparer.Ordinal))
        {
            if(work<=0||budget<=0)break;
            if(!Online(location.Uuid)){warnings.Add("Reconnect the drive for "+key+".");continue;}
            try{ValidateLocation(key,location,config);Add(key,location.Path,location.Uuid);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException){warnings.Add(e.Message);}
        }
        foreach(var prefix in new[]{"models/","model-sets/",HubPrefix,WorkspacePrefix})
        {
            var group=config.Locations.GetValueOrDefault(GroupFor(prefix));
            if(prefix==WorkspacePrefix)group??=config.Locations.GetValueOrDefault("containers");
            if(group?.ConnectionId!=null||!Online(group?.Uuid))continue;
            var root=BasePath(prefix,config);
            if(!Directory.Exists(root))continue;
            try
            {
                using var folder=new DirectoryTree(root);
                foreach(var name in DirectoryTree.Names(folder.Root).Take(250001).Order(StringComparer.Ordinal))
                {
                    if(work<=0||budget<=0)break;
                    var key=prefix+name;
                    if(Supported(key)&&!config.Items.ContainsKey(key))Add(key,Path.Combine(root,name),group?.Uuid);
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){warnings.Add("Could not inspect "+root+".");}
        }
        if(work<=0||budget<=0)warnings.Add("The storage scan reached its entry limit. Some items are omitted.");

        // The same inode can occur under a content hash and one or more named
        // snapshots. Select the connected set once and copy it in one cp invocation.
        var parent=Enumerable.Range(0,trees.Count).ToArray();
        int Root(int i){while(parent[i]!=i)i=parent[i]=parent[parent[i]];return i;}
        var owners=new Dictionary<(uint,uint,ulong),int>();
        for(int i=0;i<trees.Count;i++)
        {
            if(!trees[i].Key.StartsWith("model-sets/",StringComparison.Ordinal)&&
                !(trees[i].Key.StartsWith("models/",StringComparison.Ordinal)&&trees[i].Key.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)))continue;
            foreach(var node in trees[i].Nodes.Where(n=>n.Stat.Kind=="file"&&n.Stat.Links>1))
            {
                var inode=(node.Stat.DeviceMajor,node.Stat.DeviceMinor,node.Stat.Inode);
                if(owners.TryGetValue(inode,out var other))parent[Root(i)]=Root(other);
                else owners.Add(inode,i);
            }
        }
        return Enumerable.Range(0,trees.Count).GroupBy(Root).Select(g=>Describe(g.Select(i=>trees[i]).OrderBy(t=>t.Key,StringComparer.Ordinal).ToArray())).ToArray();
    }
    internal static Tree ReadTree(string key,string path,string drive,ref int budget)
    {
        using var parent=new DirectoryTree(Path.GetDirectoryName(path)!);
        var nodes=ReadNodes(parent,parent.Root,Path.GetFileName(path),ref budget,path);
        if((key.StartsWith(HubPrefix,StringComparison.Ordinal)||key.StartsWith("model-sets/",StringComparison.Ordinal))&&nodes[0].Stat.Kind!="folder")
            throw new InvalidOperationException("The model location has an unexpected type.");
        return new(key,path,drive,nodes);
    }
    // Ordinary cross-mount moves reject all links. Only a managed library
    // item can nominate a root for its self-contained cache links.
    internal static List<Node> ReadNodes(DirectoryTree root,SafeFileHandle parent,string item,ref int budget,string? linkRoot=null,bool forceSync=false)
    {
        var nodes=new List<Node>();
        void Walk(SafeFileHandle folder,string name,string relative,int depth,ref int remaining)
        {
            if(--remaining<0||depth>128)throw new InvalidOperationException("Folder scan limit reached.");
            var stat=DirectoryTree.Inspect(folder,name,forceSync);
            if(!root.Within(stat)||stat.Kind=="special")throw new InvalidOperationException("This item contains a nested mount or special file.");
            string? link=null;
            if(stat.Kind=="link")
            {
                if(linkRoot==null)throw new InvalidOperationException("Folders containing symbolic links cannot move between drives.");
                link=new FileInfo($"/proc/self/fd/{folder.DangerousGetHandle()}/{name}").LinkTarget;
                if(depth==0||link==null||Path.IsPathRooted(link)||!Path.GetFullPath(link,Path.GetDirectoryName(Path.Combine(linkRoot,relative))!).StartsWith(linkRoot+"/",StringComparison.Ordinal))
                    throw new InvalidOperationException("A symbolic link leaves this item.");
            }
            nodes.Add(new(relative,stat,link));
            if(stat.Kind!="folder")return;
            using var child=DirectoryTree.Child(folder,name,true);
            DirectoryTree.Verify(stat,child);
            foreach(var entry in DirectoryTree.Names(child).Take(remaining+1).Order(StringComparer.Ordinal))
                Walk(child,entry,Path.Combine(relative,entry),depth+1,ref remaining);
        }
        Walk(parent,item,"",0,ref budget);
        return nodes;
    }
    static Bundle Describe(Tree[] trees)
    {
        var first=trees[0];
        var key=first.Key;
        var kind=Workspace(key)?"Workspace":key.StartsWith(HubPrefix,StringComparison.Ordinal)?"Hugging Face":key.StartsWith("model-sets/",StringComparison.Ordinal)?"GGUF set":
            first.Nodes[0].Stat.Kind=="folder"?"Library folder":key.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)?"GGUF":"Library file";
        var name=kind switch
        {
            "Hugging Face"=>Path.GetFileName(key)[8..].Replace("--","/"),
            "GGUF set"=>first.Nodes.FirstOrDefault(n=>n.Relative.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))?.Relative??Path.GetFileName(key),
            _=>Path.GetFileName(key)
        };
        var files=trees.SelectMany(t=>t.Nodes).Where(n=>n.Stat.Kind=="file").DistinctBy(n=>(n.Stat.DeviceMajor,n.Stat.DeviceMinor,n.Stat.Inode)).ToArray();
        var folders=trees.Where(t=>t.Nodes[0].Stat.Kind=="folder").Select(t=>t.Path).ToArray();
        return new(new(ManifestId(trees),name,kind,first.Drive,trees.Select(t=>t.Key).ToArray(),trees.Select(t=>t.Path).ToArray(),files.Sum(n=>checked((long)n.Stat.Size)),files.Length,folders),trees);
    }
    internal static string ManifestId(IEnumerable<Tree> trees)
    {
        // Stream the metadata so a large dataset does not need a second full
        // in-memory copy of the manifest as a UTF-8 buffer.
        using var hash=SHA256.Create();
        using var output=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        JsonSerializer.Serialize(output,trees.Select(t=>new{t.Key,t.Path,t.Drive,
            Entries=t.Nodes.Select(n=>new{n.Relative,n.Link,n.Stat.Mount,n.Stat.DeviceMajor,n.Stat.DeviceMinor,n.Stat.Inode,n.Stat.Mode,n.Stat.Uid,n.Stat.Gid,
                n.Stat.Size,n.Stat.ModifiedSeconds,n.Stat.ModifiedNanoseconds,n.Stat.ChangedSeconds,n.Stat.ChangedNanoseconds})}));
        output.FlushFinalBlock();
        return Convert.ToHexStringLower(hash.Hash!);
    }

    // Unlink only entries in the reviewed manifest, children first. A new
    // child will prevent rmdir instead of being swept up in a recursive delete.
    internal static void RemoveTree(Tree tree,Action? removed=null)
    {
        using var rootFolder=new DirectoryTree(Path.GetDirectoryName(tree.Path)!);
        RemoveNodes(rootFolder,rootFolder.Root,Path.GetFileName(tree.Path),tree.Nodes,removed);
    }
    internal static void RemoveNodes(DirectoryTree root,SafeFileHandle folder,string item,List<Node> nodes,Action? removed=null)
    {
        foreach(var node in nodes.AsEnumerable().Reverse())
        {
            var (parent,name)=DirectoryTree.Parent(folder,Path.Combine(item,node.Relative));
            using(parent)
            {
                var now=DirectoryTree.Inspect(parent,name);
                if(!root.Within(now)||!node.Stat.SameFile(now)||node.Stat.Kind!=now.Kind||
                    now.Kind!="folder"&&!node.Stat.Unchanged(now))
                    throw new IOException("The source changed.");
                DirectoryTree.Delete(parent,name,now.Kind=="folder");
                removed?.Invoke();
            }
        }
    }
}
