using System.Text.Json;
using System.Text.Json.Serialization;
namespace Xur.Domain;
public record ApplicationVersion(string Id,string Version)
{
    // The full status API forwards the signed release descriptor to automation clients.
    [JsonExtensionData] public Dictionary<string,JsonElement>? ReleaseMetadata { get; init; }
}
public record ApplicationUpdateOperation(string Id,string Stage,string Message,long Updated);
public record ApplicationUpdateStatus(string Server,ApplicationVersion Current,ApplicationVersion? Previous,ApplicationVersion? Available,ApplicationUpdateOperation? Operation,bool Busy,bool Development=false,string Channel="stable",string? PublicKey=null,string? LocalServer=null);
public record ApplicationUpdateRequest(string Action,string? Server=null,bool Development=false,string Channel="stable",string? PublicKey=null);
public static class ApplicationIdentity
{
    public static readonly string Id=Read();
    static string Read()
    {
        var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","bundle.json"));
        try{return JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("id").GetString()!;}catch{return "development";}
    }
}
