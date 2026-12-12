using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

// Only scans contact the public Hub. Serving the Models page and its images
// must work from local state even if the network is down.
public sealed class ModelAvatarCache(string state,HttpClient? client=null)
{
    const int MaxImageBytes=512*1024,MaxLookups=64;
    readonly object gate=new();
    CancellationTokenSource? active;
    static readonly HttpClient http=HttpClients.Create(TimeSpan.FromSeconds(8));
    readonly string folder=Path.Combine(state,"model-avatars");
    readonly record struct Source(string Owner,string? Repository=null,string? Revision=null);
    static string? Owner(string? repository)
    {
        if(repository==null)return null;
        var parts=repository.Split('/');
        return parts.Length==2&&ModelFolder.ValidPublisher(parts[0])&&Regex.IsMatch(parts[1],@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,95}\z")?parts[0]:null;
    }
    static Source? Identify(ModelFolder model,ModelAsset? asset)
    {
        string repository,revision;
        if(asset!=null&&Uri.TryCreate(asset.Url,UriKind.Absolute,out var url)&&
            url is {Scheme:"https",Host:"huggingface.co",IsDefaultPort:true,UserInfo:""}&&
            url.AbsolutePath.StartsWith("/"+asset.Upstream+"/resolve/",StringComparison.Ordinal))
        {
            repository=asset.Upstream;revision=asset.Revision;
        }
        else
        {
            // Do not guess an upstream identity from a local filename or display name.
            var match=Regex.Match(model.Path,@"/models--([^/]{1,96}?)--([^/]{1,96})/snapshots/([^/]+)(?:/|\z)");
            if(!match.Success)return null;
            repository=match.Groups[1].Value+"/"+match.Groups[2].Value;revision=match.Groups[3].Value;
        }
        if(Owner(repository) is not {} owner)return null;
        if(model.Format!="GGUF"||!owner.Equals("unsloth",StringComparison.OrdinalIgnoreCase))return new(owner);
        return new(owner,repository,revision!=null&&Regex.IsMatch(revision,@"\A[a-f0-9]{40}\z")?revision:null);
    }

    internal sealed record Scan(ConcurrentDictionary<string,string> Publishers,Task Work)
    {
        // A cache can move while this scan is still fetching its publisher.
        readonly Dictionary<string,string> origins=new();
        internal void Relocate(string source,string destination)=>origins[destination]=source;
        internal bool Pending=>!Work.IsCompleted;
        internal string? Publisher(string path)=>Publishers.GetValueOrDefault(origins.GetValueOrDefault(path,path));
    }
    internal Scan Refresh(ModelFolder[] models,Dictionary<string,ModelAsset> assets)
    {
        var results=new ConcurrentDictionary<string,string>();
        var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        lock(gate){active?.Cancel();active=deadline;}
        var work=Task.Run(async()=>{
            try{await Populate(models,assets,results,deadline.Token);}
            catch(Exception e)when(Unavailable(e)){} // Avatar failures must never fail a storage scan.
            finally
            {
                lock(gate)if(active==deadline)active=null;
                deadline.Dispose();
            }
        });
        return new(results,work);
    }

    async Task Populate(ModelFolder[] models,Dictionary<string,ModelAsset> assets,ConcurrentDictionary<string,string> results,CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var sources=models.GroupBy(m=>Identify(m,assets.GetValueOrDefault(m.Path)))
            .Where(g=>g.Key.HasValue).ToDictionary(g=>g.Key!.Value,g=>g.Select(m=>m.Path).ToArray());
        var publishers=new Dictionary<Source,string>();
        var missing=new List<Source>();
        var staleBefore=DateTime.UtcNow.AddDays(-7);
        void Publish(Source source,string owner)
        {
            var available=File.Exists(ImagePath(owner));
            foreach(var path in sources[source])
            {
                if(available)results[path]=owner;
                else results.TryRemove(path,out _);
            }
        }

        // Make all cached images available before waiting on any network request.
        foreach(var source in sources.Keys)
        {
            token.ThrowIfCancellationRequested();
            var cached=source.Repository==null?source.Owner:CachedBase(source);
            if(cached==null||source.Repository!=null&&source.Revision==null&&File.GetLastWriteTimeUtc(BasePath(source))<staleBefore)missing.Add(source);
            publishers[source]=cached??source.Owner;
            if(cached!=null)Publish(source,cached);
        }

        // Deduplicate GGUF blobs and model sets by repository and revision,
        // then deduplicate image downloads by publisher.
        foreach(var source in missing.Take(MaxLookups))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var revision=source.Revision==null?"":"/revision/"+source.Revision;
                var url=new Uri($"https://huggingface.co/api/models/{source.Repository}{revision}?expand=cardData");
                using var metadata=JsonDocument.Parse(await Download(url,token));
                var owner=BaseOwner(metadata.RootElement)??source.Owner;
                publishers[source]=owner;
                // Retire the previous publisher even if the new image never arrives.
                Publish(source,owner);
                Save(BasePath(source),Encoding.UTF8.GetBytes(owner));
            }
            catch(Exception e)when(Unavailable(e)){}
        }
        var count=0;
        foreach(var group in publishers.GroupBy(p=>p.Value,StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var owner=group.Key;
            if(count<MaxLookups&&File.GetLastWriteTimeUtc(ImagePath(owner))<staleBefore)
            {
                count++;
                try{await FetchAvatar(owner,token);}
                catch(Exception e)when(Unavailable(e)){}
            }
            foreach(var item in group)Publish(item.Key,owner);
        }
    }

    static bool Unavailable(Exception e)=>e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or JsonException or InvalidDataException;
    string BasePath(Source source)=>Path.Combine(folder,Canonical.Hash(source)+".base");
    string ImagePath(string owner)=>Path.Combine(folder,owner.ToLowerInvariant()+".avatar");
    string? CachedBase(Source source)
    {
        try
        {
            var path=BasePath(source);
            if(File.Exists(path))
            {
                var cached=File.ReadAllText(path);
                if(ModelFolder.ValidPublisher(cached))return cached;
            }
            if(source.Revision==null)return null;
            using var metadata=ModelCatalog.CachedMetadata(state,source.Repository!,source.Revision);
            if(metadata==null)return null;
            var owner=BaseOwner(metadata.RootElement)??source.Owner;
            Save(path,Encoding.UTF8.GetBytes(owner));
            return owner;
        }
        catch(Exception e)when(Unavailable(e)){return null;}
    }
    static string? BaseOwner(JsonElement metadata)
    {
        if(metadata.ValueKind!=JsonValueKind.Object||!metadata.TryGetProperty("cardData",out var card)||card.ValueKind!=JsonValueKind.Object||
            !card.TryGetProperty("base_model",out var model))return null;
        if(model.ValueKind==JsonValueKind.String)return Owner(model.GetString());
        if(model.ValueKind!=JsonValueKind.Array)return null;
        string? result=null;
        foreach(var item in model.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.String||Owner(item.GetString()) is not {} owner||
                result!=null&&!result.Equals(owner,StringComparison.OrdinalIgnoreCase))return null;
            result=owner;
        }
        return result;
    }

    async Task<byte[]> Download(Uri url,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var response=await (client??http).GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes=new MemoryStream();
        await StreamTransfer.Copy(input,bytes,MaxImageBytes,cancellationToken:timeout.Token);
        return bytes.ToArray();
    }
    async Task FetchAvatar(string owner,CancellationToken token)
    {
        byte[] profile;
        try{profile=await Download(new Uri($"https://huggingface.co/api/organizations/{owner}/overview"),token);}
        catch(HttpRequestException e)when(e.StatusCode==HttpStatusCode.NotFound)
        {profile=await Download(new Uri($"https://huggingface.co/api/users/{owner}/overview"),token);}
        using var data=JsonDocument.Parse(profile);
        if(data.RootElement.ValueKind!=JsonValueKind.Object||!data.RootElement.TryGetProperty("avatarUrl",out var avatar)||avatar.ValueKind!=JsonValueKind.String||
            !Uri.TryCreate(avatar.GetString(),UriKind.Absolute,out var url)||
            url is not {Scheme:"https",Host:"cdn-avatars.huggingface.co",IsDefaultPort:true,UserInfo:""})return;
        var image=await Download(url,token);
        if(MediaType(image)!=null)Save(ImagePath(owner),image);
    }
    static void Save(string path,byte[] bytes)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllBytes(temp,bytes);File.Move(temp,path,true);}
        finally{File.Delete(temp);}
    }
    // The avatar CDN often returns WebP for URLs ending in .png or .jpeg.
    static string? MediaType(ReadOnlySpan<byte> image)
    {
        if(image.StartsWith("RIFF"u8)&&image.Length>=16&&image[8..].StartsWith("WEBPVP8"u8))return "image/webp";
        if(image is [0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a,..])return "image/png";
        if(image is [0xff,0xd8,0xff,..])return "image/jpeg";
        return null;
    }
    public (byte[] Bytes,string Type)? Read(string owner)
    {
        if(!ModelFolder.ValidPublisher(owner))return null;
        try
        {
            var path=ImagePath(owner);
            if(new FileInfo(path) is not {Exists:true,Length:>0 and <=MaxImageBytes,LinkTarget:null})return null;
            var bytes=File.ReadAllBytes(path);
            if(MediaType(bytes) is {} type)return (bytes,type);
        }
        catch(Exception e)when(Unavailable(e)){}
        return null;
    }
}
