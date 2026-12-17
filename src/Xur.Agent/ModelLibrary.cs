using System.Text.Json;
using Xur.Domain;
namespace Xur.Agent;
public sealed partial class ModelLibrary(string directory="/var/lib/xur",DataStorage? storage=null,string volumes="/var/lib/containers/storage/volumes",ModelAvatarCache? avatars=null)
{
    readonly object gate=new();ModelScanStatus snapshot=new(null,false,[],[],[]);bool deleting,refreshPending;
    ModelImportStatus? import;
    ModelAvatarCache.Scan? avatarScan;
    public ModelScanStatus Status()
    {
        lock(gate)return snapshot with{
            Import=import,AvatarsPending=avatarScan?.Pending==true,
            Models=snapshot.Models.Select(m=>DeletionInfo(m) with{AvatarPublisher=avatarScan?.Publisher(m.Path)}).ToArray()};
    }
    void RequireIdle()
    {
        if(snapshot.Scanning||deleting||import?.Busy==true||storage?.Busy==true)throw new InvalidOperationException("Wait for the current model scan, deletion or move to finish.");
    }
    public void Invalidate()
    {
        lock(gate)
        {
            if(snapshot.Scanning)refreshPending=true;
            else Start(false);
        }
    }
    void Finish(ModelScanStatus value,Dictionary<string,ModelAsset>? assets=null)
    {
        lock(gate)
        {
            snapshot=value;
            if(assets!=null&&avatars!=null)avatarScan=avatars.Refresh(value.Models,assets);
            if(refreshPending){refreshPending=false;Start(false);}
        }
    }
    public void Start(bool allStorage)
    {
        ModelScanStatus previous;
        lock(gate)
        {
            if(snapshot.Scanning||deleting||import?.Busy==true)return;
            if(allStorage)import=null;
            previous=snapshot;snapshot=snapshot with{Scanning=true};
        }
        _=Task.Run(async()=>{
            var models=new Dictionary<string,ModelFolder>();var roots=new List<string>();var warnings=new List<string>();
            try
            {
                var replaced=new HashSet<string>(StringComparer.Ordinal);
                var libraryOnline=true;
                if(storage!=null)
                {
                    try{await storage.Require("models");}
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {libraryOnline=false;warnings.Add("The default library is unavailable. "+e.Message);}
                    roots.AddRange(await storage.ModelScanRoots(warnings,replaced));
                }
                var caches=new[]{storage?.PathFor("models","models")??directory+"/models",storage?.PathFor("models","model-sets")??directory+"/model-sets"};
                if(!libraryOnline)replaced.UnionWith(caches);
                if(!allStorage)foreach(var entry in previous.Models)
                {
                    string? path=entry.Path;
                    while(!string.IsNullOrEmpty(path)&&!replaced.Contains(path))path=Path.GetDirectoryName(path);
                    if(string.IsNullOrEmpty(path)&&Path.Exists(entry.Path))models[entry.Path]=entry;
                }
                if(libraryOnline)foreach(var root in caches)if(Directory.Exists(root))roots.Add(root);
                if(Directory.Exists(volumes))roots.AddRange(Directory.GetDirectories(volumes,"xur-cache-*").Select(p=>p+"/_data"));
                if(allStorage)
                {
                    var mounts=await Processes.Run("findmnt",["--json","--real","--output","TARGET,FSTYPE,SOURCE"],10);
                    if(mounts.ExitCode==0)
                    {
                        using var doc=JsonDocument.Parse(mounts.Output);
                        void Add(JsonElement item){var type=item.GetProperty("fstype").GetString();var target=item.GetProperty("target").GetString();if(target!=null&&type is "ext4" or "ext3" or "ext2" or "xfs" or "btrfs" or "vfat" or "exfat" or "ntfs3" or "fuseblk" or "nfs" or "nfs4" or "cifs")roots.Add(target);if(item.TryGetProperty("children",out var children))foreach(var c in children.EnumerateArray())Add(c);}
                        foreach(var m in doc.RootElement.GetProperty("filesystems").EnumerateArray())Add(m);
                    }
                }
                var seen=new HashSet<string>();var count=0;var deadline=DateTimeOffset.UtcNow.AddMinutes(5);
                foreach(var root in roots.Distinct())Scan(root,caches.Contains(root)||root.StartsWith(directory)?"Xur model storage":root.StartsWith(volumes)?"Persistent engine cache":"Attached storage",models,seen,warnings,ref count,deadline);
                if(allStorage)await ScanUnmounted(models,seen,roots,warnings,count,deadline);
                // The managed filename is a checksum. Keep the original display
                // name of an imported GGUF unless a matching recipe names it.
                var placements=storage?.Config().Items;
                foreach(var prior in previous.Models.Where(m=>m.Format=="GGUF"))
                {
                    var file=Path.GetFileName(prior.Path);
                    if(file==prior.Name||!ManagedGgufName(file)||prior.Source!="Xur model storage"&&Path.GetDirectoryName(prior.Path)!=caches[0])continue;
                    var path=placements?.GetValueOrDefault("models/"+file)?.Path??Path.Combine(caches[0],file);
                    if(models.TryGetValue(path,out var current)&&current.Bytes==prior.Bytes)
                        models[path]=current with{Name=prior.Name,Source="Xur model storage"};
                }
                var assets=CatalogAssets(models,warnings);
                var value=new ModelScanStatus(DateTimeOffset.UtcNow,false,models.Values.OrderBy(m=>m.Name).ToArray(),roots.Distinct().ToArray(),warnings.Distinct().ToArray());
                Directory.CreateDirectory(directory);using(var f=new FileStream(directory+"/model-library.json.tmp",FileMode.Create,FileAccess.Write)){JsonSerializer.Serialize(f,value);f.Flush(true);}File.Move(directory+"/model-library.json.tmp",directory+"/model-library.json",true);
                Finish(value,assets);
            }catch(Exception e){Finish(previous with{Scanning=false,Warnings=["Model scan could not finish: "+e.Message]});}
        });
    }
    Dictionary<string,ModelAsset> CatalogAssets(Dictionary<string,ModelFolder> models,List<string> warnings)
    {
        var assets=new Dictionary<string,ModelAsset>();
        try
        {
            var catalog=new RecipeCatalog(Environment.GetEnvironmentVariable("XUR_CATALOG")??"/usr/share/xur/catalog",directory+"/catalog-selected");
            var blobs=new Dictionary<string,(string Name,ModelAsset Asset)>();
            var sets=new Dictionary<(string Folder,string Name),ModelAsset>();
            foreach(var recipe in catalog.Recipes)
            {
                if(recipe.Model is {} model)blobs[model.Sha256+".gguf"]=(recipe.Name,model);
                if(recipe.Files is not {} files)continue;
                var folder=Canonical.Hash(files);
                foreach(var file in files)
                {
                    blobs[file.Asset.Sha256+".gguf"]=(recipe.Name,file.Asset);
                    sets[(folder,file.Name)]=file.Asset;
                }
            }
            // Moved blobs and sets keep these names even when their storage roots change.
            foreach(var path in models.Keys)
            {
                if(models[path].Format!="GGUF")continue;
                var name=Path.GetFileName(path);
                if(blobs.TryGetValue(name,out var blob))
                {
                    models[path]=models[path] with{Name=blob.Name};
                    assets[path]=blob.Asset;
                }
                else if(sets.TryGetValue((Path.GetFileName(Path.GetDirectoryName(path))!,name),out var asset))assets[path]=asset;
            }
        }
        catch(IOException) { warnings.Add("Catalog names could not be loaded; model paths are still listed."); }
        return assets;
    }
    public void Load()
    {try{if(File.Exists(directory+"/model-library.json"))snapshot=JsonSerializer.Deserialize<ModelScanStatus>(File.ReadAllText(directory+"/model-library.json"))! with{Scanning=false};}catch{}Start(false);}
    static long Size(FileInfo f)=>f.LinkTarget!=null&&f.ResolveLinkTarget(true) is FileInfo target?target.Length:f.Length;
    static bool IsGguf(FileInfo f){try{if(Size(f)<4)return false;using var stream=f.OpenRead();Span<byte> magic=stackalloc byte[4];return stream.Read(magic)==4&&magic.SequenceEqual("GGUF"u8);}catch{return false;}}
    static bool TensorName(string name)=>name.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase)||
        name=="pytorch_model.bin"||name.StartsWith("pytorch_model-",StringComparison.Ordinal)&&name.EndsWith(".bin",StringComparison.Ordinal);
    public static void Scan(string root,string source,Dictionary<string,ModelFolder> result,HashSet<string> seen,List<string> warnings,ref int count,DateTimeOffset deadline,bool recursive=true)
    {
        var pending=new Stack<string>();pending.Push(root);
        while(pending.TryPop(out var path))
        {
            if(++count>250000||DateTimeOffset.UtcNow>deadline){warnings.Add("Scan limit reached; some folders were not searched.");return;}
            if(!seen.Add(path))continue;
            if(path is "/proc" or "/sys" or "/dev" or "/run" or "/usr" or "/boot" || path.StartsWith("/var/lib/containers/storage/overlay"))continue;
            // A managed Podman store can also be visible through a drive's
            // ordinary mount. Its layers and private volumes aren't external models.
            if(Path.GetFileName(path)=="containers"&&File.Exists(path+"/storage.lock"))continue;
            try
            {
                var directoryInfo=new DirectoryInfo(path);if(directoryInfo.LinkTarget!=null)continue;
                var files=directoryInfo.GetFiles();var weights=files.Where(f=>f.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)&&IsGguf(f)||TensorName(f.Name)).ToArray();
                if(weights.Length>0)
                {
                    var name=directoryInfo.Name;var hf=path.Split('/').LastOrDefault(n=>n.StartsWith("models--"));if(hf!=null)name=hf[8..].Replace("--","/");
                    foreach(var gguf in weights.Where(w=>w.Extension.Equals(".gguf",StringComparison.OrdinalIgnoreCase)))
                        result[gguf.FullName]=new(gguf.Name,gguf.FullName,"GGUF",Size(gguf),1,source);
                    var tensors=weights.Where(w=>!w.Extension.Equals(".gguf",StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(tensors.Length>0)result[path]=new(name,path,tensors.Any(w=>w.Extension==".safetensors")?"Safetensors":"PyTorch",tensors.Sum(Size),tensors.Length,source);
                }
                if(recursive)foreach(var child in directoryInfo.GetDirectories())if(child.LinkTarget==null&&
                    !(child.Name.StartsWith(".xur-import-",StringComparison.Ordinal)&&child.Name.EndsWith(".partial",StringComparison.Ordinal)))pending.Push(child.FullName);
            }catch(UnauthorizedAccessException){warnings.Add("Permission denied: "+path);}catch(IOException){warnings.Add("Unavailable folder: "+path);}
        }
    }
    static async Task ScanUnmounted(Dictionary<string,ModelFolder> result,HashSet<string> seen,List<string> roots,List<string> warnings,int count,DateTimeOffset deadline)
    {
        var r=await Processes.Run("lsblk",["--json","--paths","--output","PATH,TYPE,FSTYPE,MOUNTPOINTS,RO"],10);if(r.ExitCode!=0){warnings.Add("Could not enumerate unmounted storage.");return;}
        using var doc=JsonDocument.Parse(r.Output);var candidates=new List<JsonElement>();
        void Walk(JsonElement item){if(item.TryGetProperty("children",out var children)){foreach(var child in children.EnumerateArray())Walk(child);return;}if(item.GetProperty("type").GetString() is "disk" or "part" && item.GetProperty("mountpoints").EnumerateArray().All(m=>m.ValueKind==JsonValueKind.Null))candidates.Add(item);}
        foreach(var item in doc.RootElement.GetProperty("blockdevices").EnumerateArray())Walk(item);
        foreach(var item in candidates)
        {
            if(count>250000||DateTimeOffset.UtcNow>deadline){warnings.Add("Scan limit reached; some storage was not searched.");break;}
            var device=item.GetProperty("path").GetString()!;var fs=item.GetProperty("fstype").GetString();
            if(fs is not ("ext2" or "ext3" or "ext4" or "xfs" or "btrfs" or "vfat" or "exfat" or "ntfs" or "ntfs3"))continue;
            var mount="/run/xur/model-scan-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(mount);var wasReadOnly=item.GetProperty("ro").GetBoolean();var changed=false;
            try
            {
                // Recheck mounts immediately before acquiring the read-only scan boundary.
                var mounted=await Processes.Run("findmnt",["--source",device,"--noheadings"],5);if(mounted.ExitCode!=1)continue;
                var ro=await Processes.Run("blockdev",["--setro",device],5);if(ro.ExitCode!=0){warnings.Add("Could not scan read-only: "+device);continue;}changed=true;
                var options="ro,nosuid,nodev,noexec"+(fs.StartsWith("ext")?",noload":fs=="xfs"?",norecovery":fs=="btrfs"?",nologreplay":"");
                var mountedResult=await Processes.Run("mount",["-t",fs=="ntfs"?"ntfs3":fs,"-o",options,device,mount],10);
                if(mountedResult.ExitCode!=0){warnings.Add("Could not mount for read-only search: "+device);continue;}
                var found=new Dictionary<string,ModelFolder>();Scan(mount,"Attached storage",found,seen,warnings,ref count,deadline);
                foreach(var model in found.Values){var path=device+":"+model.Path[mount.Length..];result[path]=model with{Path=path};}roots.Add(device+" (read-only)");
            }
            finally
            {
                var unmount=await Processes.Run("umount",[mount],10);
                if(Directory.Exists(mount)&&!Directory.EnumerateFileSystemEntries(mount).Any())Directory.Delete(mount);
                if(changed&&!wasReadOnly){var mounted=await Processes.Run("findmnt",["--mountpoint",mount,"--noheadings"],5);if(mounted.ExitCode==1)await Processes.Run("blockdev",["--setrw",device],5);else warnings.Add("Scan mount is still active; device remains read-only: "+device);}
            }
        }
    }
}
