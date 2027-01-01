namespace Xur.Domain;

public static class ModelLaunchSettings
{
    public static bool IsTextModel(Recipe recipe)=>recipe.Kind=="Model"&&!recipe.IsTranscription&&recipe.Engine is "llama.cpp" or "vLLM" or "QEngine";
    public const string MiniMaxH3="MiniMaxAI/MiniMax-H3";
    public const string H3DiskConfig="""{"minimax_h3_file_backed_offload":true}""";
    public static string? VideoVariant(Recipe recipe)
    {
        if(recipe.Engine!="vLLM-Omni"||recipe.Hub?.Repository!=MiniMaxH3)return null;
        var index=Array.IndexOf(recipe.Command,"--task-type");
        var task=index<0?null:recipe.Command.ElementAtOrDefault(index+1);
        return task=="fl2va"&&recipe.Command.Contains(H3DiskConfig)?"fl2va-disk":task;
    }
    public const string QwenMtp="lued/Qwen3.8-27B-INT8-W8A16-MTP";
    public const string NgramRamConfig="{\"cpu_offload\":true}";
    public const string NgramDiskConfig="{\"disk_offload\":true}";
    public static string? NgramPlacement(Recipe recipe)
    {
        if(recipe.Engine!="vLLM")return null;
        var index=Array.IndexOf(recipe.Command,"--engram-config");
        return index<0?null:recipe.Command.ElementAtOrDefault(index+1) switch {
            NgramRamConfig=>"ram",NgramDiskConfig=>"disk",_=>null
        };
    }
    public static string[] Vllm(string model,int gpuCount,bool transcription=false)
    {
        // Fit the model's own context to the available KV cache. Transcription
        // uses the decoder limit derived by vLLM from the generation config.
        var args=new List<string>();
        if(!transcription)args.AddRange(["--max-model-len","auto"]);
        args.AddRange(["--tensor-parallel-size",gpuCount.ToString(),"--gpu-memory-utilization","0.85","--served-model-name","model","--max-num-seqs",model==QwenMtp?"1":"16"]);
        if(model==QwenMtp)args.AddRange(["--mamba-cache-mode","align","--no-enable-prefix-caching","--speculative-config","{\"method\":\"mtp\",\"num_speculative_tokens\":3}"]);
        return args.ToArray();
    }
    // Only known generated recipes are migrated. Image, checkpoint revision,
    // allocation and cache identity are retained; runtime fingerprints change.
    public static Recipe RepairSaved(Recipe recipe)
    {
        if(recipe.Kind!="Model")return recipe;
        if(recipe.Engine=="llama.cpp")return ModelContext.RepairDefault(recipe);
        if(recipe.Engine!="vLLM" || recipe.Hub is not {} hub)return recipe;
        // Legacy recipes predate architecture detection. Repair the published
        // checkpoints offline, without changing their pinned Hub revisions.
        if(!recipe.IsTranscription && (string.Equals(hub.Repository,"CohereLabs/cohere-transcribe-2.0-vllm",StringComparison.OrdinalIgnoreCase) ||
            string.Equals(hub.Repository,"CohereLabs/cohere-transcribe-2.0-nano-vllm",StringComparison.OrdinalIgnoreCase)))
            recipe=recipe with {IsTranscription=true};
        return ModelContext.RepairDefault(RepairQwen(recipe));
    }
    internal static Recipe RepairQwen(Recipe recipe)
    {
        if(recipe.Kind!="Model" || recipe.Engine!="vLLM" || recipe.Hub?.Repository!=QwenMtp)return recipe;
        var args=recipe.Command.ToList();
        bool Has(string flag)=>args.Any(a=>a==flag||a.StartsWith(flag+"=",StringComparison.Ordinal));
        if(Has("--max-num-seqs") && Has("--speculative-config"))return recipe;
        void Set(string flag,string? value=null)
        {
            for(var i=args.Count-1;i>=0;i--)
            {
                if(args[i].StartsWith(flag+"=",StringComparison.Ordinal))args.RemoveAt(i);
                else if(args[i]==flag){args.RemoveAt(i);if(value!=null&&i<args.Count&&!args[i].StartsWith("--"))args.RemoveAt(i);}
            }
            args.Add(flag);if(value!=null)args.Add(value);
        }
        Set("--max-num-seqs","1");
        Set("--mamba-cache-mode","align");
        args.RemoveAll(a=>a=="--enable-prefix-caching"||a.StartsWith("--enable-prefix-caching="));
        Set("--no-enable-prefix-caching");
        if(!Has("--speculative-config"))Set("--speculative-config","{\"method\":\"mtp\",\"num_speculative_tokens\":3}");
        return recipe with {Command=args.ToArray()};
    }
}
