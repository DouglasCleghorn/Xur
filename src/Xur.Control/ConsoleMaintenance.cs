using System.Net.Http.Json;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public record ConsoleOption(char Key,string Label,bool Enabled=true,string? Command=null)
{
    public string Display => Label+(Enabled ? "" : " (unavailable)");
}
public record ConsoleScreen(string Id,string Title,string Body,ConsoleOption[] Options,string? InputValue=null,bool Secret=false,string? InputLabel=null,string InputAction="Save");

// Shared by the physical/serial console and the interactive `xur` command.
public sealed class ConsoleMaintenance(HttpClient client,bool installer=false,bool local=false,HttpClient? setupClient=null)
{
    readonly SemaphoreSlim gate=new(1,1);
    readonly ConsoleNetwork network=new(client,local,overview:local?null:LocalConsole.NetworkText);
    readonly ConsoleComputerName computerName=new(client,local);
    readonly ConsoleSetup setup=new(setupClient??client,installer);
    readonly ConsoleProfiles profiles=new(setupClient??client);
    readonly ConsoleThinClients thinClients=new(setupClient??client);
    public bool StartingClient=>view=="thin-clients" && thinClients.Starting;
    public static string? RootView(char key)=>key switch
    {
        'c'=>"thin-clients",'f'=>"profiles",'a'=>"network-login",'s'=>"system",
        'j'=>"network",'i'=>"setup",'w'=>"power",_=>null
    };
    readonly ConsoleDisplays displays=new(client,local);
    readonly ConsoleUpdateSchedule schedule=new(client,local);
    public string ProfileTrigger {get=>profiles.Trigger;set=>profiles.Trigger=value;}
    string view="updates",notice="",power="",returnView="power";
    string entry="",hardware="";
    ApplicationUpdateStatus? application;
    OsUpdateStatus? os;
    UpdateAllStatus? all;
    bool Busy => all?.Busy==true || application?.Busy==true || os?.Busy==true;
    bool Ready => !installer && all!=null && application!=null && os!=null && !Busy;
    bool RebootRequired => os?.ReadyToReboot==true;
    public bool Closed {get;private set;}

    public ConsoleScreen Screen
    {
        get
        {
            if(view=="computer-name")return computerName.Screen;
            if(view=="setup")return setup.Screen;
            if(view=="network")return network.Screen;
            if(view=="system")return new("system","System","Server: "+Environment.MachineName,
                [new('u',"Updates"),new('m',"Server name"),new('h',"Hardware"),new('l',"Logs",Command:"logs"),new('0',"Back to menu")]);
            if(view=="hardware")return new("hardware","Hardware",hardware,[new('0',"Back to System")]);
            if(view=="profiles")return profiles.Screen;
            if(view=="thin-clients")return thinClients.Screen;
            if(view=="displays")return displays.Screen;
            if(view=="schedule")return schedule.Screen;
            var options=new List<ConsoleOption>();string title,body;
            switch(view)
            {
                case "power":
                    title="Power";body="Rebooting or shutting down stops all running workstations and AI services.";
                    if(Busy)body+="\nWait for the current update to finish.";
                    options.AddRange([new('r',"Reboot",!Busy),new('s',"Shut down",!Busy),new('0',"Back to menu")]);
                    options.Insert(installer?2:0,new('d',installer?"Display power / CEC screen off":"Display power (CEC)"));
                    break;
                case "confirm":
                    title=power=="reboot" ? "Confirm reboot" : "Confirm shut down";
                    body="All running workstations and AI services will stop. Unsaved work may be lost.";
                    if(Busy)body+="\nWait for the current update to finish.";
                    options.AddRange([new('0',"Cancel"),new('y',power=="reboot"?"Reboot now":"Shut down now",!Busy)]);
                    break;
                case "application":
                    title="Xur updates";
                    body=application==null ? "Could not load Xur update status. Refresh to retry." :
                        $"Installed: {application.Current.Version}\nAvailable: {application.Available?.Version ?? "Not checked / unavailable"}\nChannel: {Channel}\nServer: {application.Server}\n"+
                        $"{application.Operation?.Stage ?? "Idle"}: {application.Operation?.Message}\nThe manager briefly reconnects during activation.";
                    options.AddRange([new('e',"Check for updates",Ready && application?.Server.Length>0),
                        new('f',"Update Xur",Ready && application?.Available!=null && application.Available.Id!=application.Current.Id)]);
                    if(application?.Previous!=null)options.Add(new('g',"Roll back Xur",Ready));
                    options.AddRange([new('v',"Refresh status"),new('0',"Back to updates")]);
                    break;
                case "os":
                    title="OS updates";
                    body=os==null ? "Could not load OS update status. Refresh to retry." :
                        $"Installed: {os.InstalledVersion}\nAvailable: {os.Available?.Version ?? "Not checked / unavailable"}\n"+
                        $"Pending: {(os.RollbackQueued ? os.Previous?.Version : os.Pending?.Version) ?? "None"}\n"+
                        $"Automatic updates: {(os.Automatic?"On":"Paused")}\n{os.Operation?.Stage ?? "Idle"}: {os.Operation?.Message}";
                    if(os?.Problem is {} problem)body+="\n"+problem;
                    var verified=os is {Current:not null,Problem:null,Pending:null,RollbackQueued:false};
                    options.AddRange([new('c',"Check for updates",Ready && verified),
                        new('d',"Update OS",Ready && verified && !RebootRequired && os?.Available!=null && os.Available.Digest!=os.Current?.Digest),
                        new('a',os?.Automatic==true?"Pause automatic updates":"Enable automatic updates",Ready)]);
                    options.Add(new('l',"Set automatic update schedule",os!=null));
                    if(os?.Schedule is {} timing)body+=$"\nSchedule: {timing.Time} · {os.Timezone}\nAdvance notice: {timing.WarningMinutes} minutes";
                    if(RebootRequired)options.Add(new('r',"Reboot to finish",Ready));
                    if(os?.Previous!=null && !RebootRequired)options.Add(new('b',"Roll back OS",Ready && verified));
                    options.AddRange([new('v',"Refresh status"),new('0',"Back to updates")]);
                    break;
                default:
                    title="Updates";
                    body=installer ? "Updates are available after installation." :
                        $"Xur: {application?.Current.Version ?? "Status unavailable"} · {Channel}\nOS: {os?.InstalledVersion ?? "Status unavailable"}\n"+
                        (RebootRequired?"Reboot required to finish the queued OS change.\n":"")+
                        (all==null?"Update All status unavailable. Refresh to retry.\n":
                            $"Update All: {(all.Busy?"Running":all.Operation?.Stage ?? "Idle")}\n{all.Operation?.Message}\n"+
                            string.Join('\n',all.Operation?.Results.Select(r=>$"{r.Name}: {r.Stage} · {r.Message}") ?? []))+
                        "\nUpdates Xur and the OS; never reboots automatically.\nModel engines check for the latest image when started.";
                    if(!installer)
                    {
                        options.AddRange([new('t',"Update All",Ready),new('h',"Xur application"),new('o',"Operating system")]);
                        if(RebootRequired)options.Add(new('r',"Reboot to finish",Ready));
                        options.Add(new('v',"Refresh status"));
                    }
                    options.Add(new('0',entry=="system"?"Back to System":"Back to menu"));
                    break;
            }
            if(view is "application" or "os" && Busy)body+="\nAn update is running. Actions will be available when it finishes.";
            if(os?.Window is {} window)
            {
                body=Xur.Control.Components.UpdateWindowNotice.Message(window)+"\n\n"+body;
                options.Add(new('k',"Skip this window"));
            }
            if(notice.Length>0)body=notice+"\n\n"+body;
            return new(view,title,LocalConsole.Clean(body),options.ToArray());
        }
    }
    string Channel => application==null?"Channel unavailable":application.Development?"Local build testing":application.Channel;

    public async Task Open(string target,string? parent=null)
    {
        await gate.WaitAsync();try
        {
            entry=parent??target;view=target;Closed=false;notice="";
            if(view=="system")return;
            if(view=="network-login"){view="network";await network.Open(includeLogin:true);return;}
            if(view=="computer-name"){await computerName.Open();return;}
            if(view=="setup"){await setup.Open();return;}
            if(view=="network"){await network.Open();return;}
            if(view=="profiles"){returnView="";await profiles.Open();return;}
            if(view=="thin-clients"){if(installer){Closed=true;return;}await thinClients.Open();return;}
            if(view=="displays"){await displays.Open();return;}
            await ReadStatus();
            if(view=="schedule")schedule.Open(os);
        }finally{gate.Release();}
    }
    public async Task Refresh()
    {
        await gate.WaitAsync();
        try
        {
            if(Closed)return;
            await (view switch
            {
                "computer-name" or "system" or "hardware"=>Task.CompletedTask,
                "setup"=>setup.Refresh(),
                "network"=>network.Refresh(),
                "profiles"=>profiles.Refresh(),
                "thin-clients"=>thinClients.Refresh(),
                "displays"=>displays.Refresh(),
                _=>ReadStatus()
            });
        }
        finally{gate.Release();}
    }
    public async Task Submit(string text){await gate.WaitAsync();try{if(view=="schedule")schedule.Submit(text);else if(view=="setup")await setup.Submit(text);else if(view=="computer-name")await computerName.Submit(text);else if(view=="network")await network.Submit(text);}finally{gate.Release();}}
    async Task ReadStatus()
    {
        if(installer)return;
        var appTask=Read<ApplicationUpdateStatus>("application-updates");
        var osTask=Read<OsUpdateStatus>("updates");
        var allTask=Read<UpdateAllStatus>("update-all");
        await Task.WhenAll(appTask,osTask,allTask);
        application=await appTask;os=await osTask;all=await allTask;
    }
    async Task<T?> Read<T>(string path)
    {
        try{return await client.GetFromJsonAsync<T>((local?"/local/":"/")+path);}
        catch(HttpRequestException){return default;}
        catch(TaskCanceledException){return default;}
        catch(JsonException){return default;}
    }
    public async Task Select(char key)
    {
        await gate.WaitAsync();try
        {
            if(Closed)return;
            if(view=="setup"){await setup.Select(key);Closed=setup.Closed;return;}
            if(view=="computer-name")
            {
                computerName.Select(key);
                if(computerName.Closed && entry=="system")view="system";
                else if(computerName.Closed && entry=="network-login")view="network";
                else Closed=computerName.Closed;
                return;
            }
            if(view=="system")
            {
                switch(key)
                {
                    case '0':Closed=true;break;
                    case 'u':view="updates";notice="";await ReadStatus();break;
                    case 'm':view="computer-name";await computerName.Open();break;
                    case 'h':
                        view="hardware";
                        var details=await Read<Hardware>("hardware");
                        hardware=string.IsNullOrWhiteSpace(details?.Pci)?"Hardware details unavailable. Go back and try again.":LocalConsole.Clean(details.Pci);
                        break;
                }
                return;
            }
            if(view=="hardware"){if(key=='0')view="system";return;}
            if(view=="network"){await network.Select(key);Closed=network.Closed;return;}
            if(view=="profiles")
            {
                await profiles.Select(key);
                if(profiles.Closed && returnView=="thin-clients"){view=returnView;await thinClients.Open();}
                else Closed=profiles.Closed;
                return;
            }
            if(view=="thin-clients")
            {
                if(key=='f' && Screen.Options.Any(o=>o.Key==key && o.Enabled))
                {
                    returnView=view;view="profiles";await profiles.Open("Back to Thin clients");return;
                }
                await thinClients.Select(key);Closed=thinClients.Closed;return;
            }
            if(view=="displays"){await displays.Select(key);if(displays.Closed)view="power";return;}
            if(view=="schedule"){await schedule.Select(key);if(schedule.Closed){view="os";await ReadStatus();}return;}
            var option=Screen.Options.FirstOrDefault(o=>o.Key==key);
            if(option==null)return;
            if(!option.Enabled){notice="Action unavailable. Refresh status or wait for the current update to finish.";return;}
            notice="";
            if(view=="power"&&key=='d'){view="displays";await displays.Open();return;}
            if(key=='0')
            {
                if(view=="confirm")view=returnView;
                else if(view is "application" or "os")view="updates";
                else if(view=="updates" && entry=="system")view="system";
                else Closed=true;
                return;
            }
            if(key is 'h' or 'o'){view=key=='h'?"application":"os";await ReadStatus();return;}
            if(key=='v'){await ReadStatus();return;}
            if(key=='l'){schedule.Open(os);view="schedule";return;}
            if(key is 'r' or 's'){power=key=='r'?"reboot":"poweroff";returnView=view;view="confirm";return;}
            // Re-observe before a mutation; another console or the web UI may have started work.
            var selectedWindow=os?.Window?.Id;
            await ReadStatus();
            var current=Screen.Options.FirstOrDefault(o=>o.Key==key);
            if(current?.Enabled!=true || current.Label!=option.Label)
            {notice="Action unavailable. Status changed; review the current update state.";return;}
            if(key=='k')
            {
                if(os?.Window?.Id!=selectedWindow){notice="The update window changed. Review the current notice.";return;}
                using var skipped=await client.PostAsJsonAsync(local?"/local/updates/skip":"/updates",new OsUpdateAction("skip",WindowId:selectedWindow));
                notice=skipped.IsSuccessStatusCode?"This update window was skipped. The recurring schedule is unchanged.":await Failure(skipped);
                await ReadStatus();return;
            }
            string path,action;
            if(key=='y'){path="power";action=power;}
            else if(key=='t'){path="update-all";action="start";}
            else if(view=="application"){path="application-updates";action=key switch{'e'=>"check",'f'=>"update",_=>"rollback"};}
            else{path="updates";action=key switch{'c'=>"check",'d'=>"stage",'b'=>"rollback",_=>os!.Automatic?"disable":"enable"};}
            using var result=local ? await client.PostAsync("/local/"+(path=="power"?action:path+"/"+action),null) :
                path=="power" ? await client.PostAsync("/power/"+action,null) :
                path=="update-all" ? await client.PostAsync("/update-all",null) :
                await client.PostAsJsonAsync("/"+path,new {action});
            notice=result.IsSuccessStatusCode ? (key=='y'?"Power action requested.":"Update request accepted. Status refreshes while this screen is open.") : await Failure(result);
            if(key=='y')view=returnView; // A second Enter must never repeat a confirmed action.
            await ReadStatus();
        }
        catch(HttpRequestException){notice="Connection interrupted. Refresh status before retrying; the operation may already be running.";}
        catch(TaskCanceledException){notice="Request timed out. Refresh status before retrying; the operation may already be running.";}
        finally{gate.Release();}
    }
    static async Task<string> Failure(HttpResponseMessage response)
    {
        var body=await response.Content.ReadAsStringAsync();
        try
        {
            using var json=JsonDocument.Parse(body);
            if(json.RootElement.TryGetProperty("error",out var error) && error.ValueKind==JsonValueKind.String)
                return "Action failed: "+error.GetString();
        }catch(JsonException){}
        return $"Action failed (HTTP {(int)response.StatusCode}). Refresh status or review the logs.";
    }
    record Hardware(string Pci);
}
