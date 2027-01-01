using Xur.Agent;
using Xur.Domain;

static class StationStreamingTests
{
    public static void Run(Action<bool,string> check)
    {
        using(var headless=System.Text.Json.JsonDocument.Parse(StationStreaming.Applications(true,"/safe/xurutil")))
        {
            var prep=headless.RootElement.GetProperty("apps")[0].GetProperty("prep-cmd")[0];
            check(prep.GetProperty("do").GetString()=="/safe/xurutil display moonlight"&&!prep.GetProperty("elevated").GetBoolean(),"Native Moonlight resolution hook runs as the workstation user");
        }
        using(var local=System.Text.Json.JsonDocument.Parse(StationStreaming.Applications(false,"/safe/display.py")))
            check(!local.RootElement.GetProperty("apps")[0].TryGetProperty("prep-cmd",out _),"Streaming never resizes an attached physical monitor automatically");
        const string uuid="GPU-fe86dde8-4ea4-e04c-abee-e30b29c3c79b";
        var gpu=new GpuDevice("0000:c6:00.0","NVIDIA","RTX 3090","nvidia",uuid,24576,["/dev/dri/renderD128"],[],["/dev/dri/card1"],["card1-HDMI-A-1"]);
        var environment=StationStreaming.EncoderEnvironment(gpu);
        check(environment.Contains("--setenv=CUDA_VISIBLE_DEVICES="+uuid),"Sunshine CUDA device zero is scoped to the assigned GPU UUID regardless of runtime index or device minor");
        check(StationStreaming.EncoderEnvironment(gpu with{Cards=["/dev/dri/card3"],Nodes=["/dev/dri/renderD131"]}).SequenceEqual(environment),"DRM renumbering cannot redirect Sunshine's CUDA device selection");
        foreach(var invalid in new[]{"","0","GPU-test",uuid+",GPU-other",uuid+"\nCUDA_VISIBLE_DEVICES=0"})
        {
            var rejected=false;try{StationStreaming.EncoderEnvironment(gpu with{RuntimeId=invalid});}catch(InvalidOperationException){rejected=true;}
            check(rejected,"Missing, ambiguous or malformed streaming GPU UUID is rejected");
        }
        check(StationStreaming.EncoderEnvironment(gpu with{Vendor="AMD",RuntimeId=""}).Length==0,"Non-NVIDIA streaming does not receive a CUDA device selection");
        check(StationStreaming.EncodingHealth(new ProcessResult(1,"-- No entries --\n"),"nvenc") is {Ready:false,Error:null},"No matching startup journal entries means wait, not startup failure");
        check(StationStreaming.EncodingHealth(new ProcessResult(1,"Permission denied"),"nvenc") is {Ready:false,Error:not null},"A journal permission failure remains visible");
        check(StationStreaming.EncodingHealth(new ProcessResult(1,""),"nvenc","core-dump") is {Ready:false,Error:not null},"A crash remains a failure even without encoder log entries");
        check(StationStreaming.EncodingHealth("Couldn't open: /dev/dri/card2: Permission denied\nCouldn't open DRM FD for CUDA device: No such file or directory","nvenc") is {Ready:false,Error:not null},"Recorded headless DRM permission denial fails immediately with a device error");
        const string failure="Error: [h264_nvenc] OpenEncodeSessionEx failed: unsupported device (2): (no details)\nError: Couldn't find any working encoder matching [nvenc]\nInfo: Trying encoder [vulkan]";
        var capture=StationStreaming.EncodingHealth("Unable to initialize capture method\nCouldn't find any working encoder matching [nvenc]","nvenc");
        check(!capture.Ready&&capture.Error?.Contains("could not capture")==true,"Missing virtual output is reported as capture failure instead of an unsupported NVIDIA encoder");
        check(StationStreaming.EncodingHealth(failure,"nvenc") is {Ready:false,Error:not null},"Reported NVENC initialization failure is detected before fallback can become ready");
        check(StationStreaming.EncodingHealth(failure+"\nFound H.264 encoder: h264_vulkan [vulkan]","nvenc") is {Ready:false,Error:not null},"A fallback encoder does not satisfy a workstation's requested NVENC encoder");
        check(StationStreaming.CheckStartup(new(0,failure),"nvenc","success") is {Ready:false,RetryVulkan:true},
            "An unsupported NVENC device allows a separate, explicit Vulkan attempt");
        foreach(var diagnostic in new[]{failure.Replace("unsupported device (2)","out of memory"),failure+"\nUnable to initialize capture method",
            failure+"\nCouldn't open: /dev/dri/card1: Permission denied",failure+"\nFatal: Unable to find display or encoder"})
            check(!StationStreaming.CheckStartup(new(0,diagnostic),"nvenc","success").RetryVulkan,
                "Other encoder, permission and capture failures cannot trigger a Vulkan retry");
        check(!StationStreaming.CheckStartup(new(0,failure),"nvenc","core-dump").RetryVulkan &&
            !StationStreaming.CheckStartup(new(0,failure),"vulkan","success").RetryVulkan &&
            !StationStreaming.CheckStartup(new(0,"OpenEncodeSessionEx failed: unsupported device (2)"),"nvenc","success").RetryVulkan,
            "A crash, a failed retry or an individual codec probe never starts another encoder");
        check(StationStreaming.CheckStartup(new(0,"Found H.264 encoder: h264_vulkan [vulkan]"),"vulkan","success") is {Ready:true,RetryVulkan:false} &&
            !StationStreaming.EncodingHealth("Found H.264 encoder: libx264 [software]","vulkan").Ready,
            "The new invocation must report working H.264 Vulkan hardware encoding");
        check(StationStreaming.EncodingHealth("Found H.264 encoder: h264_vulkan [vulkan]","nvenc") is {Ready:false,Error:not null},"An unexpected encoder is rejected even without the preceding failure log");
        const string warnings="Error: Failed to gain CAP_SYS_ADMIN\nWarning: EGL: context priority set to HIGH but CAP_SYS_NICE capability is missing\n";
        check(StationStreaming.EncodingHealth(warnings+"Found H.264 encoder: h264_nvenc [nvenc]","nvenc") is {Ready:true,Error:null},"Capability warnings alone do not invalidate a successful NVENC startup");
        check(StationStreaming.EncodingHealth("Failed to rotate log file '/dev/null': Permission denied\nFound H.264 encoder: h264_nvenc [nvenc]","nvenc") is {Ready:true,Error:null},"Discarding Sunshine's duplicate file log preserves successful encoder readiness");
        check(StationStreaming.EncodingHealth("OpenEncodeSessionEx failed: unsupported device (2)","nvenc") is {Ready:false,Error:null},"A single codec probe failure waits for the encoder's final result");
        check(StationStreaming.EncodingHealth("OpenEncodeSessionEx failed: unsupported device (2)\nFound H.264 encoder: h264_nvenc [nvenc]","nvenc") is {Ready:true,Error:null},"Earlier unsuccessful codec probes do not hide a final successful requested encoder");
        check(StationStreaming.EncodingHealth("Found H.264 encoder: libx264 [software]","software") is {Ready:true,Error:null},"The software encoder remains available for a software workstation");
        var workload=new Workload("1","Workstation 1",new("desktop","Desktop","",[],0,"","",0,0,"",Kind:"Workstation"),[gpu.Pci],"");
        var nvidia=StationStreaming.Configuration(workload,gpu,"/var/lib/xur-streaming/1");
        check(nvidia.Contains("encoder = nvenc") && StationStreaming.Configuration(workload,gpu,"/var/lib/xur-streaming/1",useVulkan:true)
            == nvidia.Replace("encoder = nvenc","encoder = vulkan"),"The Vulkan retry preserves the assigned adapter and all other stream settings");
        var amd=StationStreaming.Configuration(workload,gpu with{Vendor="AMD"},"/var/lib/xur-streaming/1");
        check(amd.Contains("\nencoder = \n")&&amd.Contains("adapter_name = /dev/dri/renderD128"),"AMD probes hardware encoders on its assigned render device instead of requiring VAAPI");
        check(StationStreaming.Configuration(workload,gpu with{Vendor="Intel"},"/var/lib/xur-streaming/1").Contains("\nencoder = vaapi\n"),"Intel streaming retains its VAAPI encoder selection");
        foreach(var hardware in new[]{"vaapi","vulkan"})
        {
            check(StationStreaming.EncodingHealth("Found H.264 encoder: h264_"+hardware+" ["+hardware+"]","", "success") is {Ready:true,Error:null},"Automatic AMD selection accepts working hardware encoding through "+hardware);
            check(StationStreaming.EncodingHealth(failure+"\nFound H.264 encoder: h264_"+hardware+" ["+hardware+"]", "") is {Ready:true,Error:null},"An unsuccessful encoder candidate does not hide automatic AMD hardware selection through "+hardware);
        }
        check(StationStreaming.EncodingHealth(failure, "") is {Ready:false,Error:null},"Automatic AMD selection waits while Sunshine probes the next encoder candidate");
        check(StationStreaming.EncodingHealth(failure+"\nFatal: Unable to find display or encoder", "") is {Ready:false,Error:not null},"Automatic AMD selection still rejects a fatal encoder failure");
        check(StationStreaming.EncodingHealth("Couldn't open: /dev/dri/card1: Permission denied\nFound H.264 encoder: h264_vulkan [vulkan]", "") is {Ready:false,Error:not null},"Automatic AMD selection retains device permission failures");
        foreach(var unexpected in new[]{"software","nvenc","unknown"})
            check(StationStreaming.EncodingHealth("Found H.264 encoder: test ["+unexpected+"]","") is {Ready:false,Error:not null},"Automatic AMD selection rejects an unrelated or software encoder: "+unexpected);
        check(StationStreaming.EncodingHealth("Found H.264 encoder: h264_vulkan [vulkan]",null) is {Ready:false,Error:not null},"A missing encoder setting cannot authorize automatic hardware selection");
        foreach(var result in new[]{"core-dump","signal","start-limit-hit","exit-code"})
            check(StationStreaming.EncodingHealth("Found H.264 encoder: h264_nvenc [nvenc]","nvenc",result) is {Ready:false,Error:not null},"A terminated Sunshine invocation cannot remain ready: "+result);
    }
}
