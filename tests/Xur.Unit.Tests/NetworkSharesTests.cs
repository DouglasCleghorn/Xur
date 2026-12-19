using System.Text.Json;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;
static class NetworkSharesTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.Combine(Directory.GetCurrentDirectory(),".build","network-share-tests",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var calls=new List<(string Exe,string[] Args)>();bool mounted=false,offline=false,wrongSource=false,wrongUuid=false;
        var options="rw,vers=3,mfsymlinks";
        SmbConnection? connection=null;
        static ProcessResult WithWarning(string json)=>new(0,json+"\nprobe warning"){StandardOutput=json,StandardError="probe warning"};
        Task<ProcessResult> Run(string exe,string[] args,int timeout)
        {
            calls.Add((exe,args));
            if(exe=="systemd-escape")return Task.FromResult(new ProcessResult(0,"var-mnt-xur\\x2dsmb-test.mount\n"));
            if(exe=="systemctl"&&args[0]=="start"&&args[1].EndsWith(".mount"))mounted=true;
            if(exe=="systemctl"&&args[0]=="stop")mounted=false;
            if(exe=="lsblk")return Task.FromResult(WithWarning("""{"blockdevices":[]}"""));
            if(exe=="findmnt"&&args.Contains("--df"))return Task.FromResult(WithWarning(JsonSerializer.Serialize(new{filesystems=new[]{
                new{source="//nas.home/data",target=root+"/mounts/"+connection!.Id,fstype="cifs",size=1000,used=420,avail=580}}})));
            if(exe=="findmnt"&&args.Contains("--target"))return Task.FromResult(new ProcessResult(0,JsonSerializer.Serialize(new{filesystems=new[]{new{fstype="ext4",uuid=wrongUuid?"wrong-uuid":"fixture-uuid"}}})));
            if(exe=="findmnt")return Task.FromResult(new ProcessResult(mounted?0:1,mounted?JsonSerializer.Serialize(new{filesystems=new[]{new{source=wrongSource?"//other/wrong":"//nas.home/data",fstype="cifs",options}}}):""));
            if(exe=="podman"&&args.Contains("smbclient")&&offline)return Task.FromResult(new ProcessResult(1,"private authentication diagnostic"));
            return Task.FromResult(new ProcessResult(0,""));
        }
        var shares=new NetworkShares(root,root+"/units",root+"/mounts",Run,path=>path);
        shares.CleanInterruptedPassword();
        check(!Directory.Exists(root+"/network-shares"),"Startup cleanup tolerates SMB never having been configured without creating state");
        Directory.CreateDirectory(root+"/network-shares");
        shares.CleanInterruptedPassword();
        check(!Directory.Exists(root+"/network-shares/server"),"Startup cleanup tolerates a missing SMB server directory");
        var serverRoot=root+"/network-shares/server";
        Directory.CreateDirectory(serverRoot);
        shares.CleanInterruptedPassword();
        foreach(var name in new[]{"password","password.tmp","account.sh"})File.WriteAllText(Path.Combine(serverRoot,name),"interrupted temporary credential");
        File.WriteAllText(Path.Combine(serverRoot,"keep"),"persistent server data");
        shares.CleanInterruptedPassword();
        shares.CleanInterruptedPassword();
        check(Directory.GetFiles(serverRoot).Select(Path.GetFileName).SequenceEqual(new[]{"keep"}),"Startup cleanup removes only temporary credential files and is safe to repeat");
        async Task Reject(Func<Task> action,string name)
        {
            try{await action();throw new Exception("Accepted: "+name);}catch(InvalidOperationException){check(true,name);}
        }
        var request=new SmbConnectionRequest("Datasets","nas.home","data","remote-user","secret-value",ReadOnly:false);
        await Reject(()=>shares.AddConnection(request with{Password="bad\nusername=root"}),"Credential directive injection is rejected");
        await Reject(()=>shares.AddConnection(request with{Server="nas\n[Mount]"}),"Server unit injection is rejected");
        await Reject(()=>shares.AddConnection(request with{Share="../data"}),"Share traversal is rejected");
        await Reject(()=>shares.AddConnection(request with{Uid=0}),"Remote mounts cannot impersonate root");
        connection=await shares.AddConnection(request);
        var credential=Path.Combine(root,"network-shares",connection.Id+".credentials");
        check(File.GetUnixFileMode(credential)==(UnixFileMode.UserRead|UnixFileMode.UserWrite),"SMB credentials are owner-only");
        check(!File.ReadAllText(root+"/network-shares/settings.json").Contains("secret-value"),"Public connection settings never contain passwords");
        check(!JsonSerializer.Serialize(await shares.Status()).Contains("secret-value"),"Status never returns passwords");
        var unitPath=root+"/units/var-mnt-xur\\x2dsmb-test.mount";
        var unit=File.ReadAllText(unitPath);
        check(unit.Contains("vers=3,")&&unit.Contains(",seal")&&unit.Contains("nosuid,nodev,noexec")&&!unit.Contains("secret-value"),"Mount units require SMB3 encryption and reference protected credentials");
        var legacy=unit.Replace(",mfsymlinks,",",");
        File.WriteAllText(unitPath,legacy);
        var beforeUpgrade=calls.Count;
        await shares.UpgradeMountUnits();
        await shares.UpgradeMountUnits();
        check(legacy!=unit&&File.ReadAllText(unitPath)==unit&&calls.Skip(beforeUpgrade).Where(c=>c.Exe=="systemctl").Select(c=>c.Args.Single()).SequenceEqual(["daemon-reload"]),
            "An older Xur mount gains link support once without starting, stopping or enabling any units");
        File.WriteAllText(unitPath,legacy+"# custom\n");
        await shares.UpgradeMountUnits();
        check(File.ReadAllText(unitPath)==legacy+"# custom\n","An administrator's custom SMB unit is left intact");
        File.WriteAllText(unitPath,unit);
        check(File.GetUnixFileMode(shares.MountPath(connection.Id))==UnixFileMode.None,"Unmounted backing directories deny ordinary file writes");
        var recipe=new Recipe("test","Test","sha256:"+new string('a',64),[],0,"/","CPU",0,0,"Test",Kind:"Container",Engine:"Podman",Container:new([],[]));
        var ordinary=new Workload("test","Test",recipe,[],"test");
        var workload=ordinary with{NetworkShares=[new(connection.Id)]};
        var storageAccess=await shares.RequireMounts(ordinary,[connection.Id]);
        check(storageAccess.Units.Length==1&&storageAccess.Arguments.Contains("--group-add")&&!storageAccess.Arguments.Contains("--mount"),"Model download storage inherits SMB permissions and mount lifetime without exposing the entire share");
        var access=await shares.RequireMounts(workload);
        check(access.Arguments.Any(a=>a.Contains("bind-propagation=rprivate")&&a.Contains(",ro=true,")),"Assigned shares bind privately and read-only by default");
        check(access.Arguments.Contains("--group-add")&&access.Arguments.Contains("1000"),"Assigned containers receive the mount group without DAC override capabilities");
        check(calls.Any(c=>c.Exe=="podman"&&c.Args.Contains("smbclient")),"Startup verifies a fresh remote SMB session");
        check(NetworkShares.WorkloadUnitProperties("xur-workload-test",["a.mount","b.mount"]).Contains("--property=BindsTo=a.mount b.mount"),"All assigned mounts participate in workload lifetime dependencies");
        check(calls.All(c=>!string.Join(' ',c.Args).Contains("secret-value")),"Passwords never appear in process arguments");
        check(workload.Fingerprint!=ordinary.Fingerprint&&ordinary.Fingerprint==(ordinary with{NetworkShares=[]}).Fingerprint,"Share assignments affect identity without changing existing workload fingerprints");
        check(workload.Fingerprint!=(workload with{NetworkShares=[new(connection.Id,false)]}).Fingerprint,"Changing write permission restarts the workload");
        await Reject(()=>shares.ConnectionAction(new(connection.Id,"disconnect"),[workload]),"Assigned active or pending workloads prevent disconnect");
        await Reject(()=>shares.ConnectionAction(new(connection.Id,"remove"),[workload]),"Assigned active or pending workloads prevent removal");
        offline=true;
        await Reject(()=>shares.RequireMounts(workload),"Offline SMB servers block startup even when their mount is present");
        offline=false;wrongSource=true;
        await Reject(()=>shares.RequireMounts(workload),"A different filesystem source at the same path blocks startup");
        wrongSource=false;
        await Reject(()=>shares.RequireMounts(workload with{NetworkShares=[new("smb-"+new string('b',32))]}),"Deleted connection references fail closed");
        await Reject(()=>Task.Run(()=>NetworkSharePolicy.Validate(workload with{NetworkShares=[new(connection.Id),new(connection.Id)]})),"Duplicate network assignments are rejected");
        await Reject(()=>Task.Run(()=>NetworkSharePolicy.Validate(workload with{Recipe=recipe with{Kind="Workstation"}})),"Unsupported workload kinds reject network bind assignments");
        await Reject(()=>Task.Run(()=>NetworkSharePolicy.Validate(workload with{Recipe=recipe with{Container=new([new("volume","/shared")],[])}})),"Overlapping container volume destinations are rejected");
        var reread=await new NetworkShares(root,root+"/units",root+"/mounts",Run).Status();
        check(reread.Connections.Single().Connection.Id==connection.Id,"Connection identity persists across agent replacement");
        var connected=reread.Connections.Single();
        var overview=await new DataStorage(root,Run,networkShares:shares).Status();
        check(overview.ShareUsage?.Single() is {Kind:StorageShareKind.Mounted,Space:{Bytes:1000,Used:420,Available:580}} && overview.Drives.Length==0,
            "Storage locations report mounted shares separately from drive destinations even when findmnt and lsblk write warnings");
        await Reject(()=>StorageMounts.Read((exe,_,_)=>Task.FromResult(new ProcessResult(0,exe=="findmnt"?"invalid":"""{"blockdevices":[]}"""))),
            "Malformed mount data reports a storage read failure");
        using(var stop=new CancellationTokenSource())
        {
            var stalled=new TaskCompletionSource<ProcessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=StorageMounts.Read((_,_,_)=>stalled.Task,stop.Token);
            stop.Cancel();
            try{await pending.WaitAsync(TimeSpan.FromSeconds(1));throw new Exception("Ignored mount cancellation");}
            catch(OperationCanceledException){check(pending.IsCanceled,"Cancelling a mount request stops waiting for the probe");}
            finally{stalled.TrySetCanceled();}
        }
        var remote=new StorageMount("remote",connected.Path,"//nas.home/data","cifs",1000,420,580,false,false,false);
        var disk=new StorageMount("local","/","/dev/sda1","ext4",500,250,230,true,true,false,"disk-uuid");
        check(!connected.NeedsReconnect&&await shares.LinkRecoveryConnection(remote)==null,"Current SMB mounts need no link recovery");
        options="rw,vers=3,symlink=native,username=mfsymlinks";
        var stale=await shares.Status();
        check(stale.Connections.Single() is {Mounted:true,NeedsReconnect:true,Error:null}&&!JsonSerializer.Serialize(stale).Contains("username=mfsymlinks")&&
            await shares.LinkRecoveryConnection(remote)==connection.Id,"An old live mount remains usable and reports its connection without exposing mount options");
        check(await shares.LinkRecoveryConnection(disk)==null&&await shares.LinkRecoveryConnection(remote with{Source="//other/share"})==null&&
            await shares.LinkRecoveryConnection(remote with{Path="/another/mount"})==null,"Link recovery only points to the matching saved CIFS mount");
        wrongSource=true;
        check(await shares.LinkRecoveryConnection(remote)==null,"A replaced live mount does not suggest reconnecting the saved share");
        wrongSource=false;
        options="ro,vers=3";
        check(await shares.LinkRecoveryConnection(remote)==null,"Read-only mounts do not suggest a symbolic link repair");
        await shares.ConnectionAction(new(connection.Id,"disconnect"),[]);
        check((await shares.Status()).Connections.Single() is {Mounted:false,NeedsReconnect:false},"A disconnected share needs no reconnect warning");
        options="rw,vers=3,symlink=mfsymlinks";
        await shares.ConnectionAction(new(connection.Id,"connect"),[]);
        check((await shares.Status()).Connections.Single() is {Mounted:true,NeedsReconnect:false}&&await shares.RequireStorage(connection.Id)==remote.Path,
            "Reconnect clears the warning and the explicit mfsymlinks mode supports model storage");
        options="rw,vers=3,mfsymlinks";
        StorageMount[] mounts=[disk,remote];
        check(StorageShare.For(connected,mounts).Space==new ShareCapacity(1000,420,580) && StorageShare.For(connected with{Mounted=false},mounts).Space==null,
            "Only a mounted connection reports its remote capacity");
        check(StorageShare.For(connected with{Path=connected.Path+"/child"},mounts).Space==null && StorageShare.For(connected with{Connection=connection with{Share="other"}},mounts).Space==null
            && StorageShare.For(connected,[remote with{Type="nfs"}]).Space==null,"Share space requires the exact mount point, CIFS type and configured source");
        check(StorageShare.For(connected,[remote with{Bytes=0}]).Space==null && StorageShare.For(connected,[remote with{Used=1001}]).Space==null
            && StorageShare.For(connected,[remote with{Available=600}]).Space==null
            && StorageShare.For(connected,[]).Space==null,"Missing or unusable readings show unavailable capacity");
        var partial=StorageMounts.Parse("""{"filesystems":[{"source":"//nas.home/data","target":"/remote","fstype":"cifs","size":1000,"used":500,"avail":null}]}""","""{"blockdevices":[]}""");
        check(partial.Length==1 && StorageShare.For(connected with{Path="/remote"},partial).Space==null,"A missing free-space reading keeps the mount visible without reporting it as full");
        var missingUsed=StorageMounts.Parse("""{"filesystems":[{"source":"//nas.home/data","target":"/remote","fstype":"cifs","size":1000,"avail":500}]}""","""{"blockdevices":[]}""");
        check(missingUsed.Length==1 && StorageShare.For(connected with{Path="/remote"},missingUsed).Space==null,"Missing used space is not reported as an empty share");
        check(StorageShare.For(connected,[remote with{Used=0,Available=1000}]).Space?.UsedPercent==0 &&
            StorageShare.For(connected,[remote with{Used=1000,Available=0}]).Space is {Low:true,UsedPercent:100},"Empty and full shares keep their actual readings");
        var folder=new SmbHostedShare("hosted","data","/srv/data","reader",1000,1000,true,disk.Uuid!);
        var subvolume=StorageMounts.Parse("""{"filesystems":[{"source":"/dev/sda1[/@srv]","target":"/srv","fstype":"btrfs","size":500,"used":250,"avail":230,"maj:min":"0:42"}]}""",
            """{"blockdevices":[{"path":"/dev/sda1","uuid":"disk-uuid","maj:min":"8:1"}]}""");
        check(StorageShare.For(folder,subvolume).Space==new ShareCapacity(500,250,230),"A hosted Btrfs subvolume can have a different device number from its block device");
        var mapped=StorageMounts.Parse("""{"filesystems":[{"source":"/dev/dm-0[/@srv]","target":"/srv","fstype":"btrfs","uuid":"disk-uuid","size":500,"used":250,"avail":230,"maj:min":"0:42"}]}""",
            """{"blockdevices":[{"path":"/dev/mapper/root","uuid":"disk-uuid","maj:min":"253:0"}]}""");
        check(StorageShare.For(folder,mapped).Space==new ShareCapacity(500,250,230),"Hosted Btrfs folders use the mount UUID even when device paths are aliases");
        check(StorageShare.For(folder,[disk,disk with{Path="/srv/dat",Uuid="other"}]).Space==new ShareCapacity(500,250,230),"Hosted space follows directory boundaries and reports free bytes separately from reserved space");
        check(StorageShare.For(folder,[disk,disk with{Path="/srv",Uuid="other"}]).Space==null && StorageShare.For(folder with{FilesystemUuid="missing"},mounts).Space==null,
            "A replaced or missing hosted filesystem never borrows another disk's usage");
        check(StorageDrive.ShareColorStyle("smb-"+new string('a',32))=="--drive:var(--drive-2)" && StorageDrive.ShareColorStyle("smb-"+new string('b',32))=="--drive:var(--drive-7)",
            "The persistent share ID selects the same storage palette entry across sessions");
        await shares.ConnectionAction(new(connection.Id,"remove"),[]);
        check(!File.Exists(credential)&&(await shares.Status()).Connections.Length==0,"Removing connections removes credentials and metadata");
        var local=root+"/local folder";Directory.CreateDirectory(local);
        var hostedSaved=await shares.AddHosted(new("data",local,"reader","hosting-secret",1000,1000,AllowedClients:["192.0.2.10","198.51.100.0/24"]));
        check(!File.Exists(root+"/network-shares/server/password"),"Hosting discards plaintext passwords after account creation");
        check(calls.All(c=>!string.Join(' ',c.Args).Contains("hosting-secret")),"Hosting passwords never enter process arguments");
        await shares.SetServer(new("192.0.2.10",true));
        var serverUnit=File.ReadAllText(root+"/units/xur-smb.service");
        check(serverUnit.Contains("192.0.2.10:445:445/tcp")&&!serverUnit.Contains("--network=host"),"Hosting publishes TCP 445 on the selected address only");
        check(serverUnit.Contains("bind-nonrecursive")&&serverUnit.Contains("ro=true")&&serverUnit.Contains("RequiresMountsFor="),"Hosting binds selected folders read-only without exporting nested mounts");
        check(serverUnit.Contains(root+"/network-shares/server:/state:rw")&&!serverUnit.Contains(root+"/network-shares:/state"),"Hosting never receives outgoing connection credentials");
        check((await Processes.Run("sh",["-n",root+"/network-shares/server/start.sh"])).ExitCode==0&&(await Processes.Run("sh",["-n",root+"/network-shares/server/verify.sh"])).ExitCode==0,"Generated hosting scripts pass shell syntax validation");
        check(File.ReadAllText(root+"/network-shares/server/verify.sh").Contains("fixture-uuid"),"Hosting checks the saved backing filesystem on each service start");
        await Reject(()=>shares.RemoveHosted(hostedSaved.Id),"Enabled hosting must stop before removing shares");
        await Reject(()=>shares.SetAccess(new(hostedSaved.Id,["203.0.113.5"])),"Client permissions cannot change while old SMB sessions remain active");
        await shares.SetServer(new("192.0.2.10",false));
        await shares.SetAccess(new(hostedSaved.Id,["203.0.113.5","198.51.100.19/24","203.0.113.5/32"]));
        var accessShare=(await shares.Status()).Hosted.Single();
        check(accessShare.AllowedClients!.SequenceEqual(new[]{"198.51.100.0/24","203.0.113.5"}),"Allowed clients normalize networks and deduplicate equivalent addresses");
        check(NetworkShares.SambaConfiguration([accessShare]).Contains("hosts allow = 198.51.100.0/24 203.0.113.5"),"Samba receives each share's explicit client allowlist");
        check(NetworkShares.AllowedClients(NetworkShares.AllowedClients(["0.0.0.1/1"])).Single()=="0.0.0.0/1","Normalized CIDR policies remain valid when reloaded");
        await shares.SetAccess(new(hostedSaved.Id,[]));
        var locked=NetworkShares.SambaConfiguration((await shares.Status()).Hosted);
        check(locked.Contains("hosts deny = ALL 127.0.0.1 ::1")&&!locked.Contains("hosts allow ="),"An empty client list denies all hosts including Samba's loopback exception");
        foreach(var invalid in new[]{"ALL","*","192.168.","nas.home","192.0.2.1\nhosts allow = ALL","0.0.0.0/0","256.1.1.1","192.0.2.1/33","::1","127.1"})
            await Reject(()=>shares.SetAccess(new(hostedSaved.Id,[invalid])),"Invalid client access expression is rejected: "+invalid.Replace('\n',' '));
        check((await shares.Status()).Hosted.Single().AllowedClients!.Length==0,"Invalid client updates retain the previous deny-all policy");
        await Reject(()=>shares.SetAccess(new(hostedSaved.Id,Enumerable.Repeat("192.0.2.1",65).ToArray())),"Client allowlists are bounded");
        wrongUuid=true;
        await Reject(()=>shares.SetServer(new("192.0.2.10",true)),"A replacement or missing backing filesystem blocks hosting");wrongUuid=false;
        await shares.RemoveHosted(hostedSaved.Id);
        check((await shares.Status()).Hosted.Length==0&&Directory.Exists(local),"Removing a hosted share retains its files");
        var hosted=new SmbHostedShare("smb-test","data","/srv/data","reader",1000,1000,true,"uuid");
        var conf=NetworkShares.SambaConfiguration([hosted]);
        check(conf.Contains("server min protocol = SMB3_00")&&conf.Contains("server smb encrypt = required")&&conf.Contains("map to guest = Never")&&conf.Contains("valid users = reader")&&conf.Contains("follow symlinks = no"),"Hosting requires encrypted SMB3, explicit accounts and no symlink escapes");
        await Reject(()=>shares.SetServer(new("0.0.0.0",true)),"Hosting cannot bind to every interface");
        foreach(var path in new[]{"/etc","/srv/../etc","/var/lib/xur","/srv/foo\nbar"})
            await Reject(()=>Task.Run(()=>NetworkShares.ValidateHostedPath(path)),"Sensitive or malformed hosted paths are rejected: "+path.Replace('\n',' '));
        check(!ApiKeys.Allows("automation","POST","/api/storage/network/hosted")&&ApiKeys.Allows("automation","GET","/api/storage/network"),"API keys cannot mint SMB credentials or publish host folders");
        check(!ConfigExport.Read(root).ContainsKey("network-shares/settings.json"),"Ordinary configuration export excludes share secrets");
        File.WriteAllText(root+"/network-shares/settings.json","invalid");
        check((await shares.RequireMounts(ordinary)).Arguments.Length==0,"Unassigned workloads do not depend on network-share configuration health");
        File.SetUnixFileMode(shares.MountPath(connection.Id),UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        Directory.Delete(root,true);
    }
}
