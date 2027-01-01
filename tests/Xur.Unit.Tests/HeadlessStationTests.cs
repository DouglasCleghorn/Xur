using Xur.Domain;
using System.Reflection;
using Xur.Agent;
static class HeadlessStationTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var actions=new List<string>();
        bool failed=false;
        Task<ProcessResult> Shell(string exe,string[] args,int seconds)
        {
            if(exe!="runuser" || args[1]!="alex" || !args.Contains("XDG_RUNTIME_DIR=/run/user/1000") ||
                args[^1]!="plasma-plasmashell.service" || args[^3]!="--user")throw new Exception("Unexpected shell recovery");
            actions.Add(args[^2]);
            return Task.FromResult(new ProcessResult(args[^2]=="is-failed" && !failed?1:0,""));
        }
        check(!await StationRuntime.RetryFailedShell("alex",1000,Shell) && actions.SequenceEqual(["is-failed"]),
            "An initializing Plasma shell is left alone");
        failed=true;actions.Clear();
        check(await StationRuntime.RetryFailedShell("alex",1000,Shell) && actions.SequenceEqual(["is-failed","reset-failed","start"]),
            "A failed shell can start after the headless output becomes available without restarting the desktop");
        var home=Path.Combine(Path.GetTempPath(),"xur-headless-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(home);
        var script=(string)typeof(StationRuntime).GetField("UserConfiguration",BindingFlags.NonPublic|BindingFlags.Static)!.GetRawConstantValue()!;
        try
        {
            var result=await Processes.Run("bash",["-c",script,"xur",home,"/dev/dri/card7","headless","VK_LOADER_DRIVERS_SELECT=*nvidia*","seat-xur-test","TZ=America/Denver"],10);
            var directory=home+"/.config/systemd/user/plasma-kwin_wayland.service.d";
            var file=directory+"/90-xur-headless.conf";
            check(result.ExitCode==0 && File.ReadAllText(file).Contains("--drm") && !File.ReadAllText(file).Contains("--virtual"),"Headless desktop retains KWin DRM/libinput instead of the inputless virtual backend");
            check(File.ReadAllText(home+"/.config/environment.d/90-xur-gpu.conf").Contains("KWIN_DRM_DEVICES=/dev/dri/card7"),"Headless desktop stays on its assigned GPU");
            check(File.ReadAllLines(home+"/.config/environment.d/90-xur-gpu.conf").Contains("TZ=America/Denver"),"Headless desktop publishes a named timezone for Steam and other ICU apps");
            File.WriteAllText(directory+"/user.conf","# unrelated settings");
            result=await Processes.Run("bash",["-c",script,"xur",home,"/dev/dri/card7","local","","seat-xur-test","TZ=Asia/Kolkata"],10);
            check(result.ExitCode==0 && !File.Exists(file) && File.Exists(directory+"/user.conf"),"Returning to local display removes only Xur's headless override");
            check(File.ReadAllLines(home+"/.config/environment.d/90-xur-gpu.conf").Contains("TZ=Asia/Kolkata")&&!File.ReadAllText(home+"/.config/environment.d/90-xur-gpu.conf").Contains("America/Denver"),"Reload replaces the desktop's previous timezone with the current selection");
        }
        finally {Directory.Delete(home,true);}
    }
}
