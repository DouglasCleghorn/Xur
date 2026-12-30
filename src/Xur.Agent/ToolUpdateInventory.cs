using System.Text.Json;
using Xur.Domain;
namespace Xur.Agent;

public sealed class ToolUpdateInventory
{
    readonly Func<string,string[],int,Task<ProcessResult>> run;
    readonly string root;
    readonly bool localHost;
    public ToolUpdateInventory(string? root=null,Func<string,string[],int,Task<ProcessResult>>? run=null)
    {localHost=run==null;this.root=root??AppContext.BaseDirectory;this.run=run??((exe,args,timeout)=>Processes.Run(exe,args,timeout));}
    async Task<ProcessResult> Probe(string command,string[] args,int seconds)
    {
        try{return await run(command,args,seconds);}
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or IOException or OperationCanceledException){return new(127,"");}
    }
    readonly DisplaySnapshot<ToolUpdateInfo[]> snapshot=new(TimeSpan.FromSeconds(15));
    public Task<ToolUpdateInfo[]> Read()=>snapshot.Read(Collect);

    async Task<HashSet<string>?> Images()
    {
        var result=await Probe("podman",["images","--format","json","--no-trunc"],10);
        if(result.ExitCode!=0)return null;
        try
        {
            using var data=JsonDocument.Parse(result.StandardOutput);
            if(data.RootElement.ValueKind!=JsonValueKind.Array)return null;
            HashSet<string> images=new(StringComparer.Ordinal);
            foreach(var item in data.RootElement.EnumerateArray())
            {
                if(item.ValueKind!=JsonValueKind.Object ||
                    !item.TryGetProperty("Names",out var tags) && !item.TryGetProperty("RepoTags",out tags))return null;
                if(tags.ValueKind==JsonValueKind.Null)continue; // Untagged image.
                if(tags.ValueKind!=JsonValueKind.Array)return null;
                foreach(var tag in tags.EnumerateArray())
                    if(tag.ValueKind==JsonValueKind.String)images.Add(tag.GetString()!);
            }
            return images;
        }
        catch(JsonException){return null;}
    }

    static readonly (string Id,string Name,string Package)[] packages=[
        ("tailscale","Tailscale","tailscale"),("podman","Podman","podman"),("plasma","Plasma desktop","plasma-workspace"),
        ("mesa","Mesa","mesa-dri-drivers"),("kernel","Kernel","kernel-core"),("nvidia","NVIDIA driver","nvidia-driver")];

    async Task<ToolUpdateInfo[]> Collect()
    {
        var images=Images();
        var versions=Probe("rpm",["-q","--qf","%{NAME}\\t%{VERSION}-%{RELEASE}\\n",..packages.Select(p=>p.Package)],10);
        var tailscale=Probe("tailscale",["version"],5);
        var result=new List<ToolUpdateInfo>();
        foreach(var (id,name) in new[]{("audio-cpu","audio.cpp · CPU"),("audio-cuda","audio.cpp · NVIDIA"),("audio-vulkan","audio.cpp · Vulkan"),("server","llama.cpp · CPU"),("server-cuda","llama.cpp · NVIDIA"),("server-rocm","llama.cpp · AMD"),("server-vulkan","llama.cpp · Vulkan"),("qengine","QEngine"),("vllm","vLLM"),("vllm-rocm","vLLM · AMD"),("vllm-rocm-gfx1103","vLLM · AMD gfx1103"),("vllm-xpu","vLLM · Intel"),("omni","vLLM-Omni"),("omni-rocm","vLLM-Omni · AMD"),("omni-xpu","vLLM-Omni · Intel")})
        {
            var image=EngineImages.Image(id);
            bool? exists=(await images)?.Contains(image);
            if(exists==null)exists=(await Probe("podman",["image","exists",image],10)).ExitCode switch {0=>true,1=>false,_=>null};
            var description=id=="vllm-rocm-gfx1103"?"Builds the pinned native gfx1103 stack for Radeon 780M before each start, reusing build layers. Running workloads keep their current image.":id=="omni-xpu"?"Builds the pinned Omni XPU image on this host before each start, reusing build layers. Running workloads keep their current image.":id=="omni-rocm"?"Checks the published ROCm release before each start. Running workloads keep their current image.":"Checks upstream for the latest image before each start. Running workloads keep their current image.";
            result.Add(new(id,name,EngineImages.Version(id),"Container start",description,image,exists));
        }
        using var sunshine=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,"streaming-lock.json")));
        result.Add(new("sunshine","Sunshine",sunshine.RootElement.GetProperty("sunshine").GetProperty("version").GetString()!,"Xur","Bundled version. Running streams keep their current runtime until restarted."));
        var rpm=await versions;
        var installed=rpm.StandardOutput.Split('\n').Select(l=>l.Split('\t',2)).Where(f=>f.Length==2&&f[1].Length>0).ToLookup(f=>f[0],f=>f[1]);
        foreach(var (id,name,package) in packages)
        {
            var version=installed.Contains(package)?string.Join(", ",installed[package].Distinct()):
                rpm.ExitCode>0 && rpm.ExitCode<=packages.Length && rpm.StandardError.Length==0?"Not installed":"Unavailable";
            if(id=="kernel")version=localHost && File.Exists("/proc/sys/kernel/osrelease")?File.ReadAllText("/proc/sys/kernel/osrelease").Trim():(await Probe("uname",["-r"],5)).StandardOutput.Trim();
            if(id=="tailscale"){var actual=await tailscale;if(actual.ExitCode==0)version=actual.StandardOutput.Split('\n')[0].Trim();}
            if(id=="nvidia" && localHost && Directory.Exists("/proc/driver/nvidia") && Nvml.Shared.DriverVersion() is {} driver)
                version=driver;
            else if(id=="nvidia" && (!localHost || Directory.Exists("/proc/driver/nvidia"))){var actual=await Probe("nvidia-smi",["--query-gpu=driver_version","--format=csv,noheader,nounits"],5);if(actual.ExitCode==0)version=string.Join(", ",actual.StandardOutput.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(v=>v.Trim()).Distinct());}
            result.Add(new(id,name,version,"OS","Updated with the operating system; a reboot activates the staged deployment."));
        }
        return result.ToArray();
    }
}
