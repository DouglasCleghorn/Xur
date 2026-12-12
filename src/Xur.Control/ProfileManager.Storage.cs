using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed partial class ProfileManager
{
    volatile StorageTransfer? transfer;
    public StorageTransfer? Transfer=>transfer;

    static async Task<T> StoragePost<T>(HttpClient agent,string path,DataStorageRequest request)
    {
        using var response=await agent.PostAsJsonAsync(path,request);
        if(!response.IsSuccessStatusCode)
        {
            var error=await response.Content.ReadFromJsonAsync<JsonElement>();
            throw new InvalidOperationException(error.TryGetProperty("error",out var message)?message.GetString():"The storage request failed.");
        }
        return await response.Content.ReadFromJsonAsync<T>()??throw new InvalidOperationException("The storage operation has no result.");
    }

    // Bind the confirmation to the observed profile revision and storage selections.
    // Free bytes can fluctuate between preview and approval. Recheck capacity instead
    // of including that volatile measurement in the confirmation digest.
    async Task<(StorageReview Review,Profile? Active)> CheckStorage(HttpClient agent,DataStorageRequest request,string? approval)
    {
        if(request==null||string.IsNullOrEmpty(request.Destination))throw new InvalidOperationException("Select a destination.");
        var locations=await agent.GetFromJsonAsync<DataStorageStatus>("/storage/locations")??throw new InvalidOperationException("Storage locations unavailable.");
        if(locations.Busy)throw new InvalidOperationException("A storage move is already running.");
        var service=await agent.GetFromJsonAsync<T3CodeStatus>("/t3-code/status");
        if(service==null||service.Enabled||service.State is "Running" or "Starting" or "Stopping")
            throw new InvalidOperationException("Disable T3 Code before moving storage.");
        StorageEstimate? estimate=null;
        if(request.Group=="items")estimate=await StoragePost<StorageEstimate>(agent,"/storage/estimate",request);
        else
        {
            var group=locations.Groups.FirstOrDefault(g=>g.Id==request.Group);
            if(request.Items!=null||request.RemoveSource||group==null&&request.Group!="default")
                throw new InvalidOperationException("Select a storage group.");
            if((group?.Selection??locations.DefaultSelection)==request.Destination)
                throw new InvalidOperationException("This storage location is already selected.");
            if(request.Destination!="system"&&!(group!=null&&request.Destination=="inherit")&&
                !locations.Drives.Any(d=>d.Uuid==request.Destination)&&
                !(request.Group=="models"&&(locations.NetworkShares??[]).Any(s=>s.Connection.Id==request.Destination&&!s.Connection.ReadOnly)))
                throw new InvalidOperationException("Select an available destination.");
        }

        await gate.WaitAsync();
        try
        {
            Idle();
            var active=store.Get<Profile>("active","current");
            if(active!=null&&store.Get<Profile>("profile",active.Id)?.Revision!=active.Revision)
                throw new InvalidOperationException("The active profile has newer saved changes. Load its saved version or unload it before moving data.");
            var observed=await runtime.Observe();
            if(active==null&&observed.Instances.Length>0)
                throw new InvalidOperationException("Unload the remaining workloads in Profiles before moving data.");
            var digest=Canonical.Hash(new{request,active,Epoch,observed.Generation,locations.DefaultSelection,Groups=locations.Groups.Select(g=>new{g.Id,g.Selection,g.Paths}),Job=locations.Job?.Id});
            if(approval!=null&&approval!=digest)throw new InvalidOperationException("The profile or storage changed. Review the move again.");
            if(approval!=null)transfer=new(Guid.NewGuid().ToString("N"),"Preparing","Preparing the storage move…",true);
            return (new(request,active?.Name,digest,estimate),active);
        }
        finally{gate.Release();}
    }
    public async Task<StorageReview> ReviewStorage(HttpClient agent,DataStorageRequest request)=>(await CheckStorage(agent,request,null)).Review;

    public async Task<StorageTransfer> StartStorage(HttpClient agent,StorageApproval approval,ProfileSwitchOrigin origin)
    {
        if(string.IsNullOrEmpty(approval?.Digest))throw new InvalidOperationException("Review the move before confirming it.");
        var (_,active)=await CheckStorage(agent,approval.Request,approval.Digest);
        var started=transfer!;
        _=Task.Run(()=>RunStorage(agent,approval.Request,active,origin,started.Id));
        return started;
    }
    async Task SwitchForStorage(ProfilePlan plan,ProfileSwitchOrigin origin)
    {
        await Apply(new(plan.Id,plan.Digest),origin,true);
        await Wait();
        var operation=(await State()).Operation;
        if(operation?.Id!=plan.Id||operation.Stage!="Complete")
            throw new InvalidOperationException(operation?.Error??"The profile change did not finish.");
    }
    async Task RunStorage(HttpClient agent,DataStorageRequest request,Profile? active,ProfileSwitchOrigin origin,string id)
    {
        string? jobId=null;
        void Report(string stage,string message,bool busy=true)=>transfer=new(id,stage,message,busy,jobId);
        try
        {
            if(active!=null)
            {
                Report("Unloading","Unloading "+active.Name+"…");
                await SwitchForStorage(await PreviewUnload(true),origin);
            }
            string result;
            bool success=false;
            try
            {
                Report("Preparing","Preparing storage…");
                var accepted=await StoragePost<JsonElement>(agent,"/storage/locations",request);
                jobId=accepted.GetProperty("id").GetString();
                var retries=0;
                while(true)
                {
                    StorageMoveState move;
                    try
                    {
                        move=await agent.GetFromJsonAsync<StorageMoveState>("/storage/move")??throw new IOException("Storage status unavailable.");
                        retries=0;
                    }
                    catch(Exception e) when((e is HttpRequestException or IOException or TaskCanceledException)&&++retries<=5)
                    {
                        Report("Reconnecting","Waiting for the storage service…");
                        await Task.Delay(2000);
                        continue;
                    }
                    if(move.Job is {} job&&job.Id==jobId)
                    {
                        if(!move.Busy){success=job.Stage=="Complete";result=job.Message;break;}
                        Report(job.Stage,job.Message);
                    }
                    else if(!move.Busy)throw new IOException("Storage result unavailable.");
                    await Task.Delay(1000);
                }
            }
            catch(InvalidOperationException e){result=e.Message;}
            if(active!=null)
            {
                Report("Restoring","Reloading "+active.Name+"…");
                try
                {
                    await SwitchForStorage(await Preview(active.Id,true),origin);
                    result+=" Reloaded "+active.Name+".";
                }
                catch(Exception e)
                {
                    Report("Failed",result+" Could not reload "+active.Name+". Check Profiles. "+Redaction.Logs(e.Message),false);
                    return;
                }
            }
            Report(success?"Complete":"Failed",result,false);
        }
        catch(Exception e)
        {
            Report("Failed","Check Storage manager and Profiles before retrying. "+Redaction.Logs(e.Message),false);
        }
    }
}
