using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;

namespace Xur.Agent;

// Omni uses the native task directories, even when the repository root also
// advertises a modular Diffusers pipeline with another copy of the weights.
internal sealed record MiniMaxH3(string TaskType,string Prefix,Dictionary<string,long> Files,long Bytes,bool FromDisk)
{
    public const string Repository=ModelLaunchSettings.MiniMaxH3;
    public static bool Is(string engine,string? model)=>engine=="vLLM-Omni"&&model==Repository;

    static readonly (string TaskType,string Prefix,string Name)[] partitions=[
        ("fl2va","FL2VA/","FL2VA · Text or keyframes"),
        ("ref2va","Ref2VA/","Ref2VA · Mixed references")
    ];

    public static ModelVariant[] Variants(JsonElement metadata,string revision)
    {
        var names=metadata.GetProperty("siblings").EnumerateArray().Select(f=>f.GetProperty("rfilename").GetString()).ToHashSet();
        var variants=new List<ModelVariant>();
        foreach(var p in partitions.Where(p=>names.Contains(p.Prefix+"model_index.json")))
        {
            var bytes=Read(metadata,revision,p.TaskType).Bytes;
            variants.Add(new(p.TaskType,p.Name,bytes));
            if(p.TaskType=="fl2va")variants.Add(new("fl2va-disk","FL2VA from disk · Text or keyframes",bytes));
        }
        if(variants.Count==0)throw new InvalidOperationException("MiniMax H3 is missing both FL2VA and Ref2VA checkpoints.");
        return variants.ToArray();
    }

    public static MiniMaxH3 Read(JsonElement metadata,string revision,string variant)
    {
        var fromDisk=variant=="fl2va-disk";
        var partition=partitions.SingleOrDefault(p=>p.TaskType==(fromDisk?"fl2va":variant));
        if(partition.Prefix==null)throw new InvalidOperationException("Select FL2VA or Ref2VA for MiniMax H3.");
        if(!metadata.TryGetProperty("id",out var id)||id.GetString()!=Repository||
            !metadata.TryGetProperty("sha",out var sha)||sha.GetString()!=revision)
            throw new InvalidOperationException("MiniMax H3 metadata does not match the selected repository revision.");
        var files=new Dictionary<string,long>(StringComparer.Ordinal);
        long bytes=0;
        foreach(var file in metadata.GetProperty("siblings").EnumerateArray())
        {
            var name=file.GetProperty("rfilename").GetString()!;
            if(!name.StartsWith(partition.Prefix,StringComparison.Ordinal))continue;
            if(name.Split('/').Any(s=>s is "." or ".."||!Regex.IsMatch(s,@"\A[a-zA-Z0-9_.-]+\z"))||files.ContainsKey(name))
                throw new InvalidOperationException("Invalid MiniMax H3 checkpoint file path.");
            if(!file.TryGetProperty("size",out var size)||size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out var n)||n<=0||n>long.MaxValue-bytes)
                throw new InvalidOperationException("Invalid MiniMax H3 checkpoint file size for "+name+".");
            files.Add(name,n);
            bytes+=n;
        }
        return new(partition.TaskType,partition.Prefix,files,bytes,fromDisk);
    }

    public string[] WeightFolders=>[Prefix+"transformer/",Prefix+"text_encoder/",Prefix+"audio_vae/",Prefix+"video_vae/source/"];

    public void ValidateLayout()
    {
        foreach(var path in new[]{"model_index.json","transformer/config.json","transformer/model.safetensors.index.json",
            "text_encoder/config.json","text_encoder/model.safetensors.index.json","tokenizer/tokenizer.json","processor/preprocessor_config.json",
            "audio_vae/config.json","audio_vae/model.safetensors","audio_vae/minimax_h3_audio_vae.py",
            "video_vae/config.json","video_vae/minimax_h3_video_vae.py","video_vae/source/config.json","video_vae/source/model.safetensors"})
            if(!Files.ContainsKey(Prefix+path))throw new InvalidOperationException("MiniMax H3 is missing "+Prefix+path+".");
    }

    public void ValidateIndex(JsonElement index)
    {
        if(index.ValueKind!=JsonValueKind.Object||!index.TryGetProperty("_class_name",out var name)||name.GetString()!="MiniMaxH3Pipeline"||
            !index.TryGetProperty("_minimax_h3",out var info)||info.ValueKind!=JsonValueKind.Object||
            !info.TryGetProperty("partition",out var partition)||partition.GetString()!=TaskType)
            throw new InvalidOperationException("The MiniMax H3 pipeline does not match the selected "+Prefix.TrimEnd('/')+" checkpoint.");
    }

    // https://github.com/vllm-project/vllm-omni/blob/main/recipes/MiniMaxAI/MiniMax-H3.md
    // A partition's disk size is not its VRAM requirement with layer offload.
    // Allow for driver reservations on nominal 24 and 32 GiB cards.
    const int DiskMiB=16*1024-256,Small=24*1024-256,Large=32*1024-256;
    public Recipe CreateRecipe(HubModel hub,string device,GpuDevice[] hardware)
    {
        int Cards(string vendor,long minimum)=>hardware.Count(g=>g.Problems.Length==0&&g.Vendor==vendor&&g.MemoryMiB>=minimum);
        // Apply the catalog's normal 2 GiB overhead and 85% budget when
        // screening for a single card that can keep all components resident.
        var totalMiB=(Bytes-1)/1048576+1+2048;
        var resident=(totalMiB*100+84)/85;
        var vendor=device;
        if(device=="Auto")vendor=FromDisk||Cards("NVIDIA",resident)>0||Cards("AMD",resident)==0?"NVIDIA":"AMD";
        if(vendor is not ("NVIDIA" or "AMD"))throw new InvalidOperationException("MiniMax H3 video requires NVIDIA CUDA or AMD ROCm.");
        var count=1;
        long memory=resident;
        var args=new List<string>{"serve","/app/models/snapshots/"+hub.Revision+"/"+Prefix.TrimEnd('/'),
            "--omni","--host","0.0.0.0","--port","8080","--served-model-name",Repository,
            "--trust-remote-code","--task-type",TaskType};
        if(FromDisk)
        {
            if(vendor!="NVIDIA"||Cards(vendor,DiskMiB)==0)
                throw new InvalidOperationException("MiniMax H3 from disk needs one NVIDIA GPU with at least 16 GiB.");
            memory=DiskMiB;
            args.AddRange(["--num-gpus","1","--additional-config",ModelLaunchSettings.H3DiskConfig,
                "--vae-use-tiling","--enforce-eager","--diffusion-attention-backend","FLASH_ATTN"]);
        }
        else if(Cards(vendor,resident)>0)
        {
            args.AddRange(["--num-gpus","1","--diffusion-attention-backend","FLASH_ATTN"]);
        }
        else if(vendor=="NVIDIA"&&Cards(vendor,Small)>=2)
        {
            count=2;
            memory=Cards(vendor,Large)>=2?Large:Small;
            args.AddRange(["--num-gpus","2","--tensor-parallel-size","2","--usp","1","--ring","1",
                "--text-encoder-tp-size","2","--vae-patch-parallel-size","2","--vae-parallel-mode","tile","--vae-use-tiling",
                "--enable-distributed-layerwise-offload","--dlo-no-use-allgather","--dlo-resident-layers",memory==Large?"20":"12",
                "--enforce-eager","--diffusion-attention-backend","CUDNN_ATTN"]);
        }
        else if(vendor=="NVIDIA"&&Cards(vendor,Small)==1)
        {
            memory=Small;
            args.AddRange(["--num-gpus","1","--diffusion-offload-config","""{"mode":"layer","components":["dit","text_encoder"]}""",
                "--vae-use-tiling","--enforce-eager","--diffusion-attention-backend","FLASH_ATTN"]);
        }
        else throw new InvalidOperationException("MiniMax H3 needs a 24 GiB NVIDIA GPU or an AMD Instinct GPU with room for the full checkpoint. For a 16 GiB NVIDIA GPU, choose FL2VA from disk.");
        var image=EngineImages.For("vLLM-Omni",vendor);
        var id="model-"+Canonical.Hash(new{hub,image,args,vendor,count,memory})[..32];
        return new(id,"MiniMax-H3 · "+Prefix.TrimEnd('/')+(FromDisk?" from disk":""),image,args.ToArray(),8080,"/health",vendor,count,memory,
            hub.License+" · "+Repository,Engine:"vLLM-Omni",Hub:hub);
    }

    public void CheckHostMemory(Recipe recipe,long available)
    {
        // The two-rank recipe keeps the shards in pinned host memory. A
        // single rank with layer offload needs at least the checkpoint itself.
        var minimum=recipe.GpuCount==2?200L<<30:recipe.Command.Contains("--diffusion-offload-config")?Bytes:0;
        if(available<minimum)
            throw new InvalidOperationException($"MiniMax H3 needs at least {Math.Ceiling(minimum/(double)(1L<<30))} GiB of available system RAM for this offload mode. Free memory or select FL2VA from disk for text and keyframe requests.");
    }

    public string[] DownloadArguments(Recipe recipe,string image,DataStorage storage,HuggingFaceCredentials credentials)=>
        HubSnapshot.DownloadArguments(recipe,image,storage,credentials,[Prefix+"*"],[]);

    public static string[] ServerArguments(Recipe recipe,DataStorage storage,string[] sharedVolumes)=>
        ["--volume",storage.ModelVolume(HubSnapshot.Repository(recipe,storage),"/app/models"),
         ..sharedVolumes.SelectMany(volume=>new[]{"--volume",volume}),
         "--env","HF_HUB_OFFLINE=1","--env","VLLM_WORKER_MULTIPROC_METHOD=spawn","--env","VLLM_OMNI_VIDEO_SYNC_TIMEOUT=14400"];
}
