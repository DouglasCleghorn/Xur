using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
namespace Xur.Agent;

public record ModelImageSelection(string Image,bool Recreate,string? Warning=null,bool EnforceEager=false)
{
    public string[] Command(string[] command)=>EnforceEager&&!command.Contains("--enforce-eager")?[..command,"--enforce-eager"]:command;
}

// A tag update does not change an existing container's image. Resolve the pull
// to its actual ID, then replace a stopped container if its image differs or
// its native AMD command still uses the compiled execution mode.
public sealed class ModelImageUpdater(Func<string,string[],int,Task<ProcessResult>>? execute=null,string buildRoot="/var/lib/xur/engine-builds",string sysRoot="/sys")
{
    readonly Func<string,string[],int,Task<ProcessResult>> run=execute??((exe,args,seconds)=>Processes.Run(exe,args,seconds));
    public async Task<ModelImageSelection?> Refresh(Workload workload,RuntimeInstance? instance)
    {
        if(instance?.State=="running")return null;
        var native=workload.Recipe.Engine=="vLLM"&&workload.Recipe.Vendor=="AMD"&&AmdGpuTarget.NeedsNativeVllm(workload.Gpus,sysRoot);
        var reference=native?EngineImages.Image("vllm-rocm-gfx1103"):EngineImages.For(workload.Recipe);
        var resource=native?"Xur.VllmGfx1103":workload.Recipe.Engine=="vLLM-Omni"&&workload.Recipe.Vendor=="Intel"?"Xur.OmniXpu":null;
        var build=resource!=null;
        ProcessResult pulled;
        try{pulled=build?await Build(reference,resource!):await run("podman",["pull","--quiet","--policy=always","--arch=amd64",reference],900);}
        catch(OperationCanceledException){pulled=new(124,"Engine image preparation timed out.");}
        string? warning=null;string image;
        if(pulled.ExitCode==0)image=Identity(pulled.StandardOutput.Split('\n')[0].Trim());
        else
        {
            var log=Redaction.Logs(pulled.Output);log=log[^Math.Min(1800,log.Length)..];
            var cached=await new CachedEngineImages(run).Newest(workload.Recipe,reference);
            if(cached==null && instance!=null)
            {
                // A stopped container retains its last usable image even if its
                // tag was removed.
                var stopped=(await StoppedImage(workload,instance)).Image;
                if(!native || await NativeImage(stopped,reference))cached=stopped;
            }
            var failure=build?"Engine image build failed":"Latest engine image download failed";
            if(cached==null)throw new InvalidOperationException(failure+" for "+reference+" and no cached image is available: "+log);
            image=Identity(cached);
            warning=failure+"; using the newest locally available image "+image+". "+log;
        }
        // Use pull's result, rather than re-reading a shared tag that another
        // simultaneous workload could have updated after our download.
        if(ModelLaunchSettings.NgramPlacement(workload.Recipe) is {} placement)
        {
            // A cached image can predate Engram or its file-backed mode. Check the
            // actual configuration before replacing a stopped engine or loading weights.
            const string probe="""
                import sys
                from vllm.config.engram import EngramConfig
                field = sys.argv[1]
                config = EngramConfig(**{field: True})
                sys.exit(0 if getattr(config, field, False) else 1)
                """;
            var capability=placement=="disk"?"disk_offload":"cpu_offload";
            var result=await run("podman",["run","--rm","--pull=never","--network=none","--cap-drop=ALL","--security-opt=no-new-privileges",
                "--entrypoint","python3",image,"-c",probe,capability],90);
            if(result.ExitCode!=0)
            {
                var log=Redaction.Logs(result.Output);
                throw new InvalidOperationException("The selected vLLM image could not enable n-gram placement ("+capability+"). Check the engine update and retry. "+log[^Math.Min(600,log.Length)..]);
            }
        }
        if(instance==null)return new(image,false,warning,native);
        var previous=await StoppedImage(workload,instance);
        if(previous.Image==image && !previous.MissingDevice &&
            (!native || await StoppedCommand(instance,new ModelImageSelection(image,false,EnforceEager:true).Command(ModelContext.Command(workload)))))
            return new(image,false,warning,native);
        // No force flag: a concurrently started container must not be removed.
        var removed=await run("podman",["rm",instance.InstanceId],20);
        if(removed.ExitCode!=0)throw new InvalidOperationException("Could not replace the stopped engine with its latest image: "+Redaction.Logs(removed.Output));
        return new(image,true,warning,native);
    }
    async Task<ProcessResult> Build(string reference,string resource)
    {
        // A private context and iidfile avoid shared-tag races between starts.
        var context=Path.Combine(buildRoot,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(context);
        try
        {
            using var stream=typeof(ModelImageUpdater).Assembly.GetManifestResourceStream(resource)!;
            using var reader=new StreamReader(stream);var file=Path.Combine(context,"Containerfile");
            await File.WriteAllTextAsync(file,await reader.ReadToEndAsync());var iid=Path.Combine(context,"image.id");
            var result=await run("podman",["build","--pull=always","--arch=amd64","--tag",reference,"--iidfile",iid,"--file",file,context],resource=="Xur.VllmGfx1103"?3600:1800);
            return result.ExitCode==0?new(0,await File.ReadAllTextAsync(iid)):result;
        }
        finally{Directory.Delete(context,true);}
    }
    async Task<bool> NativeImage(string image,string reference)
    {
        var result=await run("podman",["image","inspect",image],15);if(result.ExitCode!=0)return false;
        using var doc=JsonDocument.Parse(result.StandardOutput);var value=doc.RootElement[0];
        return value.GetProperty("Architecture").GetString()=="amd64" && value.GetProperty("Os").GetString()=="linux" && value.TryGetProperty("Config",out var config) && config.TryGetProperty("Labels",out var labels) && labels.ValueKind==JsonValueKind.Object && labels.TryGetProperty("io.xur.engine-image",out var label) && label.GetString()==reference;
    }
    async Task<bool> StoppedCommand(RuntimeInstance instance,string[] expected)
    {
        var result=await run("podman",["container","inspect",instance.InstanceId],20);if(result.ExitCode!=0)return false;
        using var doc=JsonDocument.Parse(result.StandardOutput);var config=doc.RootElement[0].GetProperty("Config");
        return config.TryGetProperty("Cmd",out var cmd) && cmd.ValueKind==JsonValueKind.Array && cmd.EnumerateArray().Select(a=>a.GetString()).SequenceEqual(expected);
    }
    async Task<(string Image,bool MissingDevice)> StoppedImage(Workload workload,RuntimeInstance instance)
    {
        var inspected=await run("podman",["container","inspect",instance.InstanceId],20);
        if(inspected.ExitCode!=0)throw new InvalidOperationException("Could not inspect the stopped engine before updating it.");
        using var doc=JsonDocument.Parse(inspected.StandardOutput);var container=doc.RootElement[0];
        if(container.GetProperty("Id").GetString()!=instance.InstanceId || container.GetProperty("Config").GetProperty("Labels").GetProperty("io.xur.fingerprint").GetString()!=workload.Fingerprint)
            throw new InvalidOperationException("The engine instance changed while checking for updates.");
        if(container.GetProperty("State").GetProperty("Status").GetString()=="running" || container.GetProperty("State").GetProperty("Pid").GetInt32()!=0)
            throw new InvalidOperationException("The engine started outside this operation. Retry after stopping it.");
        // After a driver update Podman can retain the previous device numbers.
        // Recreate only the verified stopped engine so CDI resolves its GPUs again.
        var missing=workload.Recipe.Vendor=="NVIDIA" && workload.Gpus.Length>0 &&
            Regex.IsMatch(inspected.StandardError,@"\bCould not locate device [0-9]+:[0-9]+ on host\b");
        return (Identity(container.GetProperty("Image").GetString()!),missing);
    }
    static string Identity(string image)
    {
        if(Regex.IsMatch(image,@"\A[a-f0-9]{64}\z"))image="sha256:"+image;
        if(!Regex.IsMatch(image,@"\Asha256:[a-f0-9]{64}\z"))throw new InvalidOperationException("The downloaded engine has an invalid image identity.");
        return image;
    }
}
