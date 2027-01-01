using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using QRCoder;
using Xur.Domain;

namespace Xur.Control;

// T3 runs on the manager's host, but its container may not resolve MagicDNS
// or reach Tailscale Serve. Use the direct HTTPS listener for both models and MCP.
public sealed record T3ManagerEndpoint(string Origin,string Certificate)
{
    public static T3ManagerEndpoint Resolve(Appliance appliance)
    {
        using var certificate=LocalTls.Load(appliance.StateDirectory);
        var addresses=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address);
        return Resolve(certificate,addresses,appliance.Port+363);
    }

    public static T3ManagerEndpoint Resolve(X509Certificate2 certificate,IEnumerable<IPAddress> localAddresses,int port)
    {
        var local=localAddresses.Where(a=>!IPAddress.IsLoopback(a)&&!a.IsIPv6LinkLocal).ToHashSet();
        var extension=certificate.Extensions["2.5.29.17"];
        var address=extension==null?null:new X509SubjectAlternativeNameExtension(extension.RawData,extension.Critical)
            .EnumerateIPAddresses().Where(local.Contains).OrderBy(a=>a.AddressFamily==AddressFamily.InterNetwork?0:1).FirstOrDefault();
        if(address==null)throw new InvalidOperationException("No current host address is covered by the Xur manager certificate. Check the host network and certificate before connecting T3.");
        return new(new UriBuilder("https",address.ToString(),port).Uri.GetLeftPart(UriPartial.Authority),certificate.ExportCertificatePem());
    }
}

public static class T3CodeEndpoints
{
    public static string Origin(HostString host)=>"http://"+new HostString(host.Host,T3CodeWorkload.HostPort);
    public static void MapEndpoints(WebApplication app,Appliance appliance)
    {
        app.MapGet("/api/t3-code/status",async Task<IResult>()=>
            appliance.Installer?Results.Conflict():Results.Json(await appliance.Agent.GetFromJsonAsync<T3CodeStatus>("/t3-code/status")??new(null,"Stopped")));
        app.MapPost("/api/t3-code/enabled",async Task<IResult>(T3CodeEnabled request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/enabled",request);
            return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
        });
        app.MapGet("/api/t3-code/runtime",async Task<IResult>()=>
            appliance.Installer?Results.Conflict():Results.Json(await appliance.Agent.GetFromJsonAsync<System.Text.Json.JsonElement>("/t3-code/runtime")));
        app.MapPost("/api/t3-code/runtime",async Task<IResult>(T3RuntimeRequest request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/runtime",request);
            return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
        });
        app.MapGet("/api/t3-code/storage",async Task<IResult>()=>
            appliance.Installer?Results.Conflict():Results.Json(await appliance.Agent.GetFromJsonAsync<T3StorageConfig>("/t3-code/storage")));
        app.MapPost("/api/t3-code/storage",async Task<IResult>(T3StorageConfig request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/storage",request);
            return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
        });
        app.MapPost("/api/t3-code/prepare",async Task<IResult>(T3CodePrepareRequest request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/prepare",request);
            return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
        });
        app.MapPost("/api/t3-code/pair",async Task<IResult>(HttpContext context)=>
        {
            if(appliance.Installer)return Results.Conflict();
            context.Response.Headers.CacheControl="no-store";
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/pair",new{});
            if(!response.IsSuccessStatusCode)return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
            var pairing=await response.Content.ReadFromJsonAsync<T3CodePairing>()??throw new InvalidOperationException("Missing pairing response.");
            var url=Origin(context.Request.Host)+"/pair#token="+Uri.EscapeDataString(pairing.Credential);
            using var generator=new QRCodeGenerator();using var data=generator.CreateQrCode(url,QRCodeGenerator.ECCLevel.M);
            using var qr=new SvgQRCode(data);
            return Results.Json(new{url,pairing.ExpiresAt,qr=qr.GetGraphic(4)});
        });
        app.MapPost("/api/t3-code/setup",async Task<IResult>(HttpContext context,T3SetupRequest request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            if(request.Action is "connect" or "connection-status" or "mcp-connect" or "sync-models"||request.Model!=null||request.Mcp!=null||request.Catalog!=null)return Results.BadRequest(new{error="Use the model connection action."});
            context.Response.Headers.CacheControl="no-store";
            using var response=await appliance.Agent.PostAsJsonAsync("/t3-code/setup",request,context.RequestAborted);
            return Results.Content(await response.Content.ReadAsStringAsync(context.RequestAborted),"application/json",statusCode:(int)response.StatusCode);
        });
    }
}
