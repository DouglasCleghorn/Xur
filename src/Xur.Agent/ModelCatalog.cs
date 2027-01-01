using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
namespace Xur.Agent;

public record ModelChoice(string Id,string Name,string Engine);
public record ModelVariant(string Id,string Name,long Bytes);
public record ModelNgramOptions(long Bytes,string[] DiskDevices);
public record ModelOptions(string Model,string Revision,string License,string Engine,ModelVariant[] Variants,ModelNgramOptions? Ngram=null,QEngineModel? QEngine=null,int[]? H3GpuCounts=null);
public record ModelSelection(string Model,string Revision,string Variant,string Engine="llama.cpp",string Device="Auto",string? NgramPlacement=null,int? GpuCount=null);

// Discovery may change upstream. A saved choice is a separate immutable recipe;
// catalog refresh never edits a profile or changes a running instance.
public sealed class ModelCatalog(string state,Func<Task<GpuDevice[]>>? observe=null,HttpClient? client=null,GpuDiscovery? discovery=null)
{
    static readonly HttpClient http=Xur.IO.HttpClients.Create(TimeSpan.FromSeconds(30), redirects:true);
    static ModelCatalog(){http.DefaultRequestHeaders.UserAgent.ParseAdd("Xur/1.0");}
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    readonly SemaphoreSlim gate=new(1,1);
    static string OmniModels=>"https://raw.githubusercontent.com/vllm-project/vllm-omni/main/docs/models/supported_models.md";
    static void Validate(string model,string? revision=null)
    {
        if(!Regex.IsMatch(model,@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") || revision!=null && !Regex.IsMatch(revision,@"^[0-9a-f]{40}$"))throw new InvalidOperationException("Invalid model identity.");
    }
    static void Engine(string engine) {if(engine is not ("llama.cpp" or "vLLM" or "vLLM-Omni" or "QEngine"))throw new InvalidOperationException("Unknown model engine.");}
    static string MetadataUrl(string model,string? revision)=>"https://huggingface.co/api/models/"+model+(revision==null?"":"/revision/"+revision)+"?blobs=true";
    static string CachePath(string state,string url)=>Path.Combine(state,"catalog-cache",Canonical.Hash(url+"\n"+new HuggingFaceCredentials(state).Read())+".cache");
    internal static JsonDocument? CachedMetadata(string state,string model,string revision)
    {
        var path=CachePath(state,MetadataUrl(model,revision));
        return File.Exists(path)?JsonDocument.Parse(File.ReadAllBytes(path)):null;
    }
    async Task<string> Cached(string url,TimeSpan age,bool tensorHeader=false)
    {
        var path=CachePath(state,url);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if(File.Exists(path) && DateTime.UtcNow-File.GetLastWriteTimeUtc(path)<age)return await File.ReadAllTextAsync(path);
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var request=new HuggingFaceCredentials(state).Request(url);
            if(tensorHeader)request.Headers.Range=new(0,7+NgramTable.MaxHeaderBytes);
            using var response=await (client??http).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);response.EnsureSuccessStatusCode();
            await using var source=await response.Content.ReadAsStreamAsync(deadline.Token);
            string text;
            if(tensorHeader)text=await NgramTable.ReadHeader(source,deadline.Token);
            else
            {
                using var bytes=new MemoryStream();
                await Xur.IO.StreamTransfer.Copy(source,bytes,8*1024*1024,TimeSpan.FromSeconds(10),deadline.Token);
                text=System.Text.Encoding.UTF8.GetString(bytes.ToArray());
            }
            var temp=path+"."+Guid.NewGuid().ToString("N");await File.WriteAllTextAsync(temp,text);File.Move(temp,path,true);return text;
        }
        catch(InvalidDataException){throw new InvalidOperationException("The catalog response is too large.");}
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException or Xur.IO.SourceReadException)
        {
            if(File.Exists(path))return await File.ReadAllTextAsync(path);
            if(e is HttpRequestException {StatusCode:{} status})throw new InvalidOperationException(status switch
            {
                System.Net.HttpStatusCode.NotFound=>"The upstream model resource was not found (HTTP 404).",
                System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden=>$"The upstream model source denied access (HTTP {(int)status}). "+(new Uri(url).Host=="huggingface.co"
                    ?"Check the repository permissions and the Hugging Face token in Settings.":"Check access to the upstream source."),
                _=>$"The upstream model source returned HTTP {(int)status}. Try again shortly."
            });
            throw new InvalidOperationException("The model catalog could not be reached. Check the network and try again.");
        }
    }
    async Task<JsonDocument> Metadata(string model,string? revision=null)
    {Validate(model,revision);return JsonDocument.Parse(await Cached(MetadataUrl(model,revision),revision==null?TimeSpan.FromMinutes(10):TimeSpan.FromDays(365)));}
    async Task<QEngineCheckpoint.Entry[]> QEngineCatalog()
    {
        using var catalog=JsonDocument.Parse(await Cached(QEngineCheckpoint.Catalog,TimeSpan.FromHours(1)));
        return QEngineCheckpoint.Read(catalog.RootElement).DistinctBy(e=>e.Repository).ToArray();
    }
    async Task<QEngineCheckpoint.Entry> QEngineEntry(string model,string? revision)
    {
        var entry=(await QEngineCatalog()).FirstOrDefault(e=>e.Repository==model)
            ??throw new InvalidOperationException("Select a checkpoint from the upstream QEngine catalog.");
        if(entry.Revision!=null&&revision!=null&&entry.Revision!=revision)throw new InvalidOperationException("QEngine recommends a different revision. Select the checkpoint again.");
        return entry;
    }
    public async Task<ModelChoice[]> Search(string? query,string engine)
    {
        Engine(engine);query=NormalizeQuery(query);if(query.Length>120)throw new InvalidOperationException("Search is too long.");
        if(engine=="QEngine")
        {
            return (await QEngineCatalog()).Where(m=>m.Name.Contains(query,StringComparison.OrdinalIgnoreCase))
                .Select(m=>new ModelChoice(m.Repository,m.Name,engine)).ToArray();
        }
        if(engine=="vLLM-Omni")
        {
            var doc=await Cached(OmniModels,TimeSpan.FromDays(1));
            var h3=Regex.IsMatch(query,@"^mini?max[ -]?h3$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            return Regex.Matches(doc,@"`([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)`").Select(m=>m.Groups[1].Value).Distinct()
                .Where(id=>id.Contains(query,StringComparison.OrdinalIgnoreCase)||h3&&id==MiniMaxH3.Repository)
                .Take(100).Select(id=>new ModelChoice(id,id,engine)).ToArray();
        }
        // Exact repositories bypass the hub's search tags, which differ between
        // publishers and omit valid multimodal/vLLM checkpoints.
        if(engine=="vLLM" && Regex.IsMatch(query,@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
        {
            using var exact=await Metadata(query);var root=exact.RootElement;
            return root.GetProperty("siblings").EnumerateArray().Any(f=>FileName(f).EndsWith(".safetensors",StringComparison.Ordinal)||FileName(f).EndsWith(".bin",StringComparison.Ordinal))
                ?[new(root.GetProperty("id").GetString()!,root.GetProperty("id").GetString()!,engine)]:[];
        }
        var url="https://huggingface.co/api/models?sort=downloads&direction=-1&limit=100&search="+Uri.EscapeDataString(query)+(engine=="llama.cpp"?"&author=unsloth&filter=gguf":"");
        using var data=JsonDocument.Parse(await Cached(url,TimeSpan.FromMinutes(10)));
        return data.RootElement.EnumerateArray().Where(m=>!m.TryGetProperty("private",out var p)||!p.GetBoolean()).Select(m=>m.GetProperty("id").GetString()!).Select(id=>new ModelChoice(id,id,engine)).ToArray();
    }
    public static string NormalizeQuery(string? query)
    {
        query=(query??"").Trim();
        if(Uri.TryCreate(query,UriKind.Absolute,out var url) && url.Scheme=="https" && url.Host=="huggingface.co" && url.UserInfo.Length==0)
        {var parts=url.AbsolutePath.Trim('/').Split('/');if(parts.Length>=2)return string.Join('/',parts.Take(2));}
        return query;
    }
    static string License(JsonElement data)
    {
        if(!data.TryGetProperty("cardData",out var card)||card.ValueKind!=JsonValueKind.Object||!card.TryGetProperty("license",out var license))
            return "See upstream model license";
        if(data.TryGetProperty("id",out var id)&&id.ToString()==MiniMaxH3.Repository&&license.ToString()=="other"&&
            card.TryGetProperty("license_name",out var name)&&name.ValueKind==JsonValueKind.String)return name.GetString()!;
        return license.ToString();
    }
    void CheckAccess(JsonElement root)
    {
        if(root.TryGetProperty("gated",out var g)&&g.ValueKind is not (JsonValueKind.False or JsonValueKind.Null)&&!new HuggingFaceCredentials(state).Configured)
            throw new InvalidOperationException("This model requires upstream access approval. Add an authorized Hugging Face token in Settings first.");
    }
    static JsonElement[] Ggufs(JsonElement data)=>data.GetProperty("siblings").EnumerateArray().Where(f=>f.GetProperty("rfilename").GetString()!.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase) && f.TryGetProperty("lfs",out _)).ToArray();
    static string FileName(JsonElement file)=>file.GetProperty("rfilename").GetString()!;
    static JsonElement[] Group(JsonElement[] files,string first)
    {
        var match=Regex.Match(first,@"^(.*)-00001-of-([0-9]{5})\.gguf$");
        if(!match.Success)return files.Where(f=>FileName(f)==first).ToArray();
        int count=int.Parse(match.Groups[2].Value);if(count>256)throw new InvalidOperationException("Too many model shards.");
        var result=Enumerable.Range(1,count).Select(n=>files.SingleOrDefault(f=>FileName(f)==$"{match.Groups[1].Value}-{n:00000}-of-{count:00000}.gguf")).ToArray();
        if(result.Any(f=>f.ValueKind==JsonValueKind.Undefined))throw new InvalidOperationException("The upstream GGUF shard set is incomplete.");return result;
    }
    Task<GpuDevice[]> Hardware()=>observe?.Invoke()??GpuInventory.Observe();
    static string AutoDevice(GpuDevice[] devices)=>devices.FirstOrDefault(g=>g.Problems.Length==0&&g.MemoryMiB>0)?.Vendor??"CPU";
    static bool DiskNgrams(string vendor)=>vendor is "NVIDIA" or "Intel";
    public async Task<ModelOptions> Options(string model,string engine,string? revision=null)
    {
        Engine(engine);
        var qengine=engine=="QEngine"?await QEngineEntry(model,revision):null;
        revision??=qengine?.Revision;
        using var data=await Metadata(model,revision);var root=data.RootElement;
        CheckAccess(root);
        revision??=root.TryGetProperty("sha",out var sha)?sha.GetString():null;
        if(revision==null)throw new InvalidOperationException("The model did not publish a revision.");
        Validate(model,revision);var license=License(root);
        if(MiniMaxH3.Is(engine,model))return new(model,revision,license,engine,MiniMaxH3.Variants(root,revision),
            H3GpuCounts:MiniMaxH3.NvidiaGpuCounts(await (discovery?.Devices()??Hardware())));
        if(qengine!=null)
        {
            var bytes=QEngineCheckpoint.Files(qengine.Model,model,revision,root).Values.Sum();
            return new(model,revision,license,engine,[new("upstream","QEngine checkpoint",bytes)],QEngine:qengine.Model);
        }
        if(engine!="llama.cpp")
        {
            var weights=await Weights(model,revision,root,engine=="vLLM");
            ModelNgramOptions? ngram=null;
            if(weights.NgramBytes>0)
            {
                var devices=await (discovery?.Devices()??Hardware());
                var vendors=devices.Where(g=>g.Problems.Length==0&&g.MemoryMiB>0&&DiskNgrams(g.Vendor)).Select(g=>g.Vendor).Distinct().ToList();
                if(DiskNgrams(AutoDevice(devices)))vendors.Add("Auto");
                ngram=new(weights.NgramBytes,vendors.ToArray());
            }
            return new(model,revision,license,engine,[new("upstream",weights.Format=="mistral"?"Native Mistral checkpoint":weights.Format=="pytorch"?"PyTorch checkpoint":"Upstream checkpoint",weights.Bytes)],ngram);
        }
        var files=Ggufs(root);
        var variants=files.Where(f=>!Path.GetFileName(FileName(f)).StartsWith("mmproj",StringComparison.OrdinalIgnoreCase) && (!Regex.IsMatch(FileName(f),@"-[0-9]{5}-of-[0-9]{5}\.gguf$") || FileName(f).Contains("-00001-of-"))).Select(f=>new ModelVariant(FileName(f),VariantName(FileName(f)),Group(files,FileName(f)).Sum(s=>s.GetProperty("size").GetInt64()))).OrderBy(v=>v.Id.Contains("Q4_K_M")?0:v.Id.Contains("Q4_K")?1:2).ThenBy(v=>v.Bytes).ToArray();
        if(variants.Length==0)throw new InvalidOperationException("No complete GGUF files were published for this model.");return new(model,revision,license,engine,variants);
    }
    Task<string> CheckpointFile(string model,string revision,string file)=>Cached("https://huggingface.co/"+model+"/raw/"+revision+"/"+file,TimeSpan.FromDays(365));
    async Task<CheckpointWeights> Weights(string model,string revision,JsonElement data,bool measureNgrams)
    {
        var weights=await CheckpointWeights.Read(data,file=>CheckpointFile(model,revision,file));
        if(!measureNgrams||weights.Format!="safetensors"||!data.GetProperty("siblings").EnumerateArray().Any(f=>FileName(f)=="config.json"))return weights;
        using var config=JsonDocument.Parse(await CheckpointFile(model,revision,"config.json"));
        if(!NgramTable.Supported(config.RootElement))return weights;
        Task<string> Header(string file)=>Cached($"https://huggingface.co/{model}/resolve/{revision}/{Uri.EscapeDataString(file)}",TimeSpan.FromDays(365),tensorHeader:true);
        return weights with{NgramBytes=await NgramTable.Measure(weights,Header)};
    }
    static string VariantName(string name){var m=Regex.Match(Path.GetFileName(name),@"(?:IQ|Q|BF|F)[0-9][A-Z0-9_]*");return m.Success?m.Value:Path.GetFileName(name);}
    async Task<(Dictionary<string,double> Values,string Source)> Sampling(string model)
    {
        using var commit=JsonDocument.Parse(await Cached("https://api.github.com/repos/unslothai/unsloth/commits/main",TimeSpan.FromDays(1)));
        var revision=commit.RootElement.GetProperty("sha").GetString()!;
        if(!Regex.IsMatch(revision,@"^[a-f0-9]{40}$"))throw new InvalidOperationException("Invalid upstream settings revision.");
        var prefix="https://raw.githubusercontent.com/unslothai/unsloth/"+revision+"/studio/backend/assets/configs/";
        var values=new Dictionary<string,double>();
        void ReadYaml(string yaml)
        {
            var document=new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<Dictionary<string,object>>(yaml);
            if(document.TryGetValue("inference",out var inference) && inference is Dictionary<object,object> fields)
                foreach(var field in fields)if(field.Key is string key && double.TryParse(field.Value?.ToString(),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var v))values[key]=v;
        }
        ReadYaml(await Cached(prefix+"model_defaults/default.yaml",TimeSpan.FromDays(365)));
        using var defaults=JsonDocument.Parse(await Cached(prefix+"inference_defaults.json",TimeSpan.FromDays(365)));
        var families=defaults.RootElement.GetProperty("families");
        foreach(var pattern in defaults.RootElement.GetProperty("patterns").EnumerateArray())
        {
            var family=pattern.GetString()!;if(!model.Contains(family,StringComparison.OrdinalIgnoreCase) || !families.TryGetProperty(family,out var settings))continue;
            foreach(var v in settings.EnumerateObject())if(v.Value.ValueKind==JsonValueKind.Number && v.Value.TryGetDouble(out var number))values[v.Name]=number;break;
        }
        // A model-specific numeric inference block overrides the family defaults.
        using var tree=JsonDocument.Parse(await Cached("https://api.github.com/repos/unslothai/unsloth/git/trees/"+revision+"?recursive=1",TimeSpan.FromDays(365)));
        var key=model.Replace('/','_').Replace("-GGUF","",StringComparison.OrdinalIgnoreCase)+".yaml";
        var path=tree.RootElement.GetProperty("tree").EnumerateArray().Select(e=>e.GetProperty("path").GetString()!).FirstOrDefault(p=>p.StartsWith("studio/backend/assets/configs/model_defaults/") && Path.GetFileName(p).Equals(key,StringComparison.OrdinalIgnoreCase));
        if(path!=null)ReadYaml(await Cached("https://raw.githubusercontent.com/unslothai/unsloth/"+revision+"/"+path,TimeSpan.FromDays(365)));
        return(values,"https://github.com/unslothai/unsloth/tree/"+revision+"/studio/backend/assets/configs");
    }
    public Task ValidateEngineCheckpoint(Recipe recipe)=>PrepareEngineCheckpoint(recipe);
    internal async Task<MiniMaxH3?> PrepareEngineCheckpoint(Recipe recipe)
    {
        if(recipe.Hub is {} hub && recipe.Engine is "vLLM" or "vLLM-Omni")
        {
            using var metadata=await Metadata(hub.Repository,hub.Revision);
            if(MiniMaxH3.Is(recipe.Engine,hub.Repository))
            {
                var variant=ModelLaunchSettings.VideoVariant(recipe)??throw new InvalidOperationException("Select MiniMax H3 again to choose a video task.");
                return await ValidateH3(hub,variant,metadata.RootElement);
            }
            await ValidateCheckpoint(hub.Repository,hub.Revision,recipe.Engine,metadata.RootElement);
        }
        return null;
    }
    async Task<MiniMaxH3> ValidateH3(HubModel hub,string variant,JsonElement metadata)
    {
        var h3=MiniMaxH3.Read(metadata,hub.Revision,variant);
        h3.ValidateLayout();
        await ValidateCheckpoint(hub.Repository,hub.Revision,"vLLM-Omni",metadata,h3:h3);
        return h3;
    }
    async Task<CheckpointWeights> ValidateCheckpoint(string model,string revision,string engine,JsonElement metadata,bool measureNgrams=false,MiniMaxH3? h3=null)
    {
        var files=metadata.GetProperty("siblings").EnumerateArray().Select(FileName).ToHashSet(StringComparer.Ordinal);
        Task<string> Read(string file)=>CheckpointFile(model,revision,file);
        var weights=h3==null?await Weights(model,revision,metadata,measureNgrams):await CheckpointWeights.Read(metadata,Read,h3.WeightFolders);
        var maxModelLength=4096;
        async Task ValidateConfig(string file,bool indexes=false)
        {
            using var config=JsonDocument.Parse(await Read(file));
            if(indexes)
            {
                var text=config.RootElement.TryGetProperty("text_config",out var nested)&&nested.ValueKind==JsonValueKind.Object?nested:config.RootElement;
                foreach(var key in new[]{"max_position_embeddings","max_seq_len","n_positions"})
                    if(text.TryGetProperty(key,out var limit)&&limit.ValueKind==JsonValueKind.Number&&limit.TryGetInt32(out var value)&&value>0)maxModelLength=Math.Min(maxModelLength,value);
            }
            var folder=file.Contains('/')?file[..(file.LastIndexOf('/')+1)]:"";
            using var quant=files.Contains(folder+"hf_quant_config.json")?JsonDocument.Parse(await Read(folder+"hf_quant_config.json")):null;
            EngineStartup.ValidateCheckpoint(engine,model,config.RootElement,quantization:quant?.RootElement);
            if(indexes)foreach(var index in weights.Indexes)EngineStartup.ValidateCheckpoint(engine,model,config.RootElement,index,quant?.RootElement);
        }
        async Task ValidateFolder(string folder)
        {
            if(files.Contains(folder+"config.json"))await ValidateConfig(folder+"config.json");
            else if(files.Contains(folder+"hf_quant_config.json"))
            {
                using var config=JsonDocument.Parse("{}");using var quant=JsonDocument.Parse(await Read(folder+"hf_quant_config.json"));
                EngineStartup.ValidateCheckpoint(engine,model,config.RootElement,quantization:quant.RootElement);
            }
        }
        async Task ValidateComponents()
        {
            foreach(var folder in weights.Folders.Where(folder=>folder!=""))await ValidateFolder(folder);
        }
        if(weights.Format=="mistral"){await ValidateConfig("params.json",true);await ValidateComponents();return weights with{MaxModelLength=maxModelLength};}
        if(h3==null&&files.Contains("config.json")){await ValidateConfig("config.json",true);await ValidateComponents();return weights with{MaxModelLength=maxModelLength};}
        var prefix=h3?.Prefix??"";
        if(engine!="vLLM-Omni" || !files.Contains(prefix+"model_index.json"))throw new InvalidOperationException(engine=="vLLM-Omni"
            ?"This checkpoint does not publish config.json or a Diffusers model_index.json."
            :"This checkpoint does not publish the config.json required by vLLM.");
        // Diffusers pipelines keep their model configuration in component folders,
        // rather than the root config.json used by Transformers checkpoints.
        using var pipeline=JsonDocument.Parse(await Read(prefix+"model_index.json"));
        var root=pipeline.RootElement;
        h3?.ValidateIndex(root);
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("_class_name",out var name) || name.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
            throw new InvalidOperationException("The Diffusers model_index.json does not identify a pipeline class.");
        EngineStartup.ValidateCheckpoint(engine,model,root);
        foreach(var index in weights.Indexes)EngineStartup.ValidateCheckpoint(engine,model,root,index);
        if(files.Contains(prefix+"hf_quant_config.json"))
        {
            using var quant=JsonDocument.Parse(await Read(prefix+"hf_quant_config.json"));EngineStartup.ValidateCheckpoint(engine,model,root,quantization:quant.RootElement);
        }
        if(h3!=null)
        {
            await ValidateComponents();
            await ValidateFolder(prefix+"video_vae/");
            return weights;
        }
        foreach(var component in root.EnumerateObject())
            if(Regex.IsMatch(component.Name,@"^[A-Za-z0-9_-]+$") && component.Value.ValueKind==JsonValueKind.Array && component.Value.GetArrayLength()==2
                && component.Value[0].ValueKind==JsonValueKind.String && component.Value[1].ValueKind==JsonValueKind.String)
                await ValidateFolder(component.Name+"/");
        return weights;
    }
    public async Task<Recipe> Resolve(ModelSelection selection)
    {
        Engine(selection.Engine);Validate(selection.Model,selection.Revision);
        if(selection.GpuCount!=null&&!MiniMaxH3.Is(selection.Engine,selection.Model))
            throw new InvalidOperationException("This model does not support a GPU count override during selection.");
        if(selection.Engine=="vLLM-Omni" && !(await Search(selection.Model,selection.Engine)).Any(m=>m.Id==selection.Model))throw new InvalidOperationException("Select a model from the upstream vLLM-Omni supported-model list.");
        await gate.WaitAsync();try
        {
            if(selection.Engine=="QEngine")
            {
                if(selection.Variant!="upstream"||selection.NgramPlacement!=null)throw new InvalidOperationException("Select the upstream QEngine checkpoint.");
                var channel=EngineImages.For(selection.Engine,selection.Device=="Auto"?"NVIDIA":selection.Device);
                var options=await Options(selection.Model,selection.Engine,selection.Revision);
                var model=options.QEngine!;
                var gpus=model.SelectCount(await Hardware());
                var source=new HubModel(selection.Model,options.Revision,options.License){QEngine=model};
                string[] command=["--served-name","model"];
                var memory=model.MemoryMiB(gpus);
                var id="model-"+Canonical.Hash(new{source,channel,gpus,memory,command})[..32];
                var title=selection.Model.Split('/')[1];
                return await Save(new(id,title[..Math.Min(80,title.Length)],channel,command,8080,"/health","NVIDIA",gpus,memory,
                    options.License+" · "+selection.Model,Engine:selection.Engine,Hub:source));
            }
            using var metadata=await Metadata(selection.Model,selection.Revision);var data=metadata.RootElement;var license=License(data);
            if(MiniMaxH3.Is(selection.Engine,selection.Model))
            {
                CheckAccess(data);
                if(selection.NgramPlacement!=null)throw new InvalidOperationException("MiniMax H3 does not use an n-gram table.");
                var source=new HubModel(selection.Model,selection.Revision,license);
                var h3=await ValidateH3(source,selection.Variant,data);
                return await Save(h3.CreateRecipe(source,selection.Device,await Hardware(),selection.GpuCount));
            }
            ModelFile[]? files=null;CheckpointWeights? checkpoint=null;long bytes;string variant=selection.Variant;
            if(selection.Engine=="llama.cpp")
            {
                var group=Group(Ggufs(data),variant);if(group.Length==0)throw new InvalidOperationException("Select a published GGUF file.");
                files=group.Select(f=>new ModelFile(Path.GetFileName(FileName(f)),new("https://huggingface.co/"+selection.Model+"/resolve/"+selection.Revision+"/"+string.Join('/',FileName(f).Split('/').Select(Uri.EscapeDataString)),f.GetProperty("lfs").GetProperty("sha256").GetString()!,f.GetProperty("size").GetInt64(),license,selection.Model,selection.Revision))).ToArray();bytes=files.Sum(f=>f.Asset.Bytes);
            }
            else {if(variant!="upstream")throw new InvalidOperationException("Select the upstream checkpoint.");checkpoint=await ValidateCheckpoint(selection.Model,selection.Revision,selection.Engine,data,selection.Engine=="vLLM");bytes=checkpoint.Bytes;}
            var hardware=await Hardware();var vendor=selection.Device=="Auto"?AutoDevice(hardware):selection.Device;
            if(vendor is not ("CPU" or "NVIDIA" or "AMD" or "Intel"))throw new InvalidOperationException("Select a supported execution device.");
            var image=EngineImages.For(selection.Engine,vendor);
            var available=hardware.Where(g=>g.Vendor==vendor && g.Problems.Length==0).ToArray();
            var ngramBytes=checkpoint?.NgramBytes??0;
            var placement=selection.NgramPlacement??(ngramBytes>0?"ram":null);
            if(placement!=null && (ngramBytes==0||placement is not ("ram" or "disk")))
                throw new InvalidOperationException("Choose an available n-gram table placement for this checkpoint.");
            if(placement=="disk"&&!DiskNgrams(vendor))throw new InvalidOperationException("Reading the n-gram table from model files requires NVIDIA CUDA or Intel XPU.");
            // An explicit capacity estimate, not a claim of measured peak memory.
            long totalMiB=(bytes-ngramBytes+1048575)/1048576+2048;int count=0;long minimum=0;
            if(vendor!="CPU")
            {
                if(available.Length==0)throw new InvalidOperationException("No compatible GPU is available.");
                long perGpu=available.Min(g=>g.MemoryMiB)*85/100;
                if(perGpu<=0)throw new InvalidOperationException("Dedicated GPU memory is unavailable. Check the graphics driver and choose a GPU with observed dedicated memory.");
                count=(int)Math.Max(1,(totalMiB+perGpu-1)/perGpu);if(count>available.Length)throw new InvalidOperationException("This checkpoint exceeds the observed GPU capacity. Choose a smaller model or quantization.");
                minimum=(totalMiB+count-1)/count;
            }
            var args=new List<string>();HubModel? hub=null;string? settingsSource=null;
            if(selection.Engine=="llama.cpp")
            {
                args.AddRange(["-m","/models/"+files![0].Name,"--host","0.0.0.0","--port","8080","--ctx-size","4096","--parallel","1","--alias","model"]);
                if(count>0)args.AddRange(["--n-gpu-layers","999"]);
                var sampling=await Sampling(selection.Model);settingsSource=sampling.Source;
                // Import numeric defaults as data. Never execute upstream scripts.
                foreach(var (key,flag) in new[]{("temperature","--temp"),("top_p","--top-p"),("top_k","--top-k"),("min_p","--min-p"),("repetition_penalty","--repeat-penalty"),("presence_penalty","--presence-penalty")})
                    if(sampling.Values.TryGetValue(key,out var n) && double.IsFinite(n) && n>=-1 && n<=1000)args.AddRange([flag,(key=="top_k"?Math.Max(0,n):n).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            }
            else
            {
                hub=new(selection.Model,selection.Revision,license);
                args.AddRange(["serve",selection.Model,"--revision",selection.Revision,"--host","0.0.0.0","--port","8080"]);
                args.AddRange(checkpoint!.Arguments);
                if(selection.Engine=="vLLM")args.AddRange(ModelLaunchSettings.Vllm(selection.Model,count,checkpoint.MaxModelLength));
                else args.Add("--omni");
                if(placement!=null)args.AddRange(["--engram-config",placement=="disk"?ModelLaunchSettings.NgramDiskConfig:ModelLaunchSettings.NgramRamConfig]);
                if(placement=="disk")args.AddRange(["--safetensors-load-strategy","lazy"]);
            }
            var name=selection.Model.Split('/')[1]+(selection.Engine=="llama.cpp"?" · "+Regex.Match(Path.GetFileName(variant),@"(?:IQ|Q|BF|F)[0-9][A-Z0-9_]*").Value:"");if(name.Length>80)name=name[..80];
            var recipe=new Recipe("model-"+Canonical.Hash(new{selection.Model,selection.Revision,variant,vendor,count,args,image,settingsSource})[..32],name,image,args.ToArray(),8080,"/health",vendor,count,minimum,license+" · "+selection.Model,null,"Model",selection.Engine,files,hub,settingsSource);
            return await Save(recipe);
        }finally{gate.Release();}
    }
    async Task<Recipe> Save(Recipe recipe)
    {
        ProfilePolicy.ValidateRecipe(recipe);var selected=Path.Combine(state,"catalog-selected");Directory.CreateDirectory(selected);var path=Path.Combine(selected,recipe.Id+".json");
        if(!File.Exists(path)){var tmp=path+".tmp";await File.WriteAllTextAsync(tmp,JsonSerializer.Serialize(recipe,json));File.Move(tmp,path);}
        return recipe;
    }
}
