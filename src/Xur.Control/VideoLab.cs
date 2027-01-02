using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public record VideoTarget(string WorkloadId,string InstanceId,string Name,string Variant,string Revision,int GpuCount)
{
    public static VideoTarget From(LabTarget t)=>new(t.Workload.Id,t.Instance.InstanceId,t.Workload.Name,
        ModelLaunchSettings.VideoVariant(t.Workload.Recipe)!,t.Workload.Recipe.Hub!.Revision,t.Workload.Gpus.Length);
}

public record VideoJob(string Id,VideoTarget Target,VideoSettings Settings,string State,DateTimeOffset Created,
    DateTimeOffset? Started=null,DateTimeOffset? Finished=null,string? Error=null);
public record VideoHistory(long Version,VideoJob[] Queue,VideoJob[] History,bool More,string? Warning);

public sealed class VideoLab
{
    const int PageSize=12;
    readonly string directory;
    readonly ModelLab models;
    readonly OmniVideoClient client;
    readonly ApplicationMaintenance maintenance;
    readonly CancellationToken shutdown;
    readonly object gate=new();
    readonly SemaphoreSlim slots=new(8,8);
    readonly List<Render> queue=[];
    readonly List<VideoJob> unsaved=[];
    bool draining;
    const string SaveError="Some video results could not be saved. Check free space, then refresh to retry.";
    readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    long version;
    public long Version {get{lock(gate)return version;}}

    sealed class Render(VideoJob job,LabTarget target,MultipartFormDataContent content,CancellationToken shutdown)
    {
        public VideoJob Job=job;
        public readonly LabTarget Target=target;
        public readonly MultipartFormDataContent Content=content;
        public readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(shutdown);
    }

    public VideoLab(string directory,ModelLab models,OmniVideoClient client,ApplicationMaintenance maintenance,CancellationToken shutdown=default)
    {
        this.directory=directory;this.models=models;this.client=client;this.maintenance=maintenance;this.shutdown=shutdown;
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        // Never replay a request against a new instance after restarting Xur.
        foreach(var pattern in new[]{"*.input","*.part","*.tmp"})
            foreach(var path in Directory.EnumerateFiles(directory,pattern))File.Delete(path);
        foreach(var path in Directory.EnumerateFiles(directory,"*.pending"))
        {
            if(Read(path) is not {} job)continue;
            if(File.Exists(PathFor(job.Id,".json"))){File.Delete(path);continue;}
            var complete=File.Exists(PathFor(job.Id,".mp4"));
            var recovered=job with{State=complete?"Completed":"Interrupted",Finished=DateTimeOffset.UtcNow,
                Error=complete?null:"Xur restarted before this job finished. Check the workload before retrying."};
            if(!Archive(recovered))unsaved.Add(recovered);
        }
    }

    string PathFor(string id,string extension)=>Path.Combine(directory,id+extension);
    VideoJob? Read(string path)
    {
        try
        {
            var job=JsonSerializer.Deserialize<VideoJob>(File.ReadAllText(path),json);
            return job!=null&&Guid.TryParseExact(job.Id,"N",out _)&&Path.GetFileNameWithoutExtension(path)==job.Id?job:null;
        }
        catch(Exception e)when(e is JsonException or IOException){return null;}
    }
    void Write(VideoJob job,string extension)
    {
        var temp=PathFor(job.Id,".tmp");
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            JsonSerializer.Serialize(stream,job,json);
            stream.Flush(true);
        }
        File.Move(temp,PathFor(job.Id,extension),true);
    }

    public async Task<VideoTarget[]> Targets(CancellationToken stop)=>
        (await models.VideoTargets(stop)).Select(VideoTarget.From).ToArray();

    public VideoHistory List(int offset)
    {
        lock(gate)
        {
            RetrySaves();
            var history=new DirectoryInfo(directory).EnumerateFiles("*.json")
                .OrderByDescending(f=>f.LastWriteTimeUtc).ThenBy(f=>f.Name).Skip(Math.Max(0,offset))
                .Take(PageSize+1).ToArray();
            return new(version,queue.Select(r=>r.Job).ToArray(),history.Take(PageSize).Select(f=>Read(f.FullName))
                .OfType<VideoJob>().ToArray(),history.Length>PageSize,unsaved.Count>0?SaveError:null);
        }
    }

    public string? Content(string id)
    {
        if(!Guid.TryParseExact(id,"N",out _))return null;
        lock(gate)
        {
            var path=PathFor(id,".mp4");
            return File.Exists(path)&&Read(PathFor(id,".json"))?.State=="Completed"?path:null;
        }
    }

    public bool Delete(string id)
    {
        if(!Guid.TryParseExact(id,"N",out _))return false;
        lock(gate)
        {
            if(!File.Exists(PathFor(id,".json")))return false;
            File.Delete(PathFor(id,".mp4"));
            File.Delete(PathFor(id,".json"));
            version++;
            return true;
        }
    }

    public async Task<VideoJob> Enqueue(IFormCollection form,CancellationToken stop)
    {
        var target=(await models.VideoTargets(stop)).FirstOrDefault(t=>t.Workload.Id==form["workloadId"].ToString()&&
            t.Instance.InstanceId==form["instanceId"].ToString())??
            throw new InvalidOperationException("The selected H3 workload is unavailable or has changed. Refresh the running models.");
        var info=VideoTarget.From(target);
        var request=new H3VideoRequest(form,info.Variant);
        if(!slots.Wait(0))throw new InvalidOperationException("The video queue is full. Wait for a job to finish or cancel one.");
        if(!maintenance.Enter()){slots.Release();throw new InvalidOperationException("An update is in progress. Try again after it completes.");}
        var job=new VideoJob(Guid.NewGuid().ToString("N"),info,request.Settings,"Queued",DateTimeOffset.UtcNow);
        MultipartFormDataContent? content=null;
        try
        {
            content=await request.Stage(directory,job.Id,stop);
            lock(gate)
            {
                shutdown.ThrowIfCancellationRequested();
                RetrySaves();
                if(unsaved.Count>0)throw new InvalidOperationException(SaveError);
                Write(job,".pending");
                queue.Add(new(job,target,content,shutdown));
                version++;
                if(!draining){draining=true;_=Task.Run(Drain);}
                return job;
            }
        }
        catch{content?.Dispose();maintenance.Exit();slots.Release();throw;}
    }

    public void Cancel(string id)
    {
        lock(gate)
        {
            var render=queue.SingleOrDefault(r=>r.Job.Id==id)??throw new InvalidOperationException("This video job is no longer active.");
            if(render.Job.State=="Queued")Finish(render,"Cancelled",null);
            else
            {
                render.Job=render.Job with{State="Cancelling"};
                version++;
                render.Stop.Cancel();
            }
        }
    }

    void RetrySaves()
    {
        if(unsaved.RemoveAll(Archive)>0)version++;
    }

    bool Archive(VideoJob job)
    {
        try
        {
            if(job.State=="Completed"&&!File.Exists(PathFor(job.Id,".mp4")))
                File.Move(PathFor(job.Id,".part"),PathFor(job.Id,".mp4"));
            else File.Delete(PathFor(job.Id,".part"));
            Write(job,".json");
            File.Delete(PathFor(job.Id,".pending"));
            return true;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }

    void Finish(Render render,string state,string? error)
    {
        var job=render.Job with{State=state,Error=error,Finished=DateTimeOffset.UtcNow};
        if(!Archive(job))unsaved.Add(job);
        queue.Remove(render);
        version++;
        render.Content.Dispose();
        render.Stop.Dispose();
        maintenance.Exit();
        slots.Release();
    }

    async Task Drain()
    {
        while(true)
        {
            Render render;
            lock(gate)
            {
                if(queue.Count==0){draining=false;return;}
                render=queue[0];
                render.Job=render.Job with{State="Rendering",Started=DateTimeOffset.UtcNow};
                render.Stop.CancelAfter(TimeSpan.FromHours(6));
                version++;
            }
            string state="Completed";string? error=null;
            try
            {
                // A profile may have been switched since this job was queued.
                var target=render.Target;
                var ready=await models.VideoTargets(render.Stop.Token);
                if(!ready.Any(t=>t.Instance.InstanceId==target.Instance.InstanceId&&t.Workload.Id==target.Workload.Id&&
                    t.Instance.Fingerprint==target.Instance.Fingerprint&&t.Instance.Endpoint==target.Instance.Endpoint&&t.Workload.Route==target.Workload.Route))
                    throw new InvalidOperationException("The original H3 workload stopped or changed. Load it again and reuse the settings.");
                await client.Render(target,render.Content,PathFor(render.Job.Id,".part"),render.Stop.Token);
            }
            catch(OperationCanceledException)
            {
                state="Stopped";
            }
            catch(Exception e)
            {
                state="Failed";
                error=e is InvalidOperationException?e.Message:"Unable to render or save the video. Check the workload logs and free disk space.";
            }
            lock(gate)
            {
                if(shutdown.IsCancellationRequested){state="Interrupted";error="Xur stopped during this render.";}
                else if(render.Job.State=="Cancelling"&&state!="Failed")state="Cancelled";
                else if(state=="Stopped"){state="Failed";error="The video request timed out. Check the workload logs.";}
                Finish(render,state,error);
            }
        }
    }
}
