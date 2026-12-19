using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using Xur.Domain;
using Xur.IO;
using Xur.Util;

namespace Xur.Agent;

public sealed partial class WorkloadRuntime
{
    volatile FileMoveStatus? fileTransfer;
    public FileMoveStatus? FileTransfer=>fileTransfer;

    // Large copies outlive the HTTP request. Share the storage mutation slot
    // with managed moves and application updates, without unloading a profile.
    internal async Task<FileMoveStatus> MoveFile(StorageMount source,string path,StorageMount destination,string target,bool verify,CancellationToken stopping)
    {
        StorageFileMove.Validate(source,path,destination,target);
        if(!await gate.WaitAsync(0))throw new InvalidOperationException("Wait for the current workload change before moving files.");
        try
        {
            if(StorageMoveBusy||File.Exists("/var/lib/xur/app/maintenance"))
                throw new InvalidOperationException("Wait for the current storage move or update to finish.");
            var job=new FileMoveStatus(Guid.NewGuid().ToString("N"),Path.GetFileName(path),Path.Combine(destination.Path,target),true,"Checking",Verify:verify);
            fileTransfer=job;
            storageMove=Task.Run(async()=>
            {
                var latest=job;
                try
                {
                    await StorageFileMove.Run(source,path,destination,target,storage.FlushCopy,
                        p=>fileTransfer=latest=job with{Stage=p.Stage,Completed=p.Completed,Total=p.Total,Progress=p.Fraction},verify,stopping);
                    fileTransfer=latest with{Busy=false,Stage="Complete",Progress=1};
                }
                catch(Exception e)
                {
                    string? reconnect=null;
                    var error=e.Message;
                    if(e is StorageFileMove.LinkFailure link)
                    {
                        try{reconnect=await NetworkShares.LinkRecoveryConnection(destination);}
                        catch(Exception){ /* A failed status probe must not hide the original move error. */ }
                        if(reconnect!=null)
                            error=$"This SMB connection cannot preserve the symbolic link “{link.Item}”. In Shares, choose Disconnect, then Connect and retry the move.";
                    }
                    fileTransfer=latest with{Busy=false,Stage="Failed",Error=Redaction.Logs(error),ReconnectId=reconnect};
                }
                finally{StationFiles.InvalidateSizes();}
            });
            return job;
        }
        finally{gate.Release();}
    }
}

// Only storage-to-storage moves use this path. Same-mount renames and all
// workstation mutations still run as the selected user in the file utility.
internal static class StorageFileMove
{
    internal readonly record struct Progress(string Step,int Completed,int Total,double? Fraction)
    {
        // Keep a single stage across the whole tree, including optional read-back.
        public string Stage=>Step is "Copying" or "Verifying"?"Moving":Step;
    }

    internal sealed class LinkFailure(string item,IOException cause):IOException($"The destination could not preserve the symbolic link “{item}”. {cause.Message}",cause)
    {
        public string Item=>item;
    }

    static bool Network(StorageMount mount)=>mount.Type is "cifs" or "nfs" or "nfs4";

    internal static void Validate(StorageMount from,string path,StorageMount to,string target)
    {
        if(from.ReadOnly||to.ReadOnly)throw new InvalidOperationException("Both locations must be writable.");
        if(from.Id==to.Id||from.MountId==0||to.MountId==0||Network(from)&&from.Type!="cifs"||Network(to)&&to.Type!="cifs")
            throw new InvalidOperationException("Choose a mounted local drive or SMB share.");
        try
        {
            if(DirectoryTree.Parts(path).Length>0&&DirectoryTree.Parts(target).Length>0)return;
        }
        catch(ArgumentException){ }
        throw new InvalidOperationException("Choose an item and a destination inside the selected locations.");
    }

    static void CheckParent(StorageMount mount,string path,SafeFileHandle pinned)
    {
        using var current=new DirectoryTree(mount.Path);
        using var parent=current.Open(Path.GetDirectoryName(path)??"",true);
        DirectoryTree.Verify(DirectoryTree.Inspect(pinned),parent);
    }

    static bool SameChangeTime(DirectoryTree.Metadata a,DirectoryTree.Metadata b)=>
        a.ChangedSeconds==b.ChangedSeconds&&a.ChangedNanoseconds==b.ChangedNanoseconds;

    // Only collapse ".." through directories we pinned or scanned. In
    // particular, "alias/.." may mean something very different from ".".
    // Preserve the suffix after a link or missing component verbatim.
    static string MovedLink(string source,string relative,string target,HashSet<string> folders)
    {
        var parent=Path.GetDirectoryName(Path.Combine(source,relative))!;
        bool Inside(string path)=>path==source||path.StartsWith(source+"/",StringComparison.Ordinal);
        bool KnownFolder(string path)=>Inside(path)
            ?folders.Contains(path==source?"":path[(source.Length+1)..])
            :source.StartsWith(path+"/",StringComparison.Ordinal);

        var absolute=Path.IsPathRooted(target);
        var directory=absolute?"/":parent;
        var stayedInside=Inside(directory);
        var visited=stayedInside;
        var offset=0;
        while(offset<target.Length)
        {
            var end=target.IndexOf('/',offset);
            if(end<0)end=target.Length;
            var part=target[offset..end];
            if(part=="..")directory=Path.GetDirectoryName(directory)??"/";
            else if(part is not ("" or "."))
            {
                var next=Path.Combine(directory,part);
                if(!KnownFolder(next))break;
                directory=next;
            }
            offset=Math.Min(end+1,target.Length);
            stayedInside&=Inside(directory);
            visited|=Inside(directory);
        }
        if(stayedInside||absolute&&!visited)return target;
        // Internal links travel with the folder. An external relative link
        // needs the original Xur path once its containing folder has moved.
        var prefix=Inside(directory)?Path.GetRelativePath(parent,directory):directory;
        var rest=target[offset..];
        var moved=rest.Length==0?prefix:prefix=="."?rest:Path.Combine(prefix,rest);
        return target.EndsWith('/')&&!moved.EndsWith('/')?moved+"/":moved;
    }

    static void CheckTree(DirectoryTree root,SafeFileHandle parent,string name,IReadOnlyList<DataStorage.Node> expected,bool original)
    {
        var remaining=expected.Count;
        var actual=DataStorage.ReadNodes(root,parent,name,ref remaining,forceSync:true);
        if(remaining!=0||actual.Zip(expected).Any(p=>p.First.Relative!=p.Second.Relative||p.First.Link!=p.Second.Link||
            !p.First.Stat.SameFile(p.Second.Stat)||p.First.Stat.Kind!=p.Second.Stat.Kind||
            p.First.Stat.Kind!="folder"&&!p.First.Stat.Unchanged(p.Second.Stat)||
            (original||p.First.Stat.Kind!="folder")&&!SameChangeTime(p.First.Stat,p.Second.Stat)))
            throw new IOException("The source or destination changed during the move.");
    }

    internal static async Task Run(StorageMount from,string path,StorageMount to,string target,Func<string,Task> flush,
        Action<Progress> report,bool verify,CancellationToken token)
    {
        Validate(from,path,to,target);
        using var source=new DirectoryTree(from.Path);
        using var destination=new DirectoryTree(to.Path);
        if(source.Identity.Mount!=from.MountId||destination.Identity.Mount!=to.MountId)
            throw new IOException("A drive or share changed. Refresh Files and select the folder again.");
        var (src,item)=source.Parent(path);
        using var sourceParent=src;
        var (dst,name)=destination.Parent(target);
        using var destinationParent=dst;
        if(Linux.Inspect(DirectoryTree.ChildPath(dst,name))!=null)
            throw new IOException("That name is already in use. Choose another name or folder.");
        var budget=250000;
        // A recently renamed SMB file can still have the old ctime in the
        // client's attribute cache. Take every snapshot from the server.
        var nodes=DataStorage.ReadNodes(source,src,item,ref budget,forceSync:true);
        var files=nodes.Count(n=>n.Stat.Kind=="file");
        var totalBytes=nodes.Where(n=>n.Stat.Kind=="file").Sum(n=>checked((long)n.Stat.Size));
        if(to.UsageAvailable&&totalBytes>to.Available)
            throw new IOException("There is not enough space in the destination folder.");
        var folders=nodes.Where(n=>n.Stat.Kind=="folder").Select(n=>n.Relative).ToHashSet(StringComparer.Ordinal);
        var sourcePath=Path.Combine(from.Path,path);
        // A bind alias can point back inside the source through a different mount.
        var parentIdentity=DirectoryTree.Inspect(dst);
        if(nodes.Any(n=>n.Stat.DeviceMajor==parentIdentity.DeviceMajor&&n.Stat.DeviceMinor==parentIdentity.DeviceMinor&&n.Stat.Inode==parentIdentity.Inode))
            throw new IOException("Choose a folder outside the item being moved.");
        token.ThrowIfCancellationRequested();
        var staging=".xur-move-"+Guid.NewGuid().ToString("N")+".partial";
        DirectoryTree.CreateDirectory(dst,staging,0x1c0);
        using var stage=DirectoryTree.Child(dst,staging,true);
        var created=new DataStorage.Node[nodes.Count];
        var published=false;
        var completed=0;
        long completedBytes=0;
        // A verified copy splits each file's progress equally between its two passes.
        void Report(string step,double current=0)
        {
            double? fraction=totalBytes>0?(completedBytes+current)/totalBytes:files>0?(double)completed/files:null;
            report(new(step,completed,files,fraction));
        }
        var tick=Stopwatch.StartNew();
        void ReadProgress(string step,double current)
        {
            if(tick.ElapsedMilliseconds<250)return;
            tick.Restart();
            Report(step,current);
        }
        try
        {
            // Recreate links before copying large files. A filesystem that
            // cannot store a link exactly must fail with the source intact.
            for(int i=0;i<nodes.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var node=nodes[i];
                if(node.Stat.Kind=="file")continue;
                var (parent,leaf)=DirectoryTree.Parent(stage,Path.Combine("data",node.Relative));
                using(parent)
                {
                    if(node.Stat.Kind=="folder")
                    {
                        DirectoryTree.CreateDirectory(parent,leaf,0x1c0);
                        created[i]=new(node.Relative,DirectoryTree.Inspect(parent,leaf),null);
                        continue;
                    }
                    var link=MovedLink(sourcePath,node.Relative,node.Link!,folders);
                    try
                    {
                        DirectoryTree.CreateLink(parent,leaf,link);
                        var stat=DirectoryTree.Inspect(parent,leaf,forceSync:true);
                        created[i]=new(node.Relative,stat,link);
                        if(!destination.Within(stat)||stat.Kind!="link"||DirectoryTree.ReadLink(parent,leaf)!=link)
                            throw new IOException("The copied link differs from the requested target.");
                    }
                    catch(IOException e)
                    {
                        throw new LinkFailure(Path.Combine(item,node.Relative),e);
                    }
                }
            }
            for(int i=0;i<nodes.Count;i++)
            {
                var node=nodes[i];
                if(node.Stat.Kind!="file")continue;
                token.ThrowIfCancellationRequested();
                var (parent,leaf)=DirectoryTree.Parent(stage,Path.Combine("data",node.Relative));
                using(parent)
                {
                    Report("Copying");
                    var (inputParent,inputName)=DirectoryTree.Parent(src,Path.Combine(item,node.Relative));
                    using var handle=inputParent;
                    using var input=DirectoryTree.Child(handle,inputName);
                    if(!node.Stat.Unchanged(DirectoryTree.Inspect(input)))throw new IOException("A source file changed.");
                    DirectoryTree.PrepareForSeeking(input);
                    await using var original=new FileStream(input,FileAccess.Read);
                    var length=checked((long)node.Stat.Size);
                    TransferReceipt? receipt=null;
                    await using(var output=new FileStream(DirectoryTree.ChildPath(parent,leaf),new FileStreamOptions{
                        Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None,UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite}))
                    {
                        created[i]=new(node.Relative,DirectoryTree.Inspect(output.SafeFileHandle),null);
                        if(verify)
                            receipt=await StreamTransfer.Copy(original,output,length,cancellationToken:token,
                                progress:bytes=>ReadProgress("Copying",bytes/2d));
                        else
                            await StreamTransfer.CopyExactly(original,output,length,token,bytes=>ReadProgress("Copying",bytes));
                        output.Flush(true);
                        if(!verify)SetMetadata(output.SafeFileHandle,node.Stat);
                    }
                    // SMB can finalize timestamps on close. Always check the stored
                    // file's identity and length, even when skipping the second read.
                    DirectoryTree.Metadata stored;
                    if(receipt!=null)
                    {
                        Report("Verifying",receipt.Bytes/2d);
                        using var reopened=DirectoryTree.Child(parent,leaf);
                        DirectoryTree.Verify(created[i].Stat,reopened);
                        DirectoryTree.PrepareForSeeking(reopened);
                        await using var copy=new FileStream(reopened,FileAccess.Read);
                        var before=DirectoryTree.Inspect(copy.SafeFileHandle,forceSync:true);
                        var matches=await StreamTransfer.Verify(copy,receipt,token,
                            bytes=>ReadProgress("Verifying",receipt.Bytes/2d+bytes/2d));
                        stored=DirectoryTree.Inspect(copy.SafeFileHandle,forceSync:true);
                        if(receipt.Bytes!=length||!matches||!SameChangeTime(before,stored))
                            throw new IOException("The copied file failed verification.");
                        if(!Network(to))
                        {
                            SetMetadata(copy.SafeFileHandle,node.Stat);
                            stored=DirectoryTree.Inspect(copy.SafeFileHandle);
                        }
                    }
                    else stored=DirectoryTree.Inspect(parent,leaf,forceSync:true);
                    if(!created[i].Stat.SameFile(stored)||stored.Kind!="file"||stored.Size!=node.Stat.Size)
                        throw new IOException("The destination file changed during the move.");
                    created[i]=new(node.Relative,stored,null);
                    completedBytes+=length;
                    completed++;
                }
            }
            Report("Finishing");
            // Set folder timestamps and permissions only after their children exist.
            for(int i=nodes.Count-1;i>=0;i--)
            {
                var node=nodes[i];
                if(node.Stat.Kind!="folder")continue;
                var (parent,leaf)=DirectoryTree.Parent(stage,Path.Combine("data",node.Relative));
                using(parent)
                using(var folder=DirectoryTree.Child(parent,leaf,true))
                {
                    DirectoryTree.Verify(created[i].Stat,folder);
                    SetMetadata(folder,node.Stat);
                }
            }
            CheckParent(from,path,src);
            CheckParent(to,target,dst);
            CheckTree(source,src,item,nodes,true);
            CheckTree(destination,stage,"data",created,false);
            token.ThrowIfCancellationRequested();
            DirectoryTree.Move(stage,"data",dst,name);
            published=true;
            // A rename changes the top-level inode's ctime. Capture that change
            // before flushing so a subsequent same-size rewrite with a restored
            // mtime cannot authorize deleting the original.
            if(created[0].Stat.Kind!="folder")
            {
                var renamed=DirectoryTree.Inspect(dst,name,forceSync:true);
                if(!created[0].Stat.Unchanged(renamed))throw new IOException("The destination changed during the move.");
                created[0]=created[0] with{Stat=renamed};
            }
            await flush(to.Path);
            CheckParent(from,path,src);
            CheckParent(to,target,dst);
            CheckTree(source,src,item,nodes,true);
            CheckTree(destination,dst,name,created,false);
            token.ThrowIfCancellationRequested();
            DataStorage.RemoveNodes(source,src,item,nodes);
        }
        catch(Exception e) when(published)
        {
            throw new IOException("The destination was created. Check both locations before removing any originals. "+e.Message,e);
        }
        finally
        {
            // Do not recursively delete a staging path another process may own.
            try
            {
                if(!published)foreach(var entry in created.AsEnumerable().Reverse())
                {
                    if(entry==null)continue;
                    var (parent,leaf)=DirectoryTree.Parent(stage,Path.Combine("data",entry.Relative));
                    using(parent)
                        if(entry.Stat.SameFile(DirectoryTree.Inspect(parent,leaf)))
                            DirectoryTree.Delete(parent,leaf,entry.Stat.Kind=="folder");
                }
                DirectoryTree.Verify(DirectoryTree.Inspect(dst,staging),stage);
                DirectoryTree.Delete(dst,staging,true);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ /* Leave unexpected entries alone. */ }
        }

        void SetMetadata(SafeFileHandle entry,DirectoryTree.Metadata original)
        {
            // CIFS uses the share's mapped permissions. Do not import synthetic
            // identities or privileged mode bits from a different filesystem.
            if(Network(to))return;
            if(!Network(from))Linux.SetMetadata(entry,(uint)(original.Mode&0x1ff),original.Uid,original.Gid);
            File.SetLastWriteTimeUtc(entry,DateTimeOffset.FromUnixTimeSeconds(original.ModifiedSeconds).UtcDateTime.AddTicks(original.ModifiedNanoseconds/100));
        }
    }
}
