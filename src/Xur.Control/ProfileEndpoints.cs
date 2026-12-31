using Microsoft.AspNetCore.Http.HttpResults;
using Xur.Control.Components;
using Xur.Domain;
namespace Xur.Control;
public static class ProfileEndpoints
{
    public static void MapProfiles(this WebApplication app,Appliance appliance,ProfileManager manager,RecipeCatalog catalog)
    {
        static bool AcceptsJson(HttpRequest request)=>request.GetTypedHeaders().Accept?.Any(a=>a.MediaType.Value=="application/json")==true;
        async Task<IResult> Safe(Func<Task<IResult>> action)
        {
            if(appliance.Installer)return Results.Conflict(new {error="Profiles are available after installation."});
            try{return await action();}catch(InvalidOperationException e){return Results.Conflict(new {error=e.Message});}
        }
        app.MapGet("/api/profiles",()=>Safe(async()=>Results.Json(await manager.State())));
        app.MapGet("/api/recipes",()=>Safe(()=>Task.FromResult<IResult>(Results.Json(catalog.Recipes))));
        async Task<IResult> Relay(string path,HttpContent? body=null)
        {
            using var response=body==null?await appliance.Agent.GetAsync(path):await appliance.Agent.PostAsync(path,body);
            return Results.Content(await response.Content.ReadAsStringAsync(),"application/json",statusCode:(int)response.StatusCode);
        }
        app.MapGet("/api/gpus",(int? minutes,DateTimeOffset? since,HttpResponse response)=>Safe(async()=>Results.Json(TelemetryDelta.Filter(await GpuStatusView.Observe(appliance,manager,minutes??15),since,response))));
        app.MapGet("/api/profiles/progress",()=>Safe(async()=>Results.Json(await manager.Progress())));
        app.MapGet("/api/container-jobs",(string? id)=>Safe(()=>Relay(id==null?"/container-jobs":"/container-jobs"+QueryString.Create("id",id))));
        app.MapPost("/api/container-jobs",(ContainerPrepareRequest request)=>Safe(()=>Relay("/container-jobs",JsonContent.Create(request))));
        app.MapGet("/api/container-volumes",()=>Safe(()=>Relay("/container-volumes")));
        app.MapGet("/api/storage/locations",()=>Safe(()=>Relay("/storage/locations")));
        app.MapPost("/api/storage/locations",(DataStorageRequest request)=>Safe(()=>{
            if(request.Group is "items" or "containers"||manager.Transfer is {Busy:true})throw new InvalidOperationException("Review the move in Storage manager first.");
            return Relay("/storage/locations",JsonContent.Create(request));
        }));
        app.MapPost("/api/storage/moves/preview",(DataStorageRequest request)=>Safe(async()=>Results.Json(await manager.ReviewStorage(appliance.Agent,request))));
        app.MapPost("/api/storage/moves",(StorageApproval approval,HttpContext context)=>Safe(async()=>Results.Json(
            await manager.StartStorage(appliance.Agent,approval,ProfileSwitchAudit.Request(context),app.Lifetime.ApplicationStopping),statusCode:202)));
        app.MapGet("/api/storage/moves",()=>Safe(()=>Task.FromResult(Results.Json(manager.Transfer))));
        app.MapGet("/api/storage/usage",()=>Safe(()=>Relay("/storage-usage")));
        app.MapGet("/api/steam-storage",()=>Safe(()=>Relay("/steam-storage")));
        app.MapPost("/api/storage/usage/refresh",()=>Safe(()=>Relay("/storage-usage/refresh",JsonContent.Create(new{}))));
        app.MapPost("/storage/refresh",(string? view)=>Safe(async()=>{
            using var r=await appliance.Agent.PostAsJsonAsync("/storage-usage/refresh",new{});
            r.EnsureSuccessStatusCode();
            return Results.Redirect(view is "move" or "defaults" or "disks"?"/storage?view="+view:"/storage");
        }));
        app.MapGet("/api/tool-updates",()=>Safe(()=>Relay("/tool-updates")));
        app.MapPost("/workstations/manage",async Task<IResult>(HttpContext ctx)=> {
            try {
                var form=await ctx.Request.ReadFormAsync();var id=form["id"].ToString();
                switch(form["action"].ToString()) {
                    case "create":
                        StationUser user;
                        if(form["user"]=="temporary")user=new("temporary",0,true);
                        else {
                            var accounts=await appliance.Agent.GetFromJsonAsync<StationAccount[]>("/station-users")??[];
                            var account=accounts.SingleOrDefault(a=>a.Username==form["user"].ToString())??throw new InvalidOperationException("Select a workstation user.");
                            user=new(account.Username,account.Uid);
                        }
                        await manager.CreateStation(form["name"].ToString(),user);break;
                    case "rename":await manager.RenameStation(id,form["name"].ToString());break;
                    case "delete":await manager.DeleteStation(id);break;
                    default:throw new InvalidOperationException("Unknown workstation action.");
                }
                return Results.Redirect("/workstations?saved=true");
            } catch(InvalidOperationException e) {return Results.Redirect("/workstations?error="+Uri.EscapeDataString(e.Message));}
        });
        app.MapGet("/api/workstations/identities",()=>Safe(async()=>Results.Json(await manager.Stations())));
        app.MapGet("/api/seats",()=>Safe(async()=>Results.Json(await manager.Seats())));
        app.MapPost("/seats/save",(HttpRequest request)=>Safe(async()=>
        {
            var form=await request.ReadFormAsync();
            if(!long.TryParse(form["revision"],out var revision))throw new InvalidOperationException("Reload Seats before saving.");
            var seat=await manager.SaveSeat(form["id"].ToString(),revision,form["name"].ToString(),form["gpu"].ToString(),
                form["usb"].Select(s=>s!).ToArray(),form["controller"].Select(s=>s!).ToArray());
            return AcceptsJson(request)?Results.Json(seat):Results.Redirect("/seats?saved="+seat.Id);
        }));
        app.MapPost("/seats/delete",async Task<IResult>(HttpRequest request)=>
        {
            if(appliance.Installer)return Results.Conflict();
            try
            {
                var form=await request.ReadFormAsync();
                if(!long.TryParse(form["revision"],out var revision))throw new InvalidOperationException("Reload Seats before deleting.");
                await manager.DeleteSeat(form["id"].ToString(),revision);
                return Results.Redirect("/seats?deleted=true");
            }
            catch(InvalidOperationException e){return Results.Redirect("/seats?error="+Uri.EscapeDataString(e.Message));}
        });
        app.MapGet("/api/station-allocations",()=>Safe(()=>Relay("/station-allocations")));
        app.MapGet("/api/station-devices",()=>Safe(()=>Relay("/station-devices")));
        app.MapGet("/api/station-users",()=>Safe(()=>Relay("/station-users")));
        app.MapPost("/api/station-users",(StationUserCreate request)=>Safe(()=>Relay("/station-users",JsonContent.Create(request))));
        app.MapGet("/api/catalog/search",(string? q,string? engine)=>Safe(()=>Relay("/catalog/search?q="+Uri.EscapeDataString(q??"")+"&engine="+Uri.EscapeDataString(engine??"llama.cpp"))));
        app.MapGet("/api/catalog/options",(string model,string? engine,string? revision)=>Safe(()=>Relay("/catalog/options?model="+Uri.EscapeDataString(model)+"&engine="+Uri.EscapeDataString(engine??"llama.cpp")+(revision==null?"":"&revision="+Uri.EscapeDataString(revision)))));
        app.MapPost("/api/catalog/resolve",async Task<IResult>(HttpContext c)=>await Safe(async()=> {
            using var data=await System.Text.Json.JsonDocument.ParseAsync(c.Request.Body);
            return await Relay("/catalog/resolve",new StringContent(data.RootElement.GetRawText(),System.Text.Encoding.UTF8,"application/json"));
        }));
        app.MapPost("/api/profiles",(Profile p)=>Safe(async()=>Results.Json(await manager.Save(p))));
        app.MapPost("/api/profiles/create",(ProfileCreateRequest request)=>Safe(async()=>Results.Json(await manager.Create(request.Copy))));
        async Task<IResult> PreviewResult(string? id,HttpRequest request)
        {
            var html=request.GetTypedHeaders().Accept?.Any(a=>a.MediaType.Value=="text/html")==true;
            var (plan,review)=await manager.PreviewSwitch(id,html);
            return review==null?Results.Json(plan):new RazorComponentResult<ProfileChanges>(new { Plan=plan, State=review });
        }
        app.MapPost("/api/profiles/unload/preview",(HttpRequest request)=>Safe(()=>PreviewResult(null,request)));
        app.MapPost("/api/profiles/{id}/delete",(string id,ProfileDeleteRequest request)=>Safe(async()=>{await manager.Delete(id,request.Revision);return Results.Ok();}));
        app.MapPost("/api/profiles/{id}/preview",(string id,HttpRequest request)=>Safe(()=>PreviewResult(id,request)));
        app.MapPost("/api/profiles/{id}/load",(string id,HttpContext context)=>Safe(async()=>{var plan=await manager.Preview(id);return Results.Json(await manager.Apply(new(plan.Id,plan.Digest),ProfileSwitchAudit.Request(context)));}));
        app.MapPost("/api/profiles/apply",(Approval p,HttpContext context)=>Safe(async()=>Results.Json(await manager.Apply(p,ProfileSwitchAudit.Request(context)))));
        app.MapPost("/api/profiles/cancel",(ProfileCancelRequest request)=>Safe(async()=>{if(string.IsNullOrEmpty(request.Id))throw new InvalidOperationException("Specify the current operation ID.");await manager.Cancel(request.Id);return Results.Accepted();}));
        app.MapPost("/api/profiles/resume",()=>Safe(async()=>{await manager.Resume();return Results.Accepted();}));
        app.MapGet("/api/workloads/{id}/logs",(string id)=>Safe(async()=>Results.Text(await appliance.Agent.GetStringAsync("/workloads/"+Uri.EscapeDataString(id)+"/logs"))));
        app.MapPost("/profiles/create",async Task<IResult> (HttpContext c)=>await Safe(async()=> {
            var f=await c.Request.ReadFormAsync();var profile=await manager.Create(f["copy"].ToString());
            var destination="/profiles/edit?id="+profile.Id;
            if(Guid.TryParseExact(f["moonlight"].ToString(),"N",out var node) && ProfilePolicy.EntityIdentifier(f["desktop"].ToString()))
                destination+="&moonlight="+node.ToString("N")+"&desktop="+Uri.EscapeDataString(f["desktop"].ToString());
            return Results.Redirect(destination);
        }));
        app.MapPost("/profiles/save",async Task<IResult> (HttpContext c)=>await Safe(async()=> {
            var f=await c.Request.ReadFormAsync();
            var ids=f["workloadId"].ToArray();var recipes=f["recipe"].ToArray();
            if(ids.Length!=recipes.Length)throw new InvalidOperationException("Incomplete workload form.");
            var selections=new List<WorkloadSelection>();
            var users=f["stationUser"].ToArray();var stationIds=f["stationId"].ToArray();var stationNames=f["stationName"].ToArray();
            var stations=await manager.Stations();
            StationAccount[]? accounts=null;
            var catalogRecipes=catalog.Recipes;
            var stationIndex=0;
            var existing=(await manager.State()).Profiles.SingleOrDefault(p=>p.Id==f["id"].ToString());
            for(int i=0;i<ids.Length;i++)
            {
                StationUser? user=null;
                string? stationId=null,stationName=null;
                var recipe=catalogRecipes.SingleOrDefault(r=>r.Id==recipes[i]);
                if(recipe?.Kind=="Workstation")
                {
                    // Only workstation rows submit identity fields. Older forms
                    // submitted a placeholder in every row.
                    var index=users.Length==ids.Length?i:stationIndex++;
                    stationId=stationIds.ElementAtOrDefault(index);
                    stationName=stationNames.ElementAtOrDefault(index);
                    var chosen=users.ElementAtOrDefault(index);
                    if(stations.SingleOrDefault(s=>s.Id==stationId) is {} station)user=station.User;
                    else if(chosen=="temporary")user=new("temporary",0,true);
                    else if(chosen=="legacy" && existing?.Workloads.SingleOrDefault(w=>w.Id==ids[i]) is {Recipe.Kind:"Workstation",User:null}){}
                    else {
                        accounts??=await appliance.Agent.GetFromJsonAsync<StationAccount[]>("/station-users") ?? [];
                        var account=accounts.SingleOrDefault(a=>a.Username==chosen) ?? throw new InvalidOperationException("Select a workstation user.");user=new(account.Username,account.Uid);
                    }
                }
                var contextText=f["contextTokens"].ElementAtOrDefault(i);
                int? contextTokens=null;
                if(!string.IsNullOrWhiteSpace(contextText))
                {
                    if(!int.TryParse(contextText,out var parsed))throw new InvalidOperationException("Enter a whole number for the serving context.");
                    contextTokens=parsed;
                }
                var seatId=recipe?.UsesSeat==true?f["seat-"+i].ToString():"";
                long? seatRevision=null;
                if(seatId.Length>0)
                {
                    if(!long.TryParse(f["seat-revision-"+i],out var version))throw new InvalidOperationException("Reload the profile to review this seat.");
                    seatRevision=version;
                }
                selections.Add(new(ids[i],recipes[i] ?? "",f["gpus-"+i].Select(s=>s!).ToArray(),user,stationId,stationName,
                    recipe?.UsesSeat==true?new StationDevices(f["primary-"+i]=="true",f["usb-"+i].Select(s=>s!).ToArray(),f["controller-"+i].Select(s=>s!).ToArray()):null,
                    f["network-"+i].Select(s=>new NetworkShareMount(s!,!f["network-write-"+i].Contains(s))).ToArray(),contextTokens,
                    MoonlightForm.Read(f,i,recipes[i]),recipe?.Kind=="SteamLink" && f["steam-link-auto-"+i]=="true",seatId.Length>0?seatId:null,seatRevision));
            }
            if(!long.TryParse(f["revision"],out var revision))throw new InvalidOperationException("Reload the profile form.");
            await manager.SaveSelection(f["id"].ToString(),revision,selections.ToArray(),f.ContainsKey("name")?f["name"].ToString():null);
            return AcceptsJson(c.Request)?Results.NoContent():Results.Redirect("/profiles");
        }));
        app.MapPost("/profiles/delete",async Task<IResult>(HttpContext c)=> {
            if(appliance.Installer)return Results.Conflict();
            try {
                var f=await c.Request.ReadFormAsync();
                if(!long.TryParse(f["revision"],out var revision))throw new InvalidOperationException("Reload the profile before deleting.");
                await manager.Delete(f["id"].ToString(),revision);return Results.Redirect("/profiles");
            }catch(InvalidOperationException e){return Results.Redirect("/profiles?error="+Uri.EscapeDataString(e.Message));}
        });
        app.MapPost("/profiles/unload",async Task<IResult>()=> {
            if(appliance.Installer)return Results.Conflict();
            try {var plan=await manager.PreviewUnload();return Results.Redirect("/profiles/review?id="+plan.Id);}
            catch(InvalidOperationException e){return Results.Redirect("/profiles?error="+Uri.EscapeDataString(e.Message));}
        });
        async Task<IResult> Review(HttpRequest request)
        {
            if(appliance.Installer)return Results.Conflict();
            try {
                var form=await request.ReadFormAsync();
                var plan=await manager.Preview(form["id"].ToString());
                return Results.Redirect("/profiles/review?id="+plan.Id);
            }catch(InvalidOperationException e){return Results.Redirect("/profiles?error="+Uri.EscapeDataString(e.Message));}
        }
        app.MapPost("/profiles/preview",Review);
        app.MapPost("/profiles/load",Review);
        app.MapPost("/profiles/apply",async Task<IResult> (HttpContext c)=>await Safe(async()=> {
            var f=await c.Request.ReadFormAsync();await manager.Apply(new(f["id"].ToString(),f["digest"].ToString()),ProfileSwitchAudit.Request(c));return Results.Redirect("/profiles");
        }));
        app.MapPost("/profiles/cancel",async Task<IResult>(HttpContext context)=>{
            try {
                var form=await context.Request.ReadFormAsync();var id=form["operationId"].ToString();
                if(id.Length==0)throw new InvalidOperationException("Refresh the page before cancelling.");
                await manager.Cancel(id);return Results.Redirect("/profiles");
            }catch(InvalidOperationException e){return Results.Redirect("/profiles?error="+Uri.EscapeDataString(e.Message));}
        });
        app.MapPost("/profiles/resume",()=>Safe(async()=>{await manager.Resume();return Results.Redirect("/profiles");}));
    }
}
public record ProfileCreateRequest(string? Copy=null);

public record ProfileDeleteRequest(long Revision);

public record ProfileCancelRequest(string Id);
