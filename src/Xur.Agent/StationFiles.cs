using System.Diagnostics;
using System.Text.Json;
using Xur.Domain;
using Xur.IO;
namespace Xur.Agent;

public static class StationFiles
{
    static readonly FolderSizeCache Sizes=new();
    internal static void InvalidateSizes()=>Sizes.Invalidate();
    // Older callers expect a checksum comparison when they omit the option.
    public record Change(string? Destination=null,bool Confirm=false,string? DestinationId=null,bool Verify=true);
    record Root(string User,string Home,bool ReadOnly,string Scope);
    public static void Map(WebApplication app,bool installer,WorkloadRuntime workloads)
    {
        // Private agent socket only. Waiting never starts a scan or accepts a path.
        app.MapGet("/files/size-results/{id}",async Task<IResult>(string id,bool? children,CancellationToken stop)=>
        {
            if(installer)return Results.Conflict();
            var result=await Sizes.Result(id,children==true,stop);
            return result==null?Results.NotFound():Results.Json(result);
        });
        app.MapGet("/files/roots",()=>installer?Results.Conflict():Results.Json(StationAccounts.Read(includeTemporary:true)));
        foreach(var storage in new[]{false,true})
        {
            var prefix=storage?"/storage/files":"/files";
            app.MapGet(prefix+"/list",async Task<IResult>(HttpContext ctx,string? user,string? id,string? path,string? q)=>
            {
                if(installer)return Results.Conflict();
                try
                {
                    var root=await Resolve(storage,user,id);
                    using var data=await Json(root,path??"",q??"","list",ctx.RequestAborted);
                    return Results.Json(data.RootElement.Clone(),statusCode:data.RootElement.GetProperty("ok").GetBoolean()?200:400);
                }
                catch(Exception e) when(Expected(e)){return Results.BadRequest(new{error=e.Message});}
            });
            app.MapGet(prefix+"/size",async Task<IResult>(HttpContext ctx,string? user,string? id,string? path,bool? refresh,bool? children)=>
            {
                if(installer)return Results.Conflict();
                try
                {
                    var root=await Resolve(storage,user,id);path??="";Validate(path);
                    var folder=path;
                    var measurement=await Sizes.Get(root.Scope,path,refresh==true,async()=>
                    {
                        using var data=await Json(root,folder,"","size",CancellationToken.None);
                        var capturedAt=DateTimeOffset.UtcNow;
                        return data.RootElement.GetProperty("sizes").EnumerateObject().ToDictionary(p=>p.Name,p=>new FolderSizeCache.Size(p.Value.GetProperty("bytes").GetInt64(),p.Value.GetProperty("partial").GetBoolean(),capturedAt));
                    },requireChildren:children==true,stop:ctx.RequestAborted);
                    return Results.Json(measurement);
                }
                catch(Exception e) when(Expected(e)){return Results.BadRequest(new{error=e.Message});}
            });
            foreach(var action in new[]{"move","delete"})
            {
                app.MapPost(prefix+"/"+action,async Task<IResult>(HttpContext ctx,string? user,string? id,string path,Change change)=>
                {
                    if(installer)return Results.Conflict();
                    try
                    {
                        var mounts=storage?await StorageMounts.Read():null;
                        var root=await Resolve(storage,user,id,mounts);
                        if(root.ReadOnly)return Results.BadRequest(new{error="This mount is read only."});
                        if(workloads.FileTransfer is {Busy:true})throw new InvalidOperationException("Wait for the current file move to finish.");
                        if(action=="delete"&&!change.Confirm)return Results.BadRequest(new{error="Delete confirmation is required."});
                        var argument="confirm";
                        if(action=="move")
                        {
                            if(change.DestinationId!=null&&(!storage||change.DestinationId!=id))
                            {
                                if(mounts==null)throw new InvalidOperationException("Choose a folder in this workstation home.");
                                var source=FindMount(mounts,id);
                                var destination=FindMount(mounts,change.DestinationId);
                                var target=MoveDestination(destination.Path,change.Destination);
                                var transfer=await workloads.MoveFile(source,path,destination,target,change.Verify,app.Lifetime.ApplicationStopping);
                                return Results.Json(new{ok=true,transfer},statusCode:202);
                            }
                            argument=MoveDestination(root.Home,change.Destination);
                        }
                        using var data=await Json(root,path,argument,action,ctx.RequestAborted);
                        Sizes.Invalidate(); // Also invalidate after a partial recursive delete.
                        return Results.Json(data.RootElement.Clone(),statusCode:data.RootElement.GetProperty("ok").GetBoolean()?200:400);
                    }
                    catch(Exception e) when(Expected(e)){Sizes.Invalidate();return Results.BadRequest(new{error=e.Message});}
                });
            }
            app.MapGet(prefix+"/download",async Task<IResult>(HttpContext ctx,string? user,string? id,string path,string? format)=>
            {
                if(installer)return Results.Conflict();
                Reader? reader=null;
                try
                {
                    if(format is not (null or "original" or "stored" or "compressed"))return Results.BadRequest(new{error="Unknown download format."});
                    reader=await Open(await Resolve(storage,user,id),path,"",format is "stored" or "compressed"?format:"download",ctx.RequestAborted);
                    using var header=await reader.Header(ctx.RequestAborted);
                    if(!header.RootElement.GetProperty("ok").GetBoolean()){await reader.DisposeAsync();return Results.BadRequest(header.RootElement.Clone());}
                    var opened=reader;var metadata=header.RootElement;
                    return Results.Stream(async stream=>
                    {
                        await using var owned=opened;
                        await owned.Output.CopyToAsync(stream,65536,ctx.RequestAborted);
                        await owned.EnsureSuccess(ctx.RequestAborted);
                    },metadata.GetProperty("contentType").GetString(),metadata.GetProperty("name").GetString());
                }
                catch(Exception e) when(Expected(e))
                {if(reader!=null)await reader.DisposeAsync();return Results.BadRequest(new{error=e.Message});}
            });
        }
    }
    static bool Expected(Exception e)=>e is InvalidOperationException or IOException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception;
    static StorageMount FindMount(StorageMount[] mounts,string? id)=>mounts.SingleOrDefault(m=>m.Id==id)??throw new InvalidOperationException("Mount no longer available.");
    static async Task<Root> Resolve(bool storage,string? user,string? id,StorageMount[]? mounts=null)
    {
        if(storage)
        {
            var mount=FindMount(mounts??await StorageMounts.Read(),id);
            return new("root",mount.Path,mount.ReadOnly,"mount:"+mount.Id);
        }
        var account=StationAccounts.Read(includeTemporary:true).SingleOrDefault(a=>a.Username==user)??throw new InvalidOperationException("Unknown workstation user.");
        return new(account.Username,account.Home,false,"home:"+account.Uid+":"+account.Home);
    }
    internal static string MoveDestination(string root,string? path)
    {
        if(string.IsNullOrEmpty(path)||path.Length>4096)throw new InvalidOperationException("Enter a destination with a file or folder name.");
        if(path.StartsWith('/'))
        {
            var prefix=root.TrimEnd('/')+"/";
            if(!path.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidOperationException("Choose a folder inside the selected location.");
            path=path[prefix.Length..];
        }
        try
        {
            if(DirectoryTree.Parts(path).Length>0)return path;
        }
        catch(ArgumentException){ /* Report a user-facing path error below. */ }
        throw new InvalidOperationException("Choose a destination folder and a valid name.");
    }
    static void Validate(string path)
    {
        if(path.Length>4096||path.Split('/').Any(p=>p is "." or "..")||path.StartsWith('/')||path.Contains('\0'))throw new InvalidOperationException("Invalid path.");
    }
    static async Task<JsonDocument> Json(Root root,string path,string query,string mode,CancellationToken cancellation)
    {
        await using var reader=await Open(root,path,query,mode,cancellation);
        return await reader.Header(cancellation);
    }
    static async Task<Reader> Open(Root root,string path,string query,string mode,CancellationToken cancellation)
    {
        Validate(path);if(query.Length>4096)throw new InvalidOperationException("Input is too long.");
        cancellation.ThrowIfCancellationRequested();
        await StationUtility.Install();
        cancellation.ThrowIfCancellationRequested();
        var info=new ProcessStartInfo("runuser"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in new[]{"-u",root.User,"--",StationUtility.ExecutablePath,"files",mode,"--",root.Home,path,query})info.ArgumentList.Add(arg);
        return new Reader(Xur.IO.PlatformTrace.Start(info),mode=="delete"?TimeSpan.FromMinutes(2):TimeSpan.FromSeconds(20));
    }
    sealed class Reader(Process process,TimeSpan headerTimeout):IAsyncDisposable
    {
        readonly Task<string> errors=process.StandardError.ReadToEndAsync();
        public Stream Output=>process.StandardOutput.BaseStream;
        public async Task<JsonDocument> Header(CancellationToken cancellation)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(headerTimeout);
            using var bytes=new MemoryStream();var next=new byte[1];
            while(bytes.Length<1048576)
            {
                if(await Output.ReadAsync(next,timeout.Token)==0)throw new IOException("File reader exited.");
                if(next[0]==10)return JsonDocument.Parse(bytes.ToArray());
                bytes.WriteByte(next[0]);
            }
            throw new IOException("File response exceeded its limit.");
        }
        public async Task EnsureSuccess(CancellationToken cancellation)
        {await process.WaitForExitAsync(cancellation);if(process.ExitCode!=0)throw new IOException("Download interrupted because a file changed or could not be read.");}
        public async ValueTask DisposeAsync()
        {
            if(!process.HasExited)try{process.Kill(true);}catch(InvalidOperationException){}
            await process.WaitForExitAsync();await errors;process.Dispose();
        }
    }
}
