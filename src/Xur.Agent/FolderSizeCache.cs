using System.Text.Json.Serialization;
namespace Xur.Agent;

// Only scalar measurements live here. Directory listings are always read afresh.
public sealed class FolderSizeCache
{
    public record Size(long? Bytes,bool Partial,DateTimeOffset CapturedAt,bool Scanning=false,string? Error=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ScanId=null)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string,Size>? Children {get;init;}
    }
    sealed class Scan(string scope,string path)
    {
        public readonly string Id=Guid.NewGuid().ToString("N");
        public readonly string Scope=scope,Path=path;
        public readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DateTimeOffset CapturedAt;
        public Size Pending(Size? prior)=>(prior??new(null,false,DateTimeOffset.UtcNow)) with{Scanning=true,ScanId=Id};
    }
    readonly object gate=new();
    readonly Dictionary<string,Size> sizes=[];
    readonly Dictionary<string,Scan> scanned=[];
    readonly Dictionary<string,Scan> pending=[];
    readonly SemaphoreSlim workers=new(2);
    Size Snapshot(string scope,string path,Size size,bool children)=>
        children?size with{Children=Children(scope,path,size.CapturedAt)}:size;

    // Wait only for the requested scan. A late or reconnected viewer can still
    // collect the result until its cache entry is replaced or invalidated.
    public async Task<Size?> Result(string id,bool children,CancellationToken stop)
    {
        Scan? scan;
        lock(gate)scan=pending.Values.Concat(scanned.Values).FirstOrDefault(s=>s.Id==id);
        if(scan==null)return null;
        await scan.Finished.Task.WaitAsync(stop);
        lock(gate)
        {
            var key=scan.Scope+"\0"+scan.Path;
            if(scanned.GetValueOrDefault(key)!=scan||!sizes.TryGetValue(key,out var size)||size.CapturedAt!=scan.CapturedAt)return null;
            return Snapshot(scan.Scope,scan.Path,size,children);
        }
    }
    public async Task<Size> Get(string scope,string path,bool refresh,Func<Task<Dictionary<string,Size>>> scan,
        bool requireChildren=false,CancellationToken stop=default)
    {
        var key=scope+"\0"+path;
        while(true)
        {
            stop.ThrowIfCancellationRequested();
            Task available;
            lock(gate)
            {
                sizes.TryGetValue(key,out var prior);
                if(pending.TryGetValue(key,out var active))return Snapshot(scope,path,active.Pending(prior),requireChildren);
                if(!refresh&&prior!=null&&DateTimeOffset.UtcNow-prior.CapturedAt<TimeSpan.FromMinutes(30)&&
                    (!requireChildren||scanned.GetValueOrDefault(key)?.CapturedAt==prior.CapturedAt))
                    return Snapshot(scope,path,prior,requireChildren);
                if(pending.Count<64)
                {
                    var job=pending[key]=new(scope,path);
                    _=Task.Run(()=>Measure(key,job,scan));
                    return Snapshot(scope,path,job.Pending(prior),requireChildren);
                }
                // Backpressure only the initial request. Never send a scanning
                // response without an actual scan for the viewer to follow.
                available=Task.WhenAny(pending.Values.Select(job=>job.Finished.Task));
            }
            await available.WaitAsync(stop);
        }
    }

    async Task Measure(string key,Scan job,Func<Task<Dictionary<string,Size>>> scan)
    {
        await workers.WaitAsync();
        try
        {
            lock(gate){if(pending.GetValueOrDefault(key)!=job)return;}
            Dictionary<string,Size> result;
            try{result=await scan();}
            catch{result=new(){[job.Path]=new(null,true,DateTimeOffset.UtcNow,Error:"Could not measure folder. Refresh to retry.")};}
            lock(gate)
            {
                if(pending.GetValueOrDefault(key)!=job)return;
                foreach(var item in result)
                {
                    var itemKey=job.Scope+"\0"+item.Key;
                    if(sizes.Count>=2048&&!sizes.ContainsKey(itemKey))
                    {
                        var oldest=sizes.MinBy(x=>x.Value.CapturedAt).Key;
                        sizes.Remove(oldest);
                        scanned.Remove(oldest);
                    }
                    sizes[itemKey]=item.Value;
                }
                // A preloaded child's total does not mean its own children were scanned.
                if(result.TryGetValue(job.Path,out var measured)&&sizes.ContainsKey(key))
                {
                    job.CapturedAt=measured.CapturedAt;
                    scanned[key]=job;
                }
            }
        }
        finally
        {
            lock(gate)
            {
                if(pending.GetValueOrDefault(key)==job)pending.Remove(key);
                job.Finished.TrySetResult();
            }
            workers.Release();
        }
    }
    public Dictionary<string,Size> Children(string scope,string path,DateTimeOffset capturedAt)
    {
        var prefix=scope+"\0"+(path.Length==0?"":path+"/");
        lock(gate)
        {
            var children=sizes.Where(item=>item.Key.StartsWith(prefix,StringComparison.Ordinal)&&item.Value.CapturedAt>=capturedAt)
                .Select(item=>(Name:item.Key[prefix.Length..],item.Value)).Where(item=>item.Name.Length>0&&!item.Name.Contains('/'))
                .ToDictionary(item=>item.Name,item=>item.Value,StringComparer.Ordinal);
            foreach(var (key,job) in pending)
            {
                if(!key.StartsWith(prefix,StringComparison.Ordinal))continue;
                var name=key[prefix.Length..];if(name.Length==0||name.Contains('/'))continue;
                sizes.TryGetValue(key,out var prior);
                children[name]=job.Pending(prior);
            }
            return children;
        }
    }
    public void Invalidate()
    {
        lock(gate)
        {
            foreach(var job in pending.Values)job.Finished.TrySetResult();
            pending.Clear();
            sizes.Clear();
            scanned.Clear();
        }
    }
}
