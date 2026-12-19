using Xur.Agent;
using Xur.Domain;
using Xur.IO;

static class StorageFileMoveTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var home=Directory.CreateDirectory(root+"/home").FullName;
        var share=Directory.CreateDirectory(root+"/share").FullName;
        var local=Mount(home,"ext4");
        var remote=Mount(share,"cifs");
        static StorageMount Mount(string path,string type)
        {
            using var tree=new DirectoryTree(path);
            return new(path,path,path,type,1000000,0,1000000,false,false,false){MountId=tree.Identity.Mount};
        }
        static async Task<bool> Reject(Func<Task> action)
        {
            try{await action();return false;}
            catch(Exception e) when(e is InvalidOperationException or IOException or OperationCanceledException){return true;}
        }
        check(StationFiles.MoveDestination(home,home+"/folder/名字.log")=="folder/名字.log"&&
            StationFiles.MoveDestination("/","/folder/file")=="folder/file"&&
            StationFiles.MoveDestination(home,"folder/file")=="folder/file","Move accepts absolute paths within the selected root and existing relative destinations");
        foreach(var path in new[]{home,home+"/",home+"2/file","/escape",home+"/a/../file",home+"//file","/","./file","../other","file\0"})
            check(await Reject(()=>Task.FromResult(StationFiles.MoveDestination(home,path))),"Invalid destination stays outside the file utility");

        var progress=new List<StorageFileMove.Progress>();
        Task Move(string path,string target,Action<string>? step=null,Func<string,Task>? flush=null,StorageMount? to=null,bool verify=true,CancellationToken token=default)=>
            StorageFileMove.Run(local,path,to??remote,target,flush??(_=>Task.CompletedTask),p=>{progress.Add(p);step?.Invoke(p.Step);},verify,token);
        var folder=Directory.CreateDirectory(home+"/Folder/Space & folders").FullName;
        Directory.CreateDirectory(home+"/Folder/empty");
        Directory.CreateDirectory(share+"/archive");
        var data=new byte[128*1024+5];Random.Shared.NextBytes(data);
        File.WriteAllBytes(folder+"/测试",data);
        File.WriteAllText(home+"/Folder/.hidden","contents");
        var verified=false;
        await Move("Folder","archive/renamed",stage=>{
            if(stage=="Verifying")verified=true;
            check(Directory.Exists(home+"/Folder")&&!Directory.Exists(share+"/archive/renamed"),"A partial copy is never published under the final name");
        },_=>{
            check(verified&&Directory.Exists(home+"/Folder")&&Directory.Exists(share+"/archive/renamed"),"Published copy is flushed before source removal");
            return Task.CompletedTask;
        });
        check(!Directory.Exists(home+"/Folder")&&Directory.Exists(share+"/archive/renamed/empty")&&
            File.ReadAllText(share+"/archive/renamed/.hidden")=="contents"&&
            File.ReadAllBytes(share+"/archive/renamed/Space & folders/测试").SequenceEqual(data),"Moving a folder preserves empty directories, hidden files and all bytes");
        check(progress.Select(p=>p.Stage).Distinct().SequenceEqual(["Moving","Finishing"])&&
            progress.Zip(progress.Skip(1)).All(pair=>pair.First.Fraction<=pair.Second.Fraction)&&
            progress.Any(p=>p is {Step:"Verifying",Completed:0,Fraction:>0 and <=0.5})&&
            progress.Last() is {Stage:"Finishing",Completed:2,Total:2,Fraction:1},
            "Copy and read-back produce one monotonic progress display and only verified files count as completed");
        progress.Clear();
        await StorageFileMove.Run(remote,"archive/renamed",local,"back",_=>Task.CompletedTask,progress.Add,verify:false,default);
        check(Directory.Exists(home+"/back/empty")&&!Directory.Exists(share+"/archive/renamed")&&
            File.ReadAllBytes(home+"/back/Space & folders/测试").SequenceEqual(data),"An SMB folder can move back to a local drive without checksums");
        check(progress.Select(p=>p.Step).Distinct().SequenceEqual(["Copying","Finishing"])&&
            progress.Zip(progress.Skip(1)).All(pair=>pair.First.Fraction<=pair.Second.Fraction)&&
            progress.Last() is {Stage:"Finishing",Completed:2,Total:2,Fraction:1},
            "Single-pass progress counts copied files and finishes without a verification step");

        File.WriteAllText(home+"/source","original");
        File.WriteAllText(share+"/taken","existing");
        Directory.CreateSymbolicLink(share+"/link",home);
        check(await Reject(()=>Move("source","taken"))&&File.ReadAllText(share+"/taken")=="existing","A transfer never overwrites a destination");
        Directory.CreateSymbolicLink(home+"/alias",home);
        check(await Reject(()=>Move("source","link/escape"))&&!File.Exists(home+"/escape")&&
            await Reject(()=>Move("alias/source","escaped"))&&!File.Exists(share+"/escaped"),"A link can never act as a source or destination parent");
        await CheckLinks(home,share,local,remote,check);
        check(await Reject(()=>Move("source","target",to:remote with{ReadOnly=true}))&&
            await Reject(()=>Move("source","target",to:remote with{MountId=remote.MountId+1}))&&
            await Reject(()=>Move("source","target",to:remote with{Available=1})),"Read-only, replaced and full destinations cannot receive a move");
        check(await Reject(()=>Move("../escape","target"))&&await Reject(()=>Move("source","../escape"))&&
            await Reject(()=>Move("source","/outside"))&&await Reject(()=>Move("","target")),"Transfer paths cannot escape a drive or change its root");
        check(await Reject(()=>Move("source","target",stage=>{if(stage=="Finishing")File.AppendAllText(home+"/source"," changed");}))&&
            !File.Exists(share+"/target")&&File.ReadAllText(home+"/source")=="original changed","A changed source prevents publication and cleanup");
        check(await Reject(()=>Move("source","target",stage=>{if(stage=="Finishing")File.WriteAllText(share+"/target","race");}))&&
            File.ReadAllText(share+"/target")=="race"&&File.Exists(home+"/source"),"A late destination collision cannot be overwritten");
        check(await Reject(()=>Move("source","corrupt",stage=>{
            if(stage=="Verifying")File.WriteAllText(Directory.GetDirectories(share,".xur-move-*").Single()+"/data",new string('!',"original changed".Length));
        }))&&!File.Exists(share+"/corrupt")&&File.ReadAllText(home+"/source")=="original changed","Verification rejects same-length corruption in the closed copy before removing the source");
        using var stop=new CancellationTokenSource();
        check(await Reject(()=>Move("source","cancelled",stage=>{if(stage=="Verifying")stop.Cancel();},token:stop.Token))&&
            !File.Exists(share+"/cancelled")&&!Directory.EnumerateDirectories(share,".xur-move-*").Any(),"Cancellation leaves the source and clears known staging data");
        using var stopCopy=new CancellationTokenSource();
        check(await Reject(()=>Move("source","cancelled",stage=>{if(stage=="Copying")stopCopy.Cancel();},verify:false,token:stopCopy.Token))&&
            !File.Exists(share+"/cancelled")&&!Directory.EnumerateDirectories(share,".xur-move-*").Any(),"Cancellation clears staging data without checksums");
        check(await Reject(()=>Move("source","truncated",stage=>{
            if(stage=="Finishing")File.WriteAllText(Directory.GetDirectories(share,".xur-move-*").Single()+"/data","");
        },verify:false))&&!File.Exists(share+"/truncated")&&File.ReadAllText(home+"/source")=="original changed",
            "A truncated destination cannot be published even without checksum verification");
        check(await Reject(()=>Move("source","unsynced",flush:_=>throw new IOException("flush failed"),verify:false))&&
            File.Exists(home+"/source")&&File.Exists(share+"/unsynced"),"A failed flush retains the original and the published copy");
        check(await Reject(()=>Move("source","replaced",flush:_=>{File.AppendAllText(share+"/replaced","!");return Task.CompletedTask;}))&&
            File.Exists(home+"/source"),"A changed destination blocks source removal");
        check(await Reject(()=>Move("source","rewritten",to:remote with{Type="xfs"},flush:async _=>{
            var path=share+"/rewritten";
            var modified=File.GetLastWriteTimeUtc(path);
            await Task.Delay(25);
            File.WriteAllText(path,new string('!',"original changed".Length));
            File.SetLastWriteTimeUtc(path,modified);
        }))&&File.ReadAllText(home+"/source")=="original changed",
            "Rewriting the published file with the same size and restored timestamp keeps the original");
        await Move("source","copied",to:remote with{Type="xfs"});
        check(!File.Exists(home+"/source")&&File.ReadAllText(share+"/copied")=="original changed","Local-to-local moves use verified bytes");
        var emptyModified=DateTime.UnixEpoch.AddDays(20000);
        var mode=UnixFileMode.UserRead|UnixFileMode.GroupRead;
        File.WriteAllBytes(home+"/empty",[]);
        File.SetUnixFileMode(home+"/empty",mode);
        File.SetLastWriteTimeUtc(home+"/empty",emptyModified);
        progress.Clear();
        await Move("empty","empty",to:remote with{Type="xfs"},verify:false);
        check(progress.Last() is {Completed:1,Total:1,Fraction:1}&&new FileInfo(share+"/empty").Length==0&&
            File.GetLastWriteTimeUtc(share+"/empty")==emptyModified&&File.GetUnixFileMode(share+"/empty")==mode,
            "A single-pass local move preserves permissions and timestamps and counts an empty file");

        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var storage=new DataStorage(root,async(exe,args,seconds)=>{
            if(exe!="sync")throw new InvalidOperationException("Unexpected file move command");
            reached.SetResult();
            await finish.Task.WaitAsync(timeout.Token);
            return new(0,"");
        });
        var runtime=new WorkloadRuntime(root+"/runtime",new RecipeCatalog("catalog"),dataStorage:storage);
        File.WriteAllText(home+"/busy","ready");
        var job=await runtime.MoveFile(local,"busy",remote,"result",verify:false,timeout.Token);
        await reached.Task.WaitAsync(timeout.Token);
        try
        {
            check(job.Busy&&!job.Verify&&runtime.StorageMoveBusy&&runtime.FileTransfer?.Id==job.Id&&File.Exists(home+"/busy"),"The transfer stays visible and holds the storage slot until the flush finishes");
            check(await Reject(()=>runtime.MoveFile(local,"busy",remote,"duplicate",verify:true,timeout.Token)),"A second move cannot start while the first is still copying");
        }
        finally{finish.TrySetResult();}
        while(runtime.StorageMoveBusy)await Task.Delay(10,timeout.Token);
        check(runtime.FileTransfer is {Busy:false,Stage:"Complete",Completed:1,Total:1,Progress:1,Verify:false}&&!File.Exists(home+"/busy")&&File.ReadAllText(share+"/result")=="ready","The completed background job preserves the verification setting and copied file count");
    }

    static async Task CheckLinks(string home,string share,StorageMount local,StorageMount remote,Action<bool,string> check)
    {
        static string? Link(string path)=>new FileInfo(path).LinkTarget;
        var runs=Directory.CreateDirectory(home+"/runs").FullName;
        var bin=Directory.CreateDirectory(runs+"/venv/bin").FullName;
        Directory.CreateDirectory(runs+"/venv/lib");
        File.WriteAllText(runs+"/checkpoint","inside");
        File.WriteAllText(home+"/checkpoint","outside");
        File.WriteAllText(share+"/archive/checkpoint","different");
        Directory.CreateSymbolicLink(runs+"/venv/lib64","lib");
        File.CreateSymbolicLink(bin+"/python","python3");
        File.CreateSymbolicLink(bin+"/python3","/usr/bin/python3");
        File.CreateSymbolicLink(bin+"/latest","../../checkpoint");
        File.CreateSymbolicLink(bin+"/absolute",runs+"/checkpoint");
        Directory.CreateSymbolicLink(bin+"/root",runs);
        File.CreateSymbolicLink(bin+"/external","../../../checkpoint");
        File.CreateSymbolicLink(runs+"/sibling",runs+"-other/checkpoint");
        File.CreateSymbolicLink(runs+"/missing","./unavailable/模型");
        File.CreateSymbolicLink(runs+"/loop","loop");
        File.CreateSymbolicLink(runs+"/via-link","venv/lib64/../tool");
        File.CreateSymbolicLink(runs+"/via-folder","venv/../../checkpoint");
        File.CreateSymbolicLink(runs+"/via-parent","../runs/checkpoint");
        File.CreateSymbolicLink(runs+"/outside-via-link","../alias/../checkpoint");
        var moved=share+"/archive/renamed";
        await StorageFileMove.Run(local,"runs",remote,"archive/renamed",_=>Task.CompletedTask,_=>{},verify:false,default);
        var at=moved+"/venv/bin";
        check(!Directory.Exists(runs)&&Link(moved+"/venv/lib64")=="lib"&&Link(at+"/python")=="python3"&&
            Link(at+"/python3")=="/usr/bin/python3"&&Link(at+"/latest")=="../../checkpoint",
            "Virtual environment and internal relative links move as links without copying the interpreter");
        check(Link(at+"/absolute")=="../../checkpoint"&&Link(at+"/root")=="../.."&&File.ReadAllText(at+"/absolute")=="inside"&&
            Link(moved+"/via-parent")=="checkpoint","Links pointing back into the moved folder follow its new name");
        check(Link(at+"/external")==home+"/checkpoint"&&File.ReadAllText(at+"/external")=="outside"&&
            Link(moved+"/sibling")==runs+"-other/checkpoint"&&Link(moved+"/via-folder")==home+"/checkpoint",
            "External links keep pointing at the original drive even when the destination has a matching name");
        check(Link(moved+"/missing")=="./unavailable/模型"&&Link(moved+"/loop")=="loop"&&Link(moved+"/via-link")=="venv/lib64/../tool"&&
            Link(moved+"/outside-via-link")==home+"/alias/../checkpoint","Missing, cyclic and chained links are not followed or normalized through another link");
        await StorageFileMove.Run(remote,"archive/renamed",local,"returned",_=>Task.CompletedTask,_=>{},verify:true,default);
        check(!Directory.Exists(moved)&&File.ReadAllText(home+"/returned/venv/bin/absolute")=="inside"&&
            Link(home+"/returned/venv/bin/external")==home+"/checkpoint","Links survive a round trip through the share");
        File.CreateSymbolicLink(home+"/just-link","checkpoint");
        await StorageFileMove.Run(local,"just-link",remote,"just-link",_=>Task.CompletedTask,_=>{},verify:true,default);
        check(Link(home+"/just-link")==null&&Link(share+"/just-link")==home+"/checkpoint"&&File.ReadAllText(home+"/checkpoint")=="outside",
            "Moving a standalone link changes only the link");

        var changed=Directory.CreateDirectory(home+"/changing").FullName;
        File.CreateSymbolicLink(changed+"/pick","../checkpoint");
        foreach(var source in new[]{true,false})
        {
            var name=source?"source-swap":"destination-swap";
            try
            {
                await StorageFileMove.Run(local,"changing",remote,name,_=>{
                    var path=(source?changed:share+"/"+name)+"/pick";
                    File.Delete(path);
                    File.CreateSymbolicLink(path,source?"different":"replaced");
                    return Task.CompletedTask;
                },_=>{},verify:false,default);
                throw new Exception("Unexpected success after changing a symbolic link.");
            }
            catch(IOException){}
            check(Link(changed+"/pick")=="different"&&File.ReadAllText(home+"/checkpoint")=="outside",
                "A changed "+(source?"source":"destination")+" link stops source removal without affecting its target");
        }
    }
}
