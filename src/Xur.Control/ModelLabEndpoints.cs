using System.Text.Json;
using Xur.Domain;
namespace Xur.Control;
public static class ModelLabEndpoints
{
    public static void MapModelLab(this WebApplication app,Appliance device,ProfileManager profiles,HttpClient gateway,HttpClient admin,ApplicationMaintenance maintenance,LiveFeed? live=null)
    {
        var lab=new ModelLab(Path.Combine(device.StateDirectory,"benchmarks"),profiles.State,
            async ct=>await admin.GetFromJsonAsync<BackendRoute[]>("/routes",ct)??[],
            async ct=>await device.Agent.GetFromJsonAsync<GpuTelemetrySnapshot>("/gpu-telemetry/sample",ct)??new(null,[],"GPU telemetry unavailable."),new(gateway),maintenance,app.Lifetime.ApplicationStopping);
        if(!device.Installer)_=Task.Run(()=>lab.Migrate(app.Lifetime.ApplicationStopping));
        live?.Add("targets",TimeSpan.FromSeconds(15),async stop=>await lab.Targets(stop));
        live?.Add("benchmark",TimeSpan.FromSeconds(2.5),_=>Task.FromResult<object?>(
            lab.Current() is {} run?new{run,summary=ModelLab.Summary(run)}:null));
        var videos=device.Installer?null:new VideoLab(Path.Combine(device.StateDirectory,"videos"),lab,new(gateway),
            maintenance,app.Lifetime.ApplicationStopping);
        if(videos!=null)live?.Add("video-jobs",TimeSpan.FromSeconds(2),_=>Task.FromResult<object?>(videos.Version));
        app.MapModelLab(lab,device.Installer,videos);
    }
    public static void MapModelLab(this WebApplication app,ModelLab lab,bool installer,VideoLab? videos=null)
    {
        async Task<IResult> Safe(Func<Task<IResult>> action)
        {
            if(installer)return Results.Conflict(new{error="Model tools are available after installation."});
            try{return await action();}
            catch(Exception e)when(e is InvalidOperationException or HttpRequestException or IOException or JsonException or TimeoutException or UnauthorizedAccessException)
            {return Results.Conflict(new{error=e is InvalidOperationException?e.Message:"Model tools are temporarily unavailable."});}
        }
        app.MapGet("/api/model-lab/targets",()=>Safe(async()=>Results.Json(await lab.Targets())));
        if(videos!=null)
        {
            var group=app.MapGroup("/api/model-lab/videos");
            group.MapGet("/targets",(CancellationToken stop)=>Safe(async()=>Results.Json(await videos.Targets(stop))));
            group.MapGet("",(int? offset)=>Safe(()=>Task.FromResult<IResult>(Results.Json(videos.List(offset??0)))));
            group.MapPost("",(HttpRequest request)=>Safe(async()=>
            {
                if(!request.HasFormContentType||request.ContentType?.StartsWith("multipart/form-data",StringComparison.OrdinalIgnoreCase)!=true)
                    return Results.BadRequest(new{error="Submit a video form with optional local media."});
                var stop=request.HttpContext.RequestAborted;
                IFormCollection form;
                try{form=await request.ReadFormAsync(stop);}
                catch(InvalidDataException){return Results.BadRequest(new{error="Invalid video form. Check the selected media."});}
                var job=await videos.Enqueue(form,stop);
                return Results.Json(job,statusCode:StatusCodes.Status202Accepted);
            }));
            group.MapPost("/{id}/cancel",(string id)=>Safe(()=>
            {
                videos.Cancel(id);
                return Task.FromResult<IResult>(Results.Accepted());
            }));
            group.MapDelete("/{id}",(string id)=>Safe(()=>Task.FromResult<IResult>(
                videos.Delete(id)?Results.NoContent():Results.NotFound())));
            group.MapGet("/{id}/content",(string id,bool? download)=>Safe(()=>Task.FromResult<IResult>(
                videos.Content(id) is {} path?Results.File(path,"video/mp4",download==true?"h3-"+id+".mp4":null,
                    enableRangeProcessing:true):Results.NotFound())));
        }
        app.MapGet("/api/benchmarks",()=>Safe(()=>Task.FromResult<IResult>(Results.Json(lab.List()))));
        app.MapGet("/api/benchmarks/{id}",(string id)=>Safe(async()=>await lab.Get(id) is {} run?Results.Json(new{run,summary=ModelLab.Summary(run)}):Results.NotFound()));
        app.MapGet("/api/benchmarks/{id}/export",(string id)=>Safe(async()=>await lab.Get(id) is {} run?Results.File(JsonSerializer.SerializeToUtf8Bytes(new{schema=1,run,summary=ModelLab.Summary(run)},new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}),"application/json","benchmark-"+run.Id+".json"):Results.NotFound()));
        app.MapPost("/api/benchmarks",(LabRequest request)=>Safe(async()=>Results.Json(await lab.Start(request),statusCode:202)));
        app.MapPost("/api/benchmarks/{id}/cancel",(string id)=>Safe(()=>{lab.Cancel(id);return Task.FromResult<IResult>(Results.Accepted());}));
        app.MapPost("/api/model-lab/chat",async(HttpContext c,LabChatRequest request)=>
        {
            if(installer){c.Response.StatusCode=409;return;}
            async Task Send(object value)
            {await c.Response.WriteAsync(JsonSerializer.Serialize(value,new JsonSerializerOptions(JsonSerializerDefaults.Web))+"\n",c.RequestAborted);await c.Response.Body.FlushAsync(c.RequestAborted);}
            try
            {
                ModelLab.Validate(request);c.Response.ContentType="application/x-ndjson";
                var result=await lab.Chat(request,(text,reasoning)=>Send(new{type="delta",text,reasoning}),c.RequestAborted);
                await Send(new{type="result",result});
            }
            catch(OperationCanceledException)when(c.RequestAborted.IsCancellationRequested){}
            catch(Exception e)when(e is InvalidOperationException or HttpRequestException or IOException or JsonException or TimeoutException)
            {
                if(!c.Response.HasStarted)c.Response.ContentType="application/x-ndjson";
                if(!c.RequestAborted.IsCancellationRequested)await Send(new{type="error",error=e is InvalidOperationException?e.Message:"The model request failed."});
            }
        });
    }
}
