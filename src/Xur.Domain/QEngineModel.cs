using System.Text.RegularExpressions;

namespace Xur.Domain;

// Save the selected catalog's launch settings with the Hub revision. Index i
// holds the minimum MiB per GPU for i+1 cards. Zero marks an unsupported count.
public sealed record QEngineModel(string Layout,int PreferredGpus,long[] MemoryByCount)
{
    public string? Subdirectory {get;init;}
    public string[] Include {get;init;}=[];
    public string[] Exclude {get;init;}=[];
    public int MinGpus=>Array.FindIndex(MemoryByCount,m=>m>0)+1;
    public int MaxGpus=>MemoryByCount.Length;
    public long MemoryMiB(int count)=>count>0&&count<=MaxGpus?MemoryByCount[count-1]:0;

    // The setup wizard lists a subset of Linux GPU configurations. Preserve
    // the additional supported allocations and legacy recipes for these
    // particular checkpoints. Catalog discovery never depends on this table.
    // https://github.com/bpx03/QEngine/blob/main/docs/hardware.md
    static QEngineModel Linux(string layout,int preferred,params int[] cardGB)=>
        new(layout,preferred,cardGB.Select(gb=>gb*1_000_000_000L/1048576).ToArray());
    public static QEngineModel? LinuxProfile(string repository)=>repository switch
    {
        "RedHatAI/Qwen3.8-27B-INT4"=>Linux("27b",2,24,12,8,8),
        "bpx03/Qwen3.8-27B-INT8-QEngine"=>Linux("27b",3,0,16,12,12),
        "bpx03/Qwen3.8-Flash-Next-QEngine"=>Linux("flash",2,[0,..Enumerable.Repeat(8,15)]),
        "bpx03/GLM-5.3-Flash-INT4-QEngine"=>Linux("glm",3,0,24,24,24),
        "mistralai/NemoChonk-Nano-95B-A7B-Preview"=>Linux("mistral",1,24,24,24,16),
        "meta-models/Muse-Glimmer-1.5-30B-INT4"=>Linux("glimmer",1,16,16,16),
        "openai/gpt-oss-120b"=>Linux("gpt-oss",3,0,0,24) with{Exclude=["original/*","metal/*"]},
        "thinkingmachines/Inkling-2-Mini"=>Linux("inkling",1,24,24),
        "bpx03/Qwen4-35B-A3B-INT6-DenseINT8-QEngine"=>Linux("qwen4",2,0,8) with{Exclude=["qengine-assets/*"]},
        "bpx03/Qwen4-35B-A3B-INT4-DenseINT4-QEngine" or "bpx03/Qwen4-35B-A3B-INT4-DenseINT8-QEngine" or
        "bpx03/Qwen4-35B-A3B-KF4-DenseINT8-QEngine"=>Linux("qwen4",1,8,8,8) with{Exclude=["qengine-assets/*"]},
        "bpx03/DeepSeek-V4.1-Flash-1214-UD-IQ2_XXS-QEngine"=>Linux("deepseek",3,0,24,16,16) with{Subdirectory="UD-IQ2_XXS"},
        _=>null
    };

    public static QEngineModel For(HubModel hub)=>hub.QEngine??LinuxProfile(hub.Repository)
        ??throw new InvalidOperationException("Select this QEngine model again to save its launch settings.");

    public static bool SafePath(string path,bool pattern=false)=>path.Length is >0 and <=256&&path[0]!='-'&&
        path.Split('/').All(part=>part is not ("" or "." or "..")&&Regex.IsMatch(part,pattern?@"\A[a-zA-Z0-9_. *?-]+\z":@"\A[a-zA-Z0-9_. -]+\z"));

    public int SelectCount(GpuDevice[] devices)
    {
        var available=devices.Where(g=>g.Vendor=="NVIDIA"&&g.Problems.Length==0).ToArray();
        foreach(int count in Enumerable.Range(1,MaxGpus).OrderBy(n=>Math.Abs(n-PreferredGpus)))
            if(MemoryMiB(count)>0&&available.Count(g=>g.MemoryMiB>=MemoryMiB(count))>=count)return count;
        throw new InvalidOperationException("No compatible NVIDIA GPU allocation is available. Check the GPU count and per-card memory for this QEngine model.");
    }

    public void Validate(string vendor,int count)
    {
        if(vendor!="NVIDIA"||count>16||MemoryMiB(count)<=0)
            throw new InvalidOperationException("Select a supported number of NVIDIA GPUs for this QEngine model.");
        if(MaxGpus>16||Subdirectory!=null&&!SafePath(Subdirectory)||Include.Length+Exclude.Length>128||
            Include.Concat(Exclude).Any(p=>!SafePath(p,true)))
            throw new InvalidOperationException("Invalid QEngine checkpoint settings.");
    }
}
