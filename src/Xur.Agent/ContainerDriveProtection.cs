using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

public sealed partial class DataStorage
{
    const string ProtectionChanged="The destination drive or its permissions changed. Review the move again.";

    static DriveProtection PlanProtection(string uuid,string path,DirectoryTree.Metadata entry)
    {
        var mode=(UnixFileMode)(entry.Mode&0xfff);
        static string Octal(UnixFileMode value)=>Convert.ToString((int)value,8).PadLeft(4,'0');
        var digest=Canonical.Hash(new{uuid,path,entry.DeviceMajor,entry.DeviceMinor,entry.Mount,entry.Inode,entry.Uid,entry.Gid,entry.Mode});
        return new(path,Octal(mode),Octal(mode|UnixFileMode.StickyBit),digest);
    }

    // Only the manager's confirmed container move may request this. Resolve the
    // UUID again here, never accept a caller-supplied path or permission mask.
    internal async Task ProtectContainerDrive(ProtectDriveRequest request)
    {
        if(string.IsNullOrEmpty(request.Destination)||!Uuid(request.Destination)||string.IsNullOrEmpty(request.Digest))
            throw new InvalidOperationException(ProtectionChanged);
        lock(sync){if(busy)throw new InvalidOperationException("A storage move is already running.");busy=true;}
        await containerMount.WaitAsync();
        try
        {
            var mounts=await StorageMounts.Read(run);
            var config=Config();
            var current=ContainerStatus(config,mounts);
            var drive=DataDrives(mounts).FirstOrDefault(d=>d.Uuid==request.Destination);
            if(drive==null||current.Error!=null||current.Selection==request.Destination||ContainerJobsBusy())
                throw new InvalidOperationException(ProtectionChanged);
            var plan=ReviewStoreDestination(config,drive,mounts);
            if(plan==null||plan.Digest!=request.Digest)throw new InvalidOperationException(ProtectionChanged);

            // Pin the exact filesystem root through chmod. A stale mount point,
            // bind of a subdirectory or alias of the system disk must fail closed.
            using var root=new DirectoryTree(plan.Path);
            var entry=root.Identity;
            var system=Identity(state);
            var mount=StoreMounts().SingleOrDefault(m=>m.Id==entry.Mount.ToString());
            if(entry.Uid!=0||mount==null||mount.Root!="/"||mount.Target!=plan.Path+"/"||
                entry.DeviceMajor==system.DeviceMajor&&entry.DeviceMinor==system.DeviceMinor||
                PlanProtection(request.Destination,plan.Path,entry)!=plan)
                throw new InvalidOperationException(ProtectionChanged);

            var mode=File.GetUnixFileMode(root.Root);
            if((int)mode!=(entry.Mode&0xfff))throw new InvalidOperationException(ProtectionChanged);
            var protectedMode=mode|UnixFileMode.StickyBit;
            File.SetUnixFileMode(root.Root,protectedMode);
            RandomAccess.FlushToDisk(root.Root);
            if(File.GetUnixFileMode(root.Root)!=protectedMode||!entry.SameFile(Identity(plan.Path))||
                ReviewStoreDestination(config,drive,mounts)!=null)
                throw new InvalidOperationException("Could not verify shared drive protection. Check the drive and review the move again.");
        }
        finally
        {
            containerMount.Release();
            lock(sync)busy=false;
        }
    }
}
