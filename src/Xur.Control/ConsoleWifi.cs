using System.Net.Http.Json;
using System.Text.Json;
using Xur.Domain;
namespace Xur.Control;

public sealed class ConsoleWifi(HttpClient client,bool local=false)
{
    string Prefix=>local?"/local":"";
    WifiStatus? status;WifiAdapter? adapter;WifiNetwork[] networks=[];WifiNetwork? selected;
    string view="adapters",notice="",back="Back to network settings";
    Task<(WifiNetwork[]? Networks,string Error)>? scanTask;
    public bool Connected {get;private set;}
    public bool Closed {get;private set;}
    static string Describe(WifiAdapter adapter)=>$"Adapter: {adapter.Interface} · {adapter.Model}\nDriver: {(adapter.Driver.Length>0?adapter.Driver:"Unknown")} · Firmware: {(adapter.FirmwareMissing?"Missing":adapter.Firmware.Length>0?adapter.Firmware:"Unknown")}\nState: {adapter.State}"+(adapter.Reason.Length>0?"\nNetworkManager reason: "+adapter.Reason:"");
    public ConsoleScreen Screen
    {
        get
        {
            var options=new List<ConsoleOption>();string body;string? input=null;var secret=false;
            if(view=="unavailable")
            {
                body=Describe(adapter!)+"\n"+adapter!.UnavailableMessage+"\nCheck the Wi-Fi radio switch and NetworkManager/wpa_supplicant messages in Logs. Refresh after the adapter becomes ready, or use Ethernet.";
                options.AddRange([new('v',"Refresh adapter"),new('0',status?.Adapters.Length>1?"Back to adapters":back)]);
            }
            else if(view is "scanning" or "scan-error")
            {
                body=Describe(adapter!)+"\n"+(view=="scanning"?"Scanning for Wi-Fi networks… This can take up to 30 seconds.\nYou can go back while the scan runs.":"The scan could not be completed. This does not mean there are no networks nearby.\nCheck the adapter state above and the scan error.");
                if(view=="scan-error")options.Add(new('v',"Scan again"));
                options.Add(new('0',"Back to adapters"));
            }
            else if(view=="password")
            {
                body=$"{adapter!.Interface} · {LocalConsole.Clean(selected!.Ssid)}\nEnter the Wi-Fi password. It will be saved for automatic reconnection.";
                input="";secret=true;options.Add(new('0',"Cancel"));
            }
            else if(view=="networks")
            {
                body=Describe(adapter!)+"\nChoose a network. Secured networks prompt for a password.\n"+(networks.Length==0?"The adapter returned no named networks after scanning and retrying.\nScan again; if nearby networks remain missing, check driver and firmware messages in Logs. Hidden networks require separate configuration.":"");
                for(var i=0;i<networks.Length;i++)
                {
                    var n=networks[i];options.Add(new((char)(256+i),$"{LocalConsole.Clean(n.Ssid)} · {n.Signal}% · {(n.KeyManagement=="open"?"Open":n.Security)}",n.Supported));
                }
                if(networks.Any(n=>!n.Supported))body+="\nEnterprise and WEP networks require separate configuration.";
                options.AddRange([new('v',"Scan again"),new('0',status?.Adapters.Length>1?"Back to adapters":back)]);
            }
            else
            {
                body=status==null?"Could not read Wi-Fi adapters. Refresh to retry.":status.Adapters.Length==0?"No Wi-Fi adapters found. Check the adapter and driver.":!status.HardwareEnabled?"Wi-Fi is blocked by a hardware switch or airplane mode. Unblock it and refresh.":!status.Enabled?"Wi-Fi is turned off.":"Choose a Wi-Fi adapter.";
                if(status is {HardwareEnabled:true,Enabled:false})options.Add(new('e',"Enable Wi-Fi"));
                if(status!=null)for(var i=0;i<status.Adapters.Length;i++)options.Add(new((char)(256+i),$"{status.Adapters[i].Interface} · {status.Adapters[i].Model} · {status.Adapters[i].Driver} · {status.Adapters[i].State}",status.Enabled&&status.HardwareEnabled));
                options.AddRange([new('v',"Refresh adapters"),new('0',back)]);
            }
            return new("wifi-"+view,"Wi-Fi setup",LocalConsole.Clean((notice.Length>0?notice+"\n\n":"")+body),options.ToArray(),input,secret,InputLabel:"Password",InputAction:"Connect");
        }
    }
    public async Task Open(string backLabel="Back to network settings"){back=backLabel;Closed=false;Connected=false;notice="";scanTask=null;view="adapters";await LoadAdapters();}
    async Task LoadAdapters()
    {
        try
        {
            status=await client.GetFromJsonAsync<WifiStatus>(Prefix+"/network/wifi");
            if(status is {Enabled:true,HardwareEnabled:true,Adapters.Length:1}){adapter=status.Adapters[0];await Scan();}
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){status=null;notice="Could not read Wi-Fi adapters. Refresh to retry.";}
    }
    async Task Scan()
    {
        notice="";
        if(adapter!.UnavailableMessage.Length>0){view="unavailable";scanTask=null;return;}
        view="scanning";
        scanTask=ReadScan(new WifiScanRequest(adapter!.Interface,adapter.MacAddress));
        await Refresh();
    }
    async Task<(WifiNetwork[]? Networks,string Error)> ReadScan(WifiScanRequest request)
    {
        try
        {
            using var response=await client.PostAsJsonAsync(Prefix+"/network/wifi/scan",request);
            if(response.IsSuccessStatusCode)return (await response.Content.ReadFromJsonAsync<WifiNetwork[]>()??[],"");
            var json=await response.Content.ReadFromJsonAsync<JsonElement>();
            return (null,json.TryGetProperty("error",out var error)?error.GetString()??"Scan failed.":"Scan failed. Retry or check Logs.");
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){return (null,"Wi-Fi scan interrupted. Retry or check the adapter in Logs.");}
    }
    public async Task Refresh()
    {
        if(view!="scanning"||scanTask is not {IsCompleted:true})return;
        var result=await scanTask;scanTask=null;
        if(result.Networks==null){notice=result.Error;view="scan-error";return;}
        networks=result.Networks.GroupBy(n=>(n.Ssid,n.KeyManagement)).Select(g=>g.OrderByDescending(n=>n.Signal).First()).Take(200).ToArray();view="networks";
    }
    public async Task Select(char key)
    {
        if(Screen.Options.FirstOrDefault(o=>o.Key==key)?.Enabled!=true)return;
        notice="";
        if(key=='0')
        {
            if(view=="unavailable"){if(status?.Adapters.Length>1)view="adapters";else Closed=true;return;}
            if(view is "scanning" or "scan-error"){scanTask=null;view="adapters";return;}
            if(view=="password"){selected=null;view="networks";}
            else if(view=="networks"&&status?.Adapters.Length>1)view="adapters";
            else Closed=true;
            return;
        }
        if(view is "scan-error" or "unavailable"&&key=='v')
        {
            var previous=adapter;
            try
            {
                status=await client.GetFromJsonAsync<WifiStatus>(Prefix+"/network/wifi");
                adapter=status?.Adapters.FirstOrDefault(a=>a.Interface==previous?.Interface&&a.MacAddress==previous.MacAddress);
                if(adapter==null||status is not {Enabled:true,HardwareEnabled:true}){view="adapters";return;}
                await Scan();
            }
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){notice="Could not refresh the adapter. Try again.";view="scan-error";adapter=previous;}
            return;
        }
        if(view=="adapters")
        {
            if(key=='e'){using var enabled=await Send("/enable",new{});if(enabled!=null)await LoadAdapters();}
            else if(key=='v')await LoadAdapters();
            else{adapter=status!.Adapters[key-256];await Scan();}
        }
        else if(view=="networks")
        {
            if(key=='v'){await Scan();return;}
            selected=networks[key-256];
            if(selected.NeedsPassword)view="password";
            else await Connect("");
        }
    }
    public async Task Submit(string password){if(view=="password")await Connect(password);}
    async Task Connect(string password)
    {
        using var response=await Send("/connect",new WifiConnectRequest(adapter!.Interface,adapter.MacAddress,selected!.Ssid,selected.Bssid,selected.KeyManagement,password));
        if(response==null)return;
        Connected=true;notice="Connected to "+LocalConsole.Clean(selected.Ssid)+". Saved for reboot and installation.";view="networks";selected=null;
    }
    async Task<HttpResponseMessage?> Send(string path,object request)
    {
        try
        {
            var response=await client.PostAsJsonAsync(Prefix+"/network/wifi"+path,request);
            if(response.IsSuccessStatusCode)return response;
            using(response)
            {
                var error=await response.Content.ReadFromJsonAsync<JsonElement>();
                notice=error.ValueKind==JsonValueKind.Object && error.TryGetProperty("error",out var message)&&message.ValueKind==JsonValueKind.String?message.GetString()!:"Wi-Fi request failed. Refresh and retry.";
            }
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){notice="Wi-Fi request interrupted. Refresh status before trying again.";}
        return null;
    }
}
