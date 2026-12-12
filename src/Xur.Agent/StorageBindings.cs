using Xur.Domain;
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
        var key=config.Items.FirstOrDefault(p=>!Workspace(p.Key)&&p.Value.Path==target).Key;
        if(key!=null){config.Items.Remove(key);await Save(ConfigPath,config);}
    }
}
