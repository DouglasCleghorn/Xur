using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed partial class ProfileManager
{
    sealed record StorageJournal(StorageTransfer Status,string? ProfileId,long? Revision,ProfileSwitchOrigin Origin);
    volatile StorageJournal? storageJournal=store.Get<StorageJournal>("storage-transfer","current");
    public StorageTransfer? Transfer=>storageJournal?.Status;

    // Only the initial intent, accepted agent job ID and terminal result need
    // durable checkpoints. Intermediate progress is available from the agent.
    void SaveStorage(StorageJournal journal)
    {
        store.Put("storage-transfer","current",journal);
        storageJournal=journal;
    }

    static async Task<T> StoragePost<T>(HttpClient agent,string path,object request)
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
    async Task<StorageReview> CheckStorage(HttpClient agent,DataStorageRequest request,StorageApproval? approval,ProfileSwitchOrigin? origin=null)
    {
        if(request==null||string.IsNullOrEmpty(request.Destination))throw new InvalidOperationException("Select a destination.");
        var locations=await agent.GetFromJsonAsync<DataStorageStatus>("/storage/locations")??throw new InvalidOperationException("Storage locations unavailable.");
        if(locations.Busy)throw new InvalidOperationException("A storage move is already running.");
        var services=locations.Services??[];
        if(locations.PersistedBusy&&services.Length==0)
            throw new InvalidOperationException("A service is still stopping or unavailable for automatic restart. Check services and review the move again.");
        StorageEstimate? estimate=null;
        if(request.Group=="containers")
        {
            var current=locations.Groups.SingleOrDefault(g=>g.Id=="containers");
            if(current==null||current.Error!=null)throw new InvalidOperationException(current?.Error??"Container storage is unavailable.");
            if(request.Items!=null||!request.RemoveSource||current.Selection==request.Destination||
                request.Destination!="system"&&!locations.Drives.Any(d=>d.Uuid==request.Destination))
                throw new InvalidOperationException("Choose another local drive and confirm removal of the verified original container store.");
            estimate=await StoragePost<StorageEstimate>(agent,"/storage/estimate",request);
        }
        else if(request.Group=="items")estimate=await StoragePost<StorageEstimate>(agent,"/storage/estimate",request);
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
            if(observed.ConsoleClients is {Length:>0})
                throw new InvalidOperationException("Quit the console thin clients before moving storage.");
            if(active==null&&observed.Instances.Length>0)
                throw new InvalidOperationException("Unload the remaining workloads in Profiles before moving data.");
            var protection=estimate?.Protection;
            var digest=Canonical.Hash(new{request,active,services,protection,Epoch,observed.Generation,locations.DefaultSelection,Groups=locations.Groups.Select(g=>new{g.Id,g.Selection,g.Paths}),Job=locations.Job?.Id});
            if(approval!=null)
            {
                if(approval.Digest!=digest)throw new InvalidOperationException("The profile, services or storage changed. Review the move again.");
                if(!approval.StopAndRestart&&(active!=null||services.Length>0))
                    throw new InvalidOperationException("Confirm that Xur can stop and restart the listed workloads before moving storage.");
                if(approval.ProtectDrive!=(protection!=null))
                    throw new InvalidOperationException("Review and confirm the shared drive protection setting before moving storage.");
                // Finish this separately approved change before recording an intent
                // to unload anything. Recovery must never repeat a permission change.
                if(protection!=null)
                {
                    if(request.Group!="containers"||request.Destination=="system")throw new InvalidOperationException("Invalid drive protection request.");
                    if(!await StoragePost<bool>(agent,"/storage/protect-container-drive",new ProtectDriveRequest(request.Destination,protection.Digest)))
                        throw new InvalidOperationException("Drive protection could not be verified. Review the move again.");
                }
                var status=new StorageTransfer(Guid.NewGuid().ToString("N"),"Preparing","Preparing the storage move…",true);
                SaveStorage(new(status,active?.Id,active?.Revision,origin!));
            }
            return new(request,active?.Name,digest,estimate,services,active?.Workloads.Select(w=>w.Name).ToArray()??[]);
        }
        finally{gate.Release();}
    }
    public Task<StorageReview> ReviewStorage(HttpClient agent,DataStorageRequest request)=>CheckStorage(agent,request,null);

    public async Task<StorageTransfer> StartStorage(HttpClient agent,StorageApproval approval,ProfileSwitchOrigin origin,CancellationToken stopping=default)
    {
        if(string.IsNullOrEmpty(approval?.Digest))throw new InvalidOperationException("Review the move before confirming it.");
        var review=await CheckStorage(agent,approval.Request,approval,origin);
        var started=storageJournal!;
        _=Task.Run(()=>RunStorage(agent,started,new(review.Request,review.Services),stopping));
        return started.Status;
    }

    // Called once at startup. A restart must never resubmit a destructive request.
    public Task RecoverStorage(HttpClient agent,CancellationToken stopping=default)=>
        storageJournal is {Status.Busy:true} pending?RunStorage(agent,pending,null,stopping):Task.CompletedTask;

    async Task SwitchForStorage(ProfilePlan plan,ProfileSwitchOrigin origin)
    {
        await Apply(new(plan.Id,plan.Digest),origin,true);
        await Wait();
        var operation=(await State()).Operation;
        if(operation?.Id!=plan.Id||operation.Stage!="Complete")
            throw new InvalidOperationException(operation?.Error??"The profile change did not finish.");
    }

    async Task RunStorage(HttpClient agent,StorageJournal journal,StorageExecution? request,CancellationToken stopping)
    {
        string? jobId=journal.Status.JobId;
        void Report(string stage,string message,bool busy=true)
        {
            journal=journal with{Status=new(journal.Status.Id,stage,message,busy,jobId)};
            if(busy)storageJournal=journal;
        }
        async Task Checkpoint()
        {
            await gate.WaitAsync();
            try{SaveStorage(journal);}
            finally{gate.Release();}
        }
        try
        {
            var success=false;
            string? result=null;
            if(request!=null)
            {
                if(journal.ProfileId!=null)
                {
                    var unload=await PreviewUnload(true);
                    Report("Unloading","Unloading "+unload.Target.Name+"…");
                    await SwitchForStorage(unload,journal.Origin);
                }
                stopping.ThrowIfCancellationRequested();
                Report("Preparing","Preparing storage…");
                try
                {
                    var accepted=await StoragePost<JsonElement>(agent,"/storage/move",request);
                    jobId=accepted.GetProperty("id").GetString();
                    Report("Preparing","Waiting for the storage service…");
                    await Checkpoint();
                }
                catch(InvalidOperationException e){result=e.Message;}
                catch(Exception e)when(e is HttpRequestException or IOException or TaskCanceledException or JsonException)
                {
                    // A lost response does not tell us if the agent started the job.
                    // Wait for confirmed idle before attempting a profile change.
                    Report("Reconnecting","Checking whether the storage move started…");
                }
            }
            while(result==null)
            {
                StorageMoveState move;
                try
                {
                    move=await agent.GetFromJsonAsync<StorageMoveState>("/storage/move",stopping)??throw new IOException("Storage status unavailable.");
                }
                catch(Exception e)when(e is HttpRequestException or IOException or TaskCanceledException or JsonException)
                {
                    Report("Reconnecting","Waiting for the storage service…");
                    await Task.Delay(3000,stopping);
                    continue;
                }
                if(move.Job is {} job&&job.Id==jobId)
                {
                    if(!move.Busy)
                    {
                        success=job.Stage=="Complete"&&job.RestartError==null;
                        result=job.RestartError==null?job.Message:job.Message+" "+job.RestartError;
                        break;
                    }
                    Report(job.Stage,job.Message);
                }
                else if(!move.Busy)
                {
                    result="The transfer was interrupted before its result could be confirmed. Check the selected locations.";
                    break;
                }
                else Report("Reconnecting","Waiting for the current storage job to finish…");
                await Task.Delay(1000,stopping);
            }
            stopping.ThrowIfCancellationRequested();
            if(request==null)
            {
                // A crash can also interrupt the unload or reload journal.
                await ResumeCore(automatic:true,storage:true);
                await Wait();
            }
            if(journal.ProfileId is {} profileId)
            {
                var state=await State();
                var saved=state.Profiles.SingleOrDefault(p=>p.Id==profileId);
                if(saved==null||saved.Revision!=journal.Revision||
                    state.Active is {} active&&(active.Id!=profileId||active.Revision!=journal.Revision))
                    throw new InvalidOperationException("The saved or active profile changed. Check Profiles before loading it.");
                if(state.Active==null)
                {
                    Report("Restoring","Reloading "+saved.Name+"…");
                    try{await SwitchForStorage(await Preview(profileId,true),journal.Origin);}
                    catch(Exception e)
                    {
                        Report("Failed",result+" Could not reload "+saved.Name+". Check Profiles. "+Redaction.Logs(e.Message),false);
                        await Checkpoint();
                        return;
                    }
                    result+=" Reloaded "+saved.Name+".";
                }
                else result+=" "+saved.Name+" is active.";
            }
            Report(success?"Complete":"Failed",result,false);
        }
        catch(OperationCanceledException)when(stopping.IsCancellationRequested){return;}
        catch(Exception e)
        {
            Report("Failed","Check Storage manager and Profiles before retrying. "+Redaction.Logs(e.Message),false);
        }
        await Checkpoint();
    }
}
