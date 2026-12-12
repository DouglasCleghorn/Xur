using Xur.Domain;

namespace Xur.Agent;

// Reads only await the first observation after startup or a change. One worker
// per update type refreshes independently of the number of consoles and tabs.
public sealed class UpdateStatusCache<T>(string name, Func<CancellationToken,Task<T>> observe,
    Func<T,bool> busy, ApplicationLog log, string? stateDirectory=null) : BackgroundService where T:class
{
    readonly object gate=new();
    readonly SemaphoreSlim wake=new(0,1);
    TaskCompletionSource<T?> snapshot=new(TaskCreationOptions.RunContinuationsAsynchronously);
    long generation;

    public T? Current
    {
        get {lock(gate)return snapshot.Task.IsCompletedSuccessfully?snapshot.Task.Result:null;}
    }

    public async Task<T> Read(CancellationToken stop=default)
    {
        Task<T?> current;
        lock(gate)current=snapshot.Task;
        return await current.WaitAsync(stop) ?? throw new InvalidOperationException(name+" status is unavailable.");
    }

    public void Invalidate()
    {
        lock(gate)
        {
            generation++;
            if(snapshot.Task.IsCompleted)snapshot=new(TaskCreationOptions.RunContinuationsAsynchronously);
            if(wake.CurrentCount==0)wake.Release();
        }
    }

    DateTime LastChange()
    {
        if(stateDirectory==null)return default;
        try{return Directory.GetLastWriteTimeUtc(stateDirectory);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return default;}
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var failed=false;
        try
        {
            while(!stop.IsCancellationRequested)
            {
                long started;
                lock(gate){started=generation;wake.Wait(0);}
                var modified=LastChange();
                T? value=null;
                try
                {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(TimeSpan.FromSeconds(45));
                    value=await observe(deadline.Token);
                    failed=false;
                }
                catch(Exception e) when(!stop.IsCancellationRequested)
                {
                    if(!failed)log.Write("Updates",LogLevel.Warning,name+" status unavailable: "+Redaction.Logs(e.Message));
                    failed=true;
                }
                lock(gate)
                {
                    // A change during the probe supersedes its result. Keep all
                    // cold readers waiting for the replacement observation.
                    if(started!=generation)continue;
                    if(snapshot.Task.IsCompleted)snapshot=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    snapshot.SetResult(value);
                }
                if(value==null || busy(value))await wake.WaitAsync(TimeSpan.FromSeconds(value==null?5:2),stop);
                else
                {
                    // Updaters atomically rename their receipts. A cheap directory
                    // timestamp check catches timer jobs and desktop skips promptly.
                    for(var i=0;i<15;i++)
                        if(await wake.WaitAsync(TimeSpan.FromSeconds(2),stop) || LastChange()!=modified)break;
                }
            }
        }
        finally{lock(gate)snapshot.TrySetCanceled(stop);}
    }
}
