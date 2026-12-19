using Xur.Agent;
public static class FolderSizeCacheTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var cache=new FolderSizeCache();var calls=0;
        var release=new TaskCompletionSource<Dictionary<string,FolderSizeCache.Size>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Dictionary<string,FolderSizeCache.Size>> Scan(){Interlocked.Increment(ref calls);return release.Task;}
        var started=await cache.Get("home","folder",false,Scan,requireChildren:true);
        check(started.Scanning&&Guid.TryParseExact(started.ScanId,"N",out _),"Folder sizes start in background with an opaque scan ID");
        var watch=cache.Result(started.ScanId!,true,default);
        var second=await cache.Get("home","folder",true,Scan);
        check(second.ScanId==started.ScanId&&!watch.IsCompleted,"Concurrent requests follow the same pending scan");
        using var detached=new CancellationTokenSource();
        var cancelled=cache.Result(started.ScanId!,false,detached.Token);
        detached.Cancel();
        try{await cancelled;throw new Exception("A detached viewer kept waiting.");}
        catch(OperationCanceledException){}
        check(!watch.IsCompleted&&await cache.Result(Guid.NewGuid().ToString("N"),false,default)==null,
            "Disconnecting one viewer leaves the scan running and unknown IDs return no data");
        var capturedAt=DateTimeOffset.UtcNow;
        release.SetResult(new(){["folder"]=new(120,false,capturedAt),["folder/child"]=new(80,false,capturedAt),["folder/child/deeper"]=new(40,false,capturedAt),["folder/old"]=new(10,false,capturedAt.AddMinutes(-1))});
        var delivered=await watch.WaitAsync(TimeSpan.FromSeconds(5));
        check(delivered is {Bytes:120,Scanning:false,Children.Count:1}&&delivered.Children["child"].Bytes==80,
            "Completion delivers the total and its immediate children together");
        check(await cache.Result(started.ScanId!,false,default) is {Bytes:120,Children:null},"A late viewer can collect the scalar result without its children");
        check(calls==1&&(await cache.Get("home","folder/child",false,Scan)).Bytes==80,"Concurrent scans are deduplicated and immediate child sizes are preloaded");
        var children=cache.Children("home","folder",capturedAt);
        check(children.Count==1&&children["child"].Bytes==80&&cache.Children("other","folder",capturedAt).Count==0,"Batched sizes include only current direct children within the selected scope");
        var childRefresh=new TaskCompletionSource<Dictionary<string,FolderSizeCache.Size>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var child=await cache.Get("home","folder/child",false,()=>childRefresh.Task,requireChildren:true);
        check(child.Scanning,"Drilling into a preloaded child starts its own scan to measure grandchildren");
        var parent=await cache.Get("home","folder",false,Scan,requireChildren:true);
        check(parent.Children!["child"].Scanning&&parent.Children["child"].ScanId==child.ScanId&&child.ScanId!=started.ScanId,
            "A cached parent supplies its pending child's own scan ID");
        childRefresh.SetResult(new(){["folder/child"]=new(90,false,capturedAt.AddSeconds(1))});
        await cache.Result(child.ScanId!,false,default).WaitAsync(TimeSpan.FromSeconds(5));
        check(cache.Children("home","folder",capturedAt)["child"].Bytes==90,"A parent batch includes newer child measurements after refresh");
        check(!(await cache.Get("home","folder/child",false,Scan,requireChildren:true)).Scanning,"A completed scan with no child folders is reused without rescanning");
        var next=new TaskCompletionSource<Dictionary<string,FolderSizeCache.Size>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh=await cache.Get("home","folder",true,()=>next.Task);
        var oldResult=cache.Result(refresh.ScanId!,true,default);
        check((await cache.Get("home","folder",false,Scan)).Scanning,"Explicit size refresh starts a new scan");
        cache.Invalidate();next.SetResult(new(){["folder"]=new(999,false,DateTimeOffset.UtcNow)});
        check(await oldResult.WaitAsync(TimeSpan.FromSeconds(5))==null&&await cache.Result(child.ScanId!,false,default)==null,
            "Invalidation releases waiters and expires both pending and completed scan IDs");
        check(cache.Children("home","folder",capturedAt).Count==0,"Invalidation also clears batched sibling sizes");
        var last=new TaskCompletionSource<Dictionary<string,FolderSizeCache.Size>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var value=await cache.Get("home","folder",false,()=>last.Task);
        check(value.Bytes==null&&value.Scanning,"A mutation invalidates sizes and discards older in-flight scan results");
        last.SetResult(new(){["folder"]=new(20,true,DateTimeOffset.UtcNow)});
        check(await cache.Result(value.ScanId!,false,default).WaitAsync(TimeSpan.FromSeconds(5)) is {Bytes:20,Partial:true},
            "Partial measurements retain their lower-bound status");

        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for(int i=0;i<64;i++)
        {
            var path="row-"+i;
            await cache.Get("home",path,false,async()=>{await ready.Task;return new(){[path]=new(1,false,DateTimeOffset.UtcNow)};});
        }
        var overflow=cache.Get("home","next",false,()=>throw new IOException("scan failed"));
        check(!overflow.IsCompleted,"A full queue waits for room without asking the browser to poll");
        using var leaving=new CancellationTokenSource();
        var abandoned=cache.Get("home","abandoned",false,Scan,stop:leaving.Token);
        leaving.Cancel();
        try{await abandoned;throw new Exception("An abandoned request remained queued.");}
        catch(OperationCanceledException){}
        check(abandoned.IsCanceled,"Leaving a listing cancels a waiting request before it can start a scan");
        ready.SetResult();
        var queued=await overflow.WaitAsync(TimeSpan.FromSeconds(5));
        check(queued.ScanId!=null&&await cache.Result(queued.ScanId,false,default).WaitAsync(TimeSpan.FromSeconds(5)) is {Scanning:false,Error:not null},
            "Queued work receives a usable ID and reports failure to the waiting viewer");
    }
}
