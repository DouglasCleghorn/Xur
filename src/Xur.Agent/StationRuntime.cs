using Xur.Domain;
namespace Xur.Agent;

// Each workstation has its own logind seat and Unix user. User-manager children
// inherit the selected GPU and peripheral boundary.
public sealed class StationRuntime(DisplayConsoles? consoles=null)
{
    static string Unit(Workload w)=>"xur-station-"+w.Id+".service";
    readonly StationAccounts accounts=new();
    static string User(Workload w)=>StationAccounts.Username(w);
    static async Task<string> Run(string command,string[] args,int timeout=30)
    {
        var r=await Processes.Run(command,args,timeout);
        if(r.ExitCode!=0)throw new InvalidOperationException(Redaction.Logs(command+": "+r.Output));
        return r.Output.Trim();
    }
    public Task<RuntimeInstance?> Inspect(Workload w)=>SeatSession.Inspect(w,Unit(w));
    public async Task<RuntimeInstance> Start(Workload w,GpuDevice gpu)
    {
        if(!File.Exists("/usr/bin/startplasma-wayland"))throw new InvalidOperationException("The installed OS does not contain the Plasma workstation runtime.");
        var existing=await Inspect(w);
        if(existing?.State=="running"&&!StationSeats.Registered(w.Id))throw new InvalidOperationException("Reload the profile to move this existing desktop to its dedicated workstation seat.");
        var headless=gpu.Displays is not {Length:>0};
        var user=User(w);var home="/var/home/"+user;
        if(existing?.State!="running")
        {
            var units=new StationUnits();
            await units.Retire("xur-stream-"+w.Id+".service",stopActive:true);
            await units.Retire(StationVirtualDisplay.Unit(w.Id),stopActive:true);
            await units.Retire(Unit(w));
            if(consoles!=null)await consoles.Release(gpu.Pci);
            var account=await SeatSession.PrepareAccount(w);home=account.Home;
            await SeatSession.Acquire(w,gpu,account);
            var uid=account.Uid;
            // Write user configuration as that user, so symlinks in their home
            // cannot turn a profile change into privileged file writes.
            await Run("runuser",["-u",user,"--","/bin/bash","-c",UserConfiguration,"xur",home,gpu.Cards![0],headless?"headless":"local",string.Join("\n",StationGraphics.LaunchEnvironment(gpu)),StationSeats.Seat(w.Id),TimezoneSettings.StationEnvironment]);
            await StationProfileSwitcher.Prepare(user,home);
            await StationPower.Apply(user,headless);
            await Run("restorecon",["-RF",home]);
            // Register the current bundle's helper before KWin starts reading
            // desktop permissions, including the first load after an update.
            if(headless)await StationVirtualDisplay.Prepare(user);
            await Run("systemctl",["daemon-reload"]);
            await Processes.Run("systemctl",["reset-failed",Unit(w)],10);
            await Run("systemd-run",SessionArguments(w,gpu,uid,home));
        }
        if(existing?.State=="running")await StationPower.Apply(user,headless);
        var retriedShell=false;
        for(var n=0;n<90;n++)
        {
            var instance=await Inspect(w);
            if(instance?.State!="running")throw new InvalidOperationException("The workstation exited. Open its logs for details.");
            var identity=HostAccount.Require(user);
            var processes=identity.SessionProcesses();
            if(headless && processes.Contains("kwin_wayland"))
            {
                if(!await StationVirtualDisplay.TryStart(w.Id,user,identity.Uid.ToString())){await Task.Delay(1000);continue;}
                if(!retriedShell && !processes.Contains("plasmashell"))
                    retriedShell=await RetryFailedShell(user,identity.Uid);
            }
            if(processes.Contains("plasmashell") && processes.Contains("kwin_wayland") && !processes.Contains("ksplashqml"))
            {
                await StationStreaming.Start(w,gpu);
                return instance;
            }
            await Task.Delay(1000);
        }
        throw new InvalidOperationException("The desktop did not become ready. Open its logs, then resume or stop it.");
    }

    // On first login Plasma can exhaust its restart limit trying to place a
    // panel before KWin has an output. Retry once after the virtual monitor is ready.
    internal static async Task<bool> RetryFailedShell(string user,uint uid,Func<string,string[],int,Task<ProcessResult>>? runner=null)
    {
        Task<ProcessResult> Shell(string action)
        {
            string[] args=["-u",user,"--","env","XDG_RUNTIME_DIR=/run/user/"+uid,"DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/"+uid+"/bus",
                "systemctl","--user",action,"plasma-plasmashell.service"];
            return runner!=null?runner("runuser",args,10):Processes.Run("runuser",args,10);
        }
        if((await Shell("is-failed")).ExitCode!=0)return false;
        if((await Shell("reset-failed")).ExitCode!=0 || (await Shell("start")).ExitCode!=0)
            throw new InvalidOperationException("Plasma could not start on the virtual display. Open the workstation logs and retry.");
        return true;
    }
    public async Task Stop(Workload w)
    {
        var user=User(w);StationAccounts.ValidateForStop(w);
        await StationStreaming.Stop(w.Id);
        await StationVirtualDisplay.Stop(w.Id);
        await Processes.Run("systemctl",["stop",Unit(w)],45);
        if(!await SeatSession.Release(w))
        {
            // A retry may still have a verified disposable account to remove.
            await accounts.RemoveTemporary(w);
            return;
        }
        const string legacy="/etc/plasmalogin.conf.d/90-xur-workstation.conf";
        if(File.Exists(legacy)&&File.ReadAllText(legacy).Contains("User="+user+"\n"))FileCleanup.DeleteIfPresent(legacy);
        await Run("runuser",["-u",user,"--","/bin/bash","-c","rm -f -- \"$HOME/.config/systemd/user/plasma-kwin_wayland.service.d/90-xur-headless.conf\" \"$HOME/.config/environment.d/90-xur-gpu.conf\""]);
        await accounts.RemoveTemporary(w);

    }
    public static string[] SessionArguments(Workload w,GpuDevice gpu,int uid,string home)=>[
        "--unit="+Unit(w),"--collect","--property=Type=exec","--property=User="+User(w),
        "--property=PAMName=login","--property=Slice=user-"+uid+".slice","--property=KillMode=control-group","--property=TimeoutStopSec=30",
        "--setenv=LANG=C.UTF-8","--setenv="+TimezoneSettings.StationEnvironment,"--setenv=HOME="+home,
        "--setenv=XDG_SEAT="+StationSeats.Seat(w.Id),"--setenv=XDG_SESSION_TYPE=wayland","--setenv=XDG_SESSION_CLASS=user",
        "--setenv=XDG_CURRENT_DESKTOP=KDE","--setenv=QT_QPA_PLATFORM=wayland","--setenv=XDG_RUNTIME_DIR=/run/user/"+uid,
        "--setenv=DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/"+uid+"/bus","--setenv=KWIN_DRM_DEVICES="+gpu.Cards![0],"/usr/bin/startplasma-wayland"];
    internal const string UserConfiguration="""
        set -eu
        umask 077
        mkdir -p "$1/.config/autostart" "$1/.config/environment.d"
        for app in bazzite-portal steam bazzite-announcement; do
          if ! test -e "$1/.config/autostart/$app.desktop"; then
            printf '[Desktop Entry]\nType=Application\nName=%s\nHidden=true\n' "$app" > "$1/.config/autostart/$app.desktop"
          fi
        done
        mkdir -p "$1/.config/systemd/user/plasma-kwin_wayland.service.d"
        if [ "$3" = headless ]; then
          printf '[Service]\nExecStart=\nExecStart=/usr/bin/kwin_wayland_wrapper --xwayland --drm --no-lockscreen\n' > "$1/.config/systemd/user/plasma-kwin_wayland.service.d/90-xur-headless.conf"
        else
          rm -f "$1/.config/systemd/user/plasma-kwin_wayland.service.d/90-xur-headless.conf"
        fi
        printf '%s\nKWIN_DRM_DEVICES=%s\nXDG_SEAT=%s\n' "$6" "$2" "$5" > "$1/.config/environment.d/90-xur-gpu.conf"
        printf '%s\n' "$4" >> "$1/.config/environment.d/90-xur-gpu.conf"
        printf '[Daemon]\nAutolock=false\nLockOnResume=false\n' > "$1/.config/kscreenlockerrc"
        """;
    public async Task<string> Logs(Workload w)=> (await Processes.Run("journalctl",["--no-pager","-n","200","-u",Unit(w),"-u","xur-stream-"+w.Id+".service","-u",StationVirtualDisplay.Unit(w.Id)],10)).Output;
}
