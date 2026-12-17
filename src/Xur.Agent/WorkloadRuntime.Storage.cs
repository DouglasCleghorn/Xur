using Xur.Domain;
namespace Xur.Agent;

public sealed partial class WorkloadRuntime
{
    volatile DataStorageJob? serviceProgress;
    public StorageMoveState StorageMove()=>new(StorageMoveBusy,serviceProgress??storage.LastJob);

    public DataStorageStatus StorageStatus(DataStorageStatus status)
    {
        var services=Compute?.StorageServices()??[];
        // A stopping or unadopted receipt cannot be covered by an approval
        // to restart services. Wait for its owner to finish instead.
        var unknown=Definitions().Any(w=>Persisted(w)&&Compute?.Owns(w.Id,enabledOnly:true)!=true);
        return status with{Busy=StorageMoveBusy,PersistedBusy=unknown||services.Length>0,Services=unknown?null:services};
    }

    public async Task<string> MoveStorage(DataStorageRequest request,Action? completed=null,StorageService[]? approved=null)
    {
        if(!await gate.WaitAsync(0))throw new InvalidOperationException("Wait for the current workload change before moving storage.");
        try
        {
            if(StorageMoveBusy)throw new InvalidOperationException("A storage move is already running.");
            if(File.Exists("/var/lib/xur/app/maintenance"))throw new InvalidOperationException("Wait for the application update before moving storage.");
            approved??=[];
            if(!(Compute?.StorageServices()??[]).SequenceEqual(approved))
                throw new InvalidOperationException("Services changed. Review the storage move before stopping them.");
            if(Definitions().Any(w=>Compute?.Owns(w.Id,enabledOnly:true)!=true))
                throw new InvalidOperationException("Wait for all other workloads to stop before moving storage.");
            var id=Guid.NewGuid();
            storageMove=Task.Run(()=>RunStorageMove(request,id,approved,completed));
            return id.ToString("N");
        }
        finally{gate.Release();}
    }

    async Task RunStorageMove(DataStorageRequest request,Guid id,StorageService[] approved,Action? completed)
    {
        var jobId=id.ToString("N");
        var names=string.Join(", ",approved.Where(s=>!s.Failed).Select(s=>s.Name));
        var restoring=false;
        void Progress(string stage,string message)=>serviceProgress=new(jobId,stage,message,DateTimeOffset.UtcNow,[]);
        void Restarting()
        {
            restoring=true;
            Progress("Restarting","Restarting "+names+"…");
        }
        async Task Copy()
        {
            // Stops have released the mutation gate. Take it exclusively and
            // verify that no receipts remain before touching any storage.
            await gate.WaitAsync();
            try
            {
                if(Definitions().Length!=0)throw new InvalidOperationException("A workload is still present. Storage was not moved.");
                if(File.Exists("/var/lib/xur/app/maintenance"))throw new InvalidOperationException("Wait for the application update before moving storage.");
                serviceProgress=null;
                await storage.Move(request,id);
                completed?.Invoke();
            }
            finally{gate.Release();}
        }
        async Task<bool> Run()
        {
            if(Compute==null)await Copy();
            else await Compute.WithServicesStopped(approved,Copy,Restarting);
            return true;
        }
        try
        {
            if(names.Length>0)Progress("Stopping","Stopping "+names+"…");
            Exception? failure=null;
            try
            {
                // A T3 mode switch may run a Podman preflight of its own.
                if(T3Runtime==null)await Run();
                else await T3Runtime.ChangeSettings(Run);
            }
            catch(Exception error){failure=error;}
            var recorded=storage.LastJob;
            var job=recorded;
            if(job?.Id!=jobId)
            {
                var error=Redaction.Logs(failure?.Message??"Storage did not start. Review the move again.");
                job=new(jobId,"Failed",error,DateTimeOffset.UtcNow,[]);
            }
            if(failure!=null&&job.Stage=="Complete")
                job=job with{RestartError=Redaction.Logs(failure.Message)};
            if(restoring&&Compute!=null)
            {
                var (running,failed)=Compute.StorageRestartStatus(approved);
                if(failed.Length>0)
                    job=job with{RestartError="Could not restart "+string.Join(", ",failed)+". Check service status."};
                if(running.Length>0&&recorded?.Id==jobId)
                    job=job with{Message=job.Message+" Restarted "+string.Join(", ",running)+"."};
            }
            if(job!=recorded)await storage.RecordJob(job with{Updated=DateTimeOffset.UtcNow});
        }
        catch(Exception error){Console.Error.WriteLine("Storage move: "+Redaction.Logs(error.Message));}
        finally{serviceProgress=null;}
    }
}
