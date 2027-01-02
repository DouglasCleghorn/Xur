using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;

static class VideoLabTests
{
    const string Base="/api/model-lab/videos";
    static WebApplication Server()
    {
        var builder=WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        return builder.Build();
    }

    static MultipartFormDataContent Request(string id="1",string prompt="Ocean waves",string duration="5",string? instance=null,string seed="0")=>
        new(){{new StringContent(id),"workloadId"},{new StringContent(instance??"a"+id),"instanceId"},
            {new StringContent(prompt),"prompt"},{new StringContent("noise"),"negativePrompt"},
            {new StringContent("672x384"),"size"},{new StringContent(duration),"duration"},
            {new StringContent("50"),"steps"},{new StringContent(seed),"seed"}};
    static void Add(MultipartFormDataContent form,string field,string type,int value)
    {
        var part=new ByteArrayContent([(byte)value]);
        part.Headers.ContentType=new(type);
        form.Add(part,field,"private-filename");
    }

    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(Path.Combine(".build/evidence","xur-video-"+Guid.NewGuid().ToString("N")));
        var directory=Path.Combine(root,"videos");
        var recipe=new Recipe("h3","MiniMax H3","image",["--task-type","fl2va"],8000,"/health","NVIDIA",4,0,"",
            Engine:"vLLM-Omni",Hub:new(ModelLaunchSettings.MiniMaxH3,new string('a',40),"license"));
        var h3=new Workload("1","Text and frames",recipe,["1","2","3","4"],"frames");
        var reference=h3 with{Id="2",Route="refs",Recipe=recipe with{Command=["--task-type","ref2va"]}};
        var disk=h3 with{Id="3",Route="disk",Recipe=recipe with{Command=["--task-type","fl2va","--additional-config",ModelLaunchSettings.H3DiskConfig]}};
        var profile=new Profile("1","AI",1,[h3,reference,disk,h3 with{Id="4",Route="offline"}]);
        var instances=profile.Workloads.Select(w=>new RuntimeInstance(w.Id,w.Fingerprint,"a"+w.Id,1,"boot","http://127.0.0.1:800"+w.Id,"running",w.Gpus)).ToArray();
        var routes=profile.Workloads.Take(3).Select((w,i)=>new BackendRoute(w.Route,w.Id,instances[i].Endpoint)).ToArray();
        var state=new ProfileState([profile],profile,new("1",[],instances),null);
        var maintenance=new ApplicationMaintenance();
        var posts=new ConcurrentQueue<(string Route,Dictionary<string,string> Fields,string[] Keys,byte[] Files)>();
        var deleted=new ConcurrentQueue<string>();
        var pinned=true;
        var mp4="0000ftypisom0000fixture"u8.ToArray();
        await using var engine=Server();
        engine.Use(async (ctx,next)=>{
            var route=routes.Single(r=>ctx.Request.Path.StartsWithSegments("/"+r.Name));
            if(ctx.Request.Headers["X-Xur-Expected-Workload"]!=route.WorkloadId||
                ctx.Request.Headers["X-Xur-Expected-Endpoint"]!=route.Endpoint)pinned=false;
            await next();
        });
        engine.MapPost("/{route}/v1/videos",async (HttpRequest request,string route)=>{
            var form=await request.ReadFormAsync();
            var bytes=new List<byte>();
            foreach(var file in form.Files)
            {
                using var buffer=new MemoryStream();await file.CopyToAsync(buffer);bytes.AddRange(buffer.ToArray());
                if(file.FileName.Contains("private"))throw new Exception("User filename leaked");
            }
            posts.Enqueue((route,form.ToDictionary(p=>p.Key,p=>p.Value.ToString()),form.Files.Select(f=>f.Name).ToArray(),bytes.ToArray()));
            var id=form["prompt"].ToString() switch{"Hold"=>"holding","Fail"=>"fail","Bad ID"=>"../bad","Bad MP4"=>"empty",_=>"video-123"};
            return Results.Json(new{id,status="queued"});
        });
        engine.MapGet("/{route}/v1/videos/{id}",(string id)=>Results.Json(new{id,status=id switch{"holding"=>"in_progress","fail"=>"failed",_=>"completed"}}));
        engine.MapGet("/{route}/v1/videos/{id}/content",(string id)=>Results.Bytes(id=="empty"?"error"u8.ToArray():mp4,"video/mp4"));
        engine.MapDelete("/{route}/v1/videos/{id}",(string id)=>{deleted.Enqueue(id);return Results.NoContent();});
        await engine.StartAsync();
        using var gateway=new HttpClient{BaseAddress=new Uri(engine.Urls.Single())};
        await using var server=Server();
        var lab=new ModelLab(Path.Combine(root,"benchmarks"),_=>Task.FromResult(state),_=>Task.FromResult(routes),
            _=>Task.FromResult(new GpuTelemetrySnapshot(null,[])),new(gateway),maintenance);
        var videos=new VideoLab(directory,lab,new(gateway,TimeSpan.FromMilliseconds(15)),maintenance,server.Lifetime.ApplicationStopping);
        server.MapModelLab(lab,false,videos);
        await server.StartAsync();
        using var http=new HttpClient{BaseAddress=new Uri(server.Urls.Single())};
        async Task<VideoJob> Submit(MultipartFormDataContent body)
        {
            using(body)
            using(var result=await http.PostAsync(Base,body))
            {
                if(result.StatusCode!=HttpStatusCode.Accepted)throw new Exception(await result.Content.ReadAsStringAsync());
                return (await result.Content.ReadFromJsonAsync<VideoJob>())!;
            }
        }
        async Task<bool> Rejected(MultipartFormDataContent body)
        {
            using(body)using(var result=await http.PostAsync(Base,body))return result.StatusCode==HttpStatusCode.Conflict;
        }
        async Task Until(Func<bool> done)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while(!done())await Task.Delay(10,timeout.Token);
        }
        async Task<VideoJob> Finished(VideoJob job)
        {
            await Until(()=>!videos.List(0).Queue.Any(j=>j.Id==job.Id));
            return videos.List(0).History.Single(j=>j.Id==job.Id);
        }
        try
        {
            var targets=(await http.GetFromJsonAsync<VideoTarget[]>(Base+"/targets"))!;
            check(targets.Select(t=>t.Variant).SequenceEqual(["fl2va","ref2va","fl2va-disk"])&&targets[0].GpuCount==4&&
                (await lab.Targets()).Length==0,"Video lab separates running, published H3 profiles from text targets and unpublished routes");
            var audio=Request("2");Add(audio,"references","audio/wav",1);
            var wrong=Request();Add(wrong,"first","video/mp4",1);
            var duplicate=Request();Add(duplicate,"first","image/png",1);Add(duplicate,"first","image/png",1);
            var many=Request("2");for(int i=0;i<10;i++)Add(many,"references","image/png",i);
            check(await Rejected(Request(instance:"old"))&&await Rejected(Request("4"))&&await Rejected(Request(duration:"16"))&&
                await Rejected(Request(prompt:" "))&&await Rejected(Request(seed:"-1"))&&await Rejected(audio)&&
                await Rejected(wrong)&&await Rejected(duplicate)&&await Rejected(many)&&posts.IsEmpty,
                "Stale instances, invalid settings and incompatible media are rejected before reaching H3");
            var text=await Finished(await Submit(Request()));
            var fields=posts.Last().Fields;
            check(text.State=="Completed"&&text.Settings.Seed==0&&fields["seed"]=="0"&&fields["quality"]=="lossless"&&
                fields["aspect_ratio"]=="16:9"&&fields["negative_prompt"]=="noise"&&fields["fps"]=="24"&&fields["width"]=="672"&&
                fields["height"]=="384"&&fields["num_inference_steps"]=="50"&&fields["flow_shift"]=="12"&&
                fields["extra_params"]=="""{"task":"t2va","duration":5,"audio_flow_shift":3}"""&&posts.Last().Files.Length==0,
                "Text-to-video sends explicit H3 settings, including seed zero and the named aspect ratio");
            var path=Base+"/"+text.Id+"/content";
            using var range=new HttpRequestMessage(HttpMethod.Get,path);
            range.Headers.Range=new RangeHeaderValue(4,7);
            using var partial=await http.SendAsync(range);
            using var download=await http.GetAsync(path+"?download=true");
            check(partial.StatusCode==HttpStatusCode.PartialContent&&await partial.Content.ReadAsStringAsync()=="ftyp"&&
                download.Content.Headers.ContentDisposition?.DispositionType=="attachment"&&
                (await download.Content.ReadAsByteArrayAsync()).SequenceEqual(mp4),"Saved MP4 supports range playback and attachment download");
            var frames=Request(seed:"");Add(frames,"last","image/jpeg",9);Add(frames,"first","image/png",1);
            frames.Add(new StringContent("true"),"guided");frames.Add(new StringContent("Gulls"),"soundscape");frames.Add(new StringContent("None"),"music");
            var pair=await Finished(await Submit(frames));
            var submitted=posts.Last();
            var guided=submitted.Fields["prompt"];
            check(guided.Contains("<Picture 1> in [Shot 1] with 0.00 seconds")&&guided.Contains("<Picture 2> in [Shot 1] with 5.00 seconds")&&
                guided.Contains("integrated_multimodal_description: [Shot 1] Ocean waves")&&guided.Contains("overall_soundscape: Gulls")&&
                guided.Contains("non_diegetic_music: None")&&pair.Settings.EnginePrompt()==guided,
                "Guided H3 prompts use the selected duration, ordered frames and saved sound cues");
            check(pair.State=="Completed"&&pair.Settings.Seed.ToString()==submitted.Fields["seed"]&&submitted.Files.SequenceEqual(new byte[]{1,9})&&
                submitted.Keys.SequenceEqual(["input_references","input_references"])&&!submitted.Fields.ContainsKey("aspect_ratio")&&
                submitted.Fields["extra_params"].Contains("\"frame_indices\":[0,-1]"),"Keyframes use first/last order independent of selection order and save the chosen random seed");
            var last=Request("3");Add(last,"last","image/png",5);
            check((await Finished(await Submit(last))).State=="Completed"&&posts.Last().Route=="disk"&&posts.Last().Keys.Single()=="input_reference"&&
                posts.Last().Fields["extra_params"].Contains("\"frame_indices\":[-1]"),"A last frame alone targets FL2VA disk with the trailing index");
            var refs=Request("2");Add(refs,"references","video/mp4",4);Add(refs,"references","audio/wav",5);Add(refs,"references","image/png",6);
            foreach(var (name,value) in new[]{("guided","true"),("subjects","A sailboat in <Picture 1>"),("summary","Boat at sea"),
                ("retention","Keep the sail"),("soundscape","Soft wind"),("music","None")})refs.Add(new StringContent(value),name);
            var mixed=await Finished(await Submit(refs));
            check(mixed.State=="Completed"&&posts.Last().Route=="refs"&&
                posts.Last().Files.SequenceEqual(new byte[]{4,5,6})&&posts.Last().Fields["extra_params"].Contains("ref2va")&&
                !Directory.EnumerateFiles(directory,"*.input").Any(),"Mixed reference files retain order and are discarded after submission");
            var description=posts.Last().Fields["prompt"];
            check(mixed.Settings.Guide?.Retention=="Keep the sail"&&description.StartsWith("subject_definitions: A sailboat in <Picture 1>")&&
                description.Contains("summary: Boat at sea")&&description.Contains("retention_analysis: Keep the sail")&&
                description.Contains("detailed_description: [Shot 1] Ocean waves")&&description.EndsWith("non_diegetic_music: None"),
                "Guided reference prompts retain subject labels and instructions for how to use the media");
            var running=await Submit(Request(prompt:"Hold"));
            await Until(()=>posts.Count==5);
            var waiting=await Submit(Request());
            var stale=await Submit(Request());
            var snapshot=(await http.GetFromJsonAsync<VideoHistory>(Base))!;
            check(snapshot.Queue.Select(j=>j.State).SequenceEqual(["Rendering","Queued","Queued"])&&posts.Count==5&&maintenance.Active==3,
                "Only one H3 render is dispatched, with the rest visible in the server queue");
            await http.PostAsync(Base+"/"+waiting.Id+"/cancel",null);
            check((await Finished(waiting)).State=="Cancelled"&&posts.Count==5,"Cancelling a queued video never contacts the engine");
            instances[0]=instances[0] with{InstanceId="replacement"};
            await http.PostAsync(Base+"/"+running.Id+"/cancel",null);
            check((await Finished(running)).State=="Cancelled"&&deleted.Contains("holding")&&(await Finished(stale)).State=="Failed"&&
                posts.Count==5&&maintenance.Active==0,"Active cancellation deletes the Omni job and queued work cannot follow a replacement instance");
            foreach(var prompt in new[]{"Fail","Bad ID","Bad MP4"})
            {
                var failed=await Finished(await Submit(Request(prompt:prompt,instance:"replacement")));
                check(failed.State=="Failed"&&videos.Content(failed.Id)==null&&
                    !Directory.EnumerateFiles(directory,"*.part").Any(),"No partial video survives "+prompt);
            }
            check(pinned&&maintenance.Active==0,"Every Omni call pins workload and endpoint and releases the update guard");
            var interrupted=text with{Id=Guid.NewGuid().ToString("N"),State="Queued",Finished=null};
            File.WriteAllText(Path.Combine(directory,interrupted.Id+".pending"),JsonSerializer.Serialize(interrupted,JsonSerializerOptions.Web));
            File.WriteAllText(Path.Combine(directory,"dangling.input"),"temporary");
            var reopened=new VideoLab(directory,lab,new(gateway),maintenance);
            check(reopened.Content(text.Id)!=null&&reopened.List(0).History.Any(j=>j.Id==interrupted.Id&&j.State=="Interrupted")&&
                !File.Exists(Path.Combine(directory,"dangling.input"))&&reopened.List(0).Queue.Length==0,
                "Reopening Video lab keeps completed output and interrupts pending jobs without replaying uploads");
            check((await http.DeleteAsync(Base+"/"+text.Id)).StatusCode==HttpStatusCode.NoContent&&
                (await http.GetAsync(path)).StatusCode==HttpStatusCode.NotFound&&videos.Content("../outside")==null&&
                (await http.DeleteAsync(Base+"/bad-id")).StatusCode==HttpStatusCode.NotFound,"Deleting a result removes local media and rejects unknown file IDs");
            var dispatched=posts.Count;
            var hold=await Submit(Request(prompt:"Hold",instance:"replacement"));
            await Until(()=>posts.Count>dispatched);
            var queued=new List<VideoJob>();
            for(int i=0;i<7;i++)queued.Add(await Submit(Request(instance:"replacement")));
            check(await Rejected(Request(instance:"replacement"))&&posts.Count==dispatched+1&&maintenance.Active==8,
                "The eight-job limit includes the active video and does not dispatch waiting work");
            foreach(var job in queued)videos.Cancel(job.Id);
            videos.Cancel(hold.Id);
            await Until(()=>videos.List(0).Queue.Length==0);
            var firstPage=videos.List(0);var secondPage=videos.List(firstPage.History.Length);
            check(firstPage.More&&!secondPage.More&&firstPage.History.Length==12&&secondPage.History.Any(j=>j.Id==pair.Id)&&
                maintenance.Active==0,"Older videos remain reachable in paginated history after a full queue is cancelled");
        }
        finally
        {
            await server.StopAsync();await engine.StopAsync();
            Directory.Delete(root,true);
        }
    }
}
