using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;

static partial class StreamingClientTests
{
    static async Task Seats(string root,RecipeCatalog catalog,Action<bool,string> check)
    {
        var dir=Path.Combine(root,"seats");
        using var store=new ProfileStore(dir);
        var runtime=new Runtime();
        var keyboard="usb:"+new string('a',64);
        var hub="usb:"+new string('b',64);
        var gamepad="controller:"+new string('f',64);
        StationDeviceInventory hardware=new([
            new(hub,"TV hub","Serial","/tv",true,false,[],[]),
            new(keyboard,"Keyboard","Port","/tv/kbd",false,false,["/tv"],[])],
            [new("/dev/input/event1","Input",keyboard),new("/dev/snd/controlC0","Audio",Gpu:Gpu.Pci),
             new("/dev/input/event2","Input",ControllerId:gamepad),new("/dev/snd/controlC1","Audio")],
            [],[new(gamepad,"Gamepad","Serial","/pad",[])]);
        var manager=new ProfileManager(store,runtime,new Gateway(),catalog,inventory:()=>Task.FromResult(hardware));
        static async Task<bool> Reject(Func<Task> action,string text="")
        {
            try{await action();return false;}
            catch(InvalidOperationException e){return e.Message.Contains(text,StringComparison.OrdinalIgnoreCase);}
        }
        var receiver=catalog.Recipes.Single(r=>r.Kind=="SteamLink");
        var workstation=catalog.Recipes.Single(r=>r.Kind=="Workstation");
        var moon=catalog.Recipes.Single(r=>r.Kind=="Moonlight");
        var tv=await manager.SaveSeat(null,0,"  Living room  ",Gpu.Pci,[hub],[gamepad]);
        check(tv.Name=="Living room" && tv.Revision==1 && (await manager.Seats()).Length==1 &&
            await Reject(()=>manager.SaveSeat(null,0,"LIVING ROOM",Gpu.Pci,[],[])) &&
            await Reject(()=>manager.SaveSeat(null,0,"  ",Gpu.Pci,[],[])) &&
            await Reject(()=>manager.SaveSeat(null,0,"Missing","unknown",[],[])) &&
            await Reject(()=>manager.SaveSeat(null,0,"Invalid",Gpu.Pci,["/dev/input/event1"],[])) &&
            await Reject(()=>manager.SaveSeat(null,0,"Missing pad",Gpu.Pci,[],["controller:"+new string('e',64)])) &&
            await Reject(()=>manager.SaveSeat("gone",1,"Office",Gpu.Pci,[],[])),
            "Seats require a unique name, a display GPU and identifiable hardware");

        var empty=await manager.Create();
        var play=await manager.SaveSelection(empty.Id,empty.Revision,
            [new(null,receiver.Id,["forged"],Devices:new(true,[keyboard]),SeatId:tv.Id,SeatRevision:tv.Revision)],"TV");
        var first=play.Workloads.Single();
        var manual=first with{SeatId=null,SeatName=null};
        check(first.Gpus.SequenceEqual([Gpu.Pci]) && first.Devices is {Primary:true} &&
            first.Devices.Usb!.SequenceEqual([hub]) && first.Devices.Controllers!.SequenceEqual([gamepad]) &&
            first.Fingerprint!=manual.Fingerprint && !JsonSerializer.Serialize(manual).Contains("SeatId"),
            "A seat resolves from the server and overrides posted devices while legacy manual assignments keep their wire format");
        var second=await manager.Create();
        var remote=await manager.SaveSelection(second.Id,second.Revision,[new(null,moon.Id,[],Moonlight:new(),SeatId:tv.Id)],"Remote");
        var third=await manager.Create();
        var local=await manager.SaveSelection(third.Id,third.Revision,[new(null,workstation.Id,[],User:new("temporary",0,true),StationName:"Guest",SeatId:tv.Id)],"Desk");
        var copy=await manager.Create(remote.Id);
        check(remote.Workloads[0].SeatId==tv.Id && local.Workloads[0].SeatId==tv.Id &&
            copy.Workloads[0].SeatId==tv.Id && first.User==null && local.Workloads[0].User?.Temporary==true &&
            (await manager.Stations()).Length==1,
            "Profiles reuse the same seat for Moonlight, Steam Link and a workstation without sharing an account");
        var other=new Workload("second","Moonlight",moon,[Runtime.Other.Pci],"office",Devices:new(false),Moonlight:new());
        var pair=new Profile("both","Shared room",0,[first,other]);
        check(await Reject(()=>manager.Save(pair with{Workloads=[first,other with{SeatId=tv.Id}]}),"only once") &&
            await Reject(()=>manager.Save(pair with{Workloads=[first,other with{Devices=new(false,[keyboard])}]}),"hub") &&
            await Reject(()=>manager.Save(pair with{Workloads=[first,other with{Devices=new(false,Controllers:[gamepad])}]}),"controller") &&
            await Reject(()=>manager.Save(pair with{Workloads=[first with{SeatId="unknown"}]}),"available") &&
            await Reject(()=>manager.Save(pair with{Workloads=[first with{Recipe=catalog.Recipes.First(r=>r.Kind=="Model"),SeatId=tv.Id}]}),"seat"),
            "A named primary enforces exclusivity for seats, controllers and hub descendants, including manual peers");
        var allocations=StationDevicePolicy.Plan(pair.Workloads,hardware);
        check(allocations.Single(a=>a.WorkloadId==first.Id).Nodes.Order().SequenceEqual(
            new[]{"/dev/input/event1","/dev/input/event2","/dev/snd/controlC0","/dev/snd/controlC1"}) &&
            allocations.Single(a=>a.WorkloadId==other.Id).Nodes.Length==0,
            "The selected seat receives its hub keyboard, gamepad, display sound and primary audio");

        var both=await manager.Save(pair);
        var nextGpu=Runtime.Other.Pci;
        check(await Reject(()=>manager.SaveSeat(tv.Id,1,tv.Name,nextGpu,[hub],[gamepad]),"Shared room") &&
            (await manager.Seats()).Single().Revision==1 && store.Get<Profile>("profile",play.Id)!.Revision==play.Revision,
            "A conflict in any linked profile rolls back the entire seat edit");
        await manager.Delete(both.Id,both.Revision);
        foreach(var target in new[]{local,remote,play})
        {
            var load=await manager.Preview(target.Id);
            await manager.Apply(new(load.Id,load.Digest));await manager.Wait();
            var active=(await manager.State()).Active;
            check(active?.Id==target.Id && active.Workloads.Single().SeatId==tv.Id &&
                runtime.Running.Count==1 && runtime.Running.Single().Key==target.Workloads.Single().Id &&
                runtime.Running.Single().Value.Gpus.SequenceEqual([Gpu.Pci]),
                "A profile switch hands the living room seat to "+target.Workloads.Single().Recipe.Name);
        }
        var preview=await manager.Preview(remote.Id);
        var renamed=await manager.SaveSeat(tv.Id,1,"Den",Gpu.Pci,[hub],[gamepad]);
        check((await manager.Preview(play.Id)).Steps.Any(s=>s.Kind=="Keep") && (await manager.State()).Active!.Workloads[0].SeatName=="Den" &&
            await Reject(()=>manager.SaveSeat(tv.Id,1,"Stale",Gpu.Pci,[],[]),"changed") &&
            await Reject(()=>manager.SaveSelection(play.Id,play.Revision,[new(first.Id,receiver.Id,[],SeatId:tv.Id,SeatRevision:1)]),"changed"),
            "Seat renames update labels without restarting a client and stale editors cannot overwrite the seat");
        hardware=hardware with{Controllers=[]};
        var moved=await manager.SaveSeat(tv.Id,renamed.Revision,"Den",nextGpu,[hub],[gamepad]);
        var state=await manager.State();
        var changed=state.Profiles.Single(p=>p.Id==play.Id);
        check(state.Profiles.All(p=>p.Workloads.Single().Gpus.Single()==nextGpu) &&
            changed.Workloads.Single().Id==first.Id && changed.Revision==play.Revision+1 &&
            state.Active!.Workloads.Single().Gpus.Single()==Gpu.Pci && store.Get<Profile>("revision",play.Id+"/"+play.Revision)!.Workloads.Single().Gpus.Single()==Gpu.Pci &&
            moved.Controllers.Single()==gamepad && await Reject(()=>manager.Apply(new(preview.Id,preview.Digest)),"preview") &&
            (await manager.Preview(play.Id)).Steps.Any(s=>s.Kind=="Start"),
            "Seat changes advance every linked revision, preserve disconnected devices and pairings, invalidate previews and leave live hardware alone");
        var destination=Path.Combine(root,"backup","profiles.db");Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var snapshot=await manager.BackupConfiguration(destination);
        using(var backup=new ProfileStore(Path.GetDirectoryName(destination)!))
            check(snapshot.Seats?.Single().Revision==moved.Revision && backup.Get<SeatDefinition>("seat",tv.Id)?.Name=="Den" &&
                backup.Get<Profile>("profile",remote.Id)!.Workloads[0].SeatId==tv.Id,
                "The configuration export and SQLite recovery snapshot retain seats and profile links");
        check(await Reject(()=>manager.DeleteSeat(tv.Id,moved.Revision),"remove"),"A referenced seat cannot be deleted");
        foreach(var p in state.Profiles)
            await manager.Save(p with{Workloads=p.Workloads.Select(w=>w with{SeatId=null}).ToArray()});
        check(await Reject(()=>manager.DeleteSeat(tv.Id,moved.Revision),"unload"),"The accepted profile protects a seat until it is unloaded");
        var unload=await manager.PreviewUnload();await manager.Apply(new(unload.Id,unload.Digest));await manager.Wait();
        await manager.DeleteSeat(tv.Id,moved.Revision);
        check((await manager.Seats()).Length==0 && (await manager.Stations()).Length==1,"Deleting an unused seat keeps workstation identities");
        await SeatForms(manager,catalog,receiver,check);
    }

    static async Task SeatForms(ProfileManager manager,RecipeCatalog catalog,Recipe recipe,Action<bool,string> check)
    {
        var builder=WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        await using var app=builder.Build();app.MapProfiles(new Appliance(),manager,catalog);await app.StartAsync();
        try
        {
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false}){BaseAddress=new Uri(app.Urls.Single())};
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            using var response=await http.PostAsync("/seats/save",new FormUrlEncodedContent([
                new("revision","0"),new("name","TV"),new("gpu",Gpu.Pci)]));
            var created=(await response.Content.ReadFromJsonAsync<SeatDefinition>())!;
            var profile=await manager.Create();
            using var saved=await http.PostAsync("/profiles/save",new FormUrlEncodedContent([
                new("id",profile.Id),new("revision","1"),new("workloadId",""),new("recipe",recipe.Id),
                new("seat-0",created.Id),new("seat-revision-0","1"),new("primary-0","true"),new("steam-link-auto-0","true")]));
            var actual=(await manager.State()).Profiles.Single(p=>p.Id==profile.Id).Workloads.Single();
            var view=await http.GetFromJsonAsync<ProfileState>("/api/profiles");
            check(response.IsSuccessStatusCode && saved.StatusCode==HttpStatusCode.NoContent && view?.SeatNames?[created.Id]=="TV" &&
                actual.SeatId==created.Id && actual.Gpus.Single()==Gpu.Pci && actual.SteamLinkAutoConnect &&
                (await http.GetFromJsonAsync<SeatDefinition[]>("/api/seats"))!.Single().Name=="TV",
                "The Seats form and profile picker bind a seat without posting hidden GPU or peripheral inputs");
            http.DefaultRequestHeaders.Accept.Clear();
            using var deletion=await http.PostAsync("/seats/delete",new FormUrlEncodedContent([new("id",created.Id),new("revision","1")]));
            check(deletion.Headers.Location?.OriginalString.StartsWith("/seats?error=")==true &&
                (await manager.Seats()).Single().Id==created.Id,"The seat deletion form protects profile assignments");
        }
        finally{await app.StopAsync();}
    }
}
