using Xur.Domain;
using Xur.IO;
using static Xur.Domain.StorageItem;

namespace Xur.Agent;

public sealed partial class DataStorage
{
    static IEnumerable<KeyValuePair<string,StorageLocation>> Required(DataStorageConfig config,Recipe? recipe)
    {
        if(recipe==null)return config.Items.Where(p=>!Workspace(p.Key));
        if(config.Items.Count==0||UnslothWorkload.Is(recipe))return config.Items;
        var references=References(recipe).ToHashSet(StringComparer.Ordinal);
        return config.Items.Where(p=>references.Contains(p.Key));
    }
    public KeyValuePair<string,StorageLocation>[] Bindings(Recipe? recipe=null)=>
        Required(Config(),recipe).OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray();

    // Direct GGUF mounts can be entirely local even when the default library
    // is remote. Hub engines and Studio also bind the library itself.
    public bool NeedsModelLibrary(Recipe recipe)
    {
        if(UnslothWorkload.Is(recipe)||recipe.Hub!=null||recipe.Engine=="audio.cpp")return true;
        if(recipe.Kind!="Model")return false;
        var items=Config().Items;
        return recipe.Model==null&&recipe.Files==null||References(recipe).Any(key=>!items.ContainsKey(key));
    }
    public string ModelVolume(string path,string target)
    {
        var library=Config().Locations.GetValueOrDefault("models");
        var remote=library?.ConnectionId!=null&&path.StartsWith(library.Path+"/",StringComparison.Ordinal);
        return path+":"+target+(remote?":ro":":ro,z");
    }

    public async Task RequireItems(Recipe? recipe=null)
    {
        var config=Config();
        var mounted=new HashSet<string>();
        foreach(var (key,item) in Required(config,recipe))
        {
            if(item.Uuid is {} uuid && mounted.Add(uuid))await Mount(uuid);
            ValidateLocation(key,item,config);
        }
    }
    // Discovery can skip an unavailable placement. Workload startup still
    // requires every binding used by the recipe.
    internal async Task<string[]> ModelScanRoots(List<string> warnings,HashSet<string> replaced)
    {
        var config=Config();
        var roots=new List<string>();
        foreach(var drive in Required(config,null).GroupBy(p=>p.Value.Uuid))
        {
            // Neither a cached model on an offline drive nor an empty mount
            // point at its old path is evidence of a usable model.
            foreach(var (key,item) in drive)
            {
                replaced.Add(item.Path);
                replaced.Add(BasePath(key,config));
            }
            try{if(drive.Key!=null)await Mount(drive.Key);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {warnings.Add("Reconnect the model drive "+drive.Key+".");continue;}
            foreach(var (key,item) in drive)
            {
                try
                {
                    ValidateLocation(key,item,config);
                    roots.Add(Path.GetDirectoryName(item.Path)!);
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {warnings.Add("Could not inspect "+key+". "+e.Message);}
            }
        }
        return roots.ToArray();
    }
    internal async Task RequireModelPath(string path)
    {
        var config=Config();
        foreach(var (key,item) in Required(config,null))
        {
            if(path!=item.Path&&!path.StartsWith(item.Path+"/",StringComparison.Ordinal))continue;
            if(item.Uuid is {} uuid)await Mount(uuid);
            ValidateLocation(key,item,config);
            return;
        }
        await Require("models");
    }
    // An unrelated offline Studio cache must neither block a GGUF download nor
    // expose a replacement filesystem mounted at the same path.
    internal async Task<string?> OptionalCache(string key)
    {
        var config=Config();
        if(!config.Items.TryGetValue(key,out var item))return BasePath(key,config);
        try
        {
            if(item.Uuid is {} uuid)await Mount(uuid);
            ValidateLocation(key,item,config);
            return item.Path;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){return null;}
    }
    // Model engines bind a GGUF file or set directly. Studio and T3 also see
    // the library as a whole, so overlay the same paths inside those mounts.
    public string[] ItemArguments(Recipe? recipe=null,string? hubHome=null)
    {
        var args=new List<string>();
        var config=Config();
        foreach(var (key,item) in Required(config,recipe))
        {
            var studio=recipe!=null&&UnslothWorkload.Is(recipe);
            bool hub=key.StartsWith(HubPrefix,StringComparison.Ordinal);
            if(studio||recipe==null)
            {
                // A nested bind under a read-only parent needs a mount point
                // before the parent is made read only. Never create a data copy.
                var target=BasePath(key,config);
                NoLinks(target);
                if(!Path.Exists(target))
                {
                    if(Directory.Exists(item.Path))Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        using var placeholder=File.Open(target,FileMode.CreateNew);
                    }
                }
                var options=recipe==null?":rw,rbind,rslave":Workspace(key)?":rw,z":":ro,z";
                args.AddRange(["--volume",item.Path+":/"+key+options]);
            }
            if(hub&&hubHome!=null)args.AddRange(["--volume",item.Path+":"+hubHome+"/hub/"+Path.GetFileName(key)+":rw,z"]);
        }
        return args.ToArray();
    }
    public async Task ForgetDeletedModel(string target)
    {
        var config=Config();
        var (key,item)=config.Items.FirstOrDefault(p=>!Workspace(p.Key)&&(p.Value.Path==target||
            p.Key.StartsWith("model-sets/",StringComparison.Ordinal)&&p.Value.Path==Path.GetDirectoryName(target)));
        if(key==null)return;
        // A set can contain several weights. Keep the placement until the
        // last member is deleted, including any non-weight files.
        if(item.Path!=target&&Directory.EnumerateFileSystemEntries(item.Path).Any())return;
        config.Items.Remove(key);
        await Save(ConfigPath,config);
        if(item.Path!=target)RemoveEmptyMountPoint(item.Path,true);
        try
        {
            await Require("models");
            RemoveEmptyMountPoint(BasePath(key,config),item.IsDirectory==true);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
        { /* An unavailable library can retain an empty mount point. */ }
    }
    static void RemoveEmptyMountPoint(string path,bool directory)
    {
        try
        {
            using var parent=new DirectoryTree(Path.GetDirectoryName(path)!);
            var name=Path.GetFileName(path);
            var stat=DirectoryTree.Inspect(parent.Root,name);
            if(!parent.Within(stat))return;
            if(directory?stat.Kind=="folder":stat.Kind=="file"&&stat.Size==0&&stat.Links==1)
                DirectoryTree.Delete(parent.Root,name,directory); // Never recursive.
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        { /* Missing, nonempty and busy mount points need no cleanup. */ }
    }
}
