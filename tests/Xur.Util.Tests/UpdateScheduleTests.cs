using System.Text;
using System.Text.Json.Nodes;
using Xur.IO;

namespace Xur.Util.Tests;

static class UpdateScheduleTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026,10,5,2,45,0,TimeSpan.Zero);
        public TimeZoneInfo Zone = TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => Zone;
    }

    sealed class Scheduler : IDisposable
    {
        public readonly Fixture Folder = new();
        public readonly Clock Clock = new();
        public readonly FakeRuntime Runtime = new();
        public readonly DurableFiles Files = new();
        public readonly UpdateSchedule Schedule;
        public int Checks, Stages, Notices;
        public bool Available = true, Pending, Fail;
        public Func<Task>? DuringCheck;
        public string Id => JsonValues.RequiredText(Window["id"]);
        public JsonObject Window => DurableFiles.ReadObject(Folder.PathOf("window.json"));
        public string? State => JsonValues.Text(Window["state"]);
        public string Timer => Folder.PathOf("systemd/schedule.conf");
        public Scheduler(bool daily=true)
        {
            Schedule = new(Folder.Root, Runtime, Files, Clock, Timer);
            if (daily) Files.WriteJson(Folder.PathOf("settings.json"), new JsonObject {
                ["automatic"]=true, ["schedule"]=UpdateSchedule.Validate("03:00", [0,1,2,3,4,5,6], 15) });
        }
        public void Dispose() => Folder.Dispose();
        public async Task<JsonObject?> Execute(string action)
        {
            if (action == "check") { Checks++; if (DuringCheck != null) await DuringCheck(); }
            if (action == "stage")
            {
                if (Fail) throw new UserError("Signature failure");
                Stages++; Pending=true;
            }
            if (action != "status") return null;
            return new() {
                ["current"]=new JsonObject { ["image"]=OsUpdate.Channel, ["digest"]="old" },
                ["pending"]=Pending ? new JsonObject() : null,
                ["available"]=Available ? new JsonObject { ["version"]="45", ["digest"]="new" } : null
            };
        }
        public Task Tick() => Schedule.Tick(Execute, _ => { Notices++; return Task.CompletedTask; });
        public Task<JsonObject> Status() => Schedule.Describe(new() { ["pending"]=Pending?new JsonObject():null });
        public Task Skip(string id) => Schedule.Configure("skip",null,id);
    }

    public static async Task Run()
    {
        using (var s=new Scheduler(false))
        {
            var sunday=s.Clock.Now.AddDays(6).AddMinutes(15);
            Verify.That(JsonValues.Integer((await s.Status())["nextWindow"])==sunday.ToUnixTimeSeconds(),"Fresh systems default to Sunday at 03:00");
            for(int day=0;day<6;day++) {await s.Tick();s.Clock.Now=s.Clock.Now.AddDays(1);}
            s.Clock.Now=sunday.AddMinutes(-16);await s.Tick();
            Verify.That(s.Checks==0 && s.Notices==0,"Weekdays and early ticks do no work");
            s.Clock.Now=sunday.AddMinutes(-15);await s.Tick();
            Verify.That(s.Checks==1 && s.Notices==1 && s.State=="Waiting" && (await s.Status())["window"]!=null,"Check emits one scheduled notice");
            s.Clock.Now=sunday;await s.Tick();await s.Tick();
            Verify.That(s.Stages==1 && s.State=="Complete" && (await s.Status())["window"]==null,"A window stages only once");
        }
        using(var s=new Scheduler())
        {
            using(var deployment=FileLease.TryAcquire(s.Folder.PathOf("lock")))await s.Tick();
            Verify.That(s.Checks==0,"A native deployment defers scheduled work");
            await s.Tick();
            await Verify.Reject(()=>s.Skip("999"),"Reject a stale window identity");
            using(var deployment=FileLease.TryAcquire(s.Folder.PathOf("lock")))await s.Skip(s.Id);
            s.Clock.Now=s.Clock.Now.AddMinutes(15);
            await new UpdateSchedule(s.Folder.Root,s.Runtime,s.Files,s.Clock).Tick(s.Execute,_=>throw new Exception("Unexpected notice"));
            Verify.That(s.State=="Skipped" && s.Stages==0 && JsonValues.Boolean((await s.Status())["automatic"]),"A durable skip survives restart without waiting for a deployment or disabling future windows");
            s.Clock.Now=s.Clock.Now.AddDays(1).AddMinutes(-15);await s.Tick();
            Verify.That(s.State=="Waiting","Explicit daily schedules continue on the following day");
            s.Pending=true;
            Verify.That((await s.Status())["window"]==null && s.State=="Cancelled","A newly queued deployment cancels a waiting window");
        }
        using(var s=new Scheduler {Available=false})
        {
            await s.Tick();
            Verify.That(s.Checks==1 && s.Notices==0 && s.State=="UpToDate","No notice for a current deployment");
        }
        using(var s=new Scheduler {Pending=true})
        {
            await s.Tick();
            Verify.That(s.Checks==0 && s.Stages==0 && s.State=="Cancelled","Never replace a queued deployment");
        }
        using(var s=new Scheduler())
        {
            s.Clock.Now=s.Clock.Now.AddMinutes(10);
            await s.Tick();
            Verify.That(s.Window["startsAt"]!.GetValue<double>()==s.Clock.Now.AddMinutes(15).ToUnixTimeSeconds(),"Late checks leave the full notice period");
            s.Clock.Now=s.Clock.Now.AddMinutes(18);await s.Tick();
            Verify.That(s.State=="Missed" && s.Stages==0,"Missed windows never deploy late");
            await Verify.Reject(()=>s.Skip(s.Id),"Expired windows cannot be skipped");
        }
        foreach(var action in new[]{"disable","schedule"})
        using(var s=new Scheduler())
        {
            s.DuringCheck=()=>s.Schedule.Configure(action,UpdateSchedule.Validate("03:00",[0,1,2,3,4,5,6],15),null);
            await s.Tick();await s.Schedule.Configure("enable",null,null);await s.Tick();
            Verify.That(s.State=="Cancelled" && s.Notices==0 && s.Checks==1,"Settings changes during checks cannot revive a cancelled window");
        }
        using(var s=new Scheduler())
        using(var stop=new CancellationTokenSource())
        {
            s.DuringCheck=()=>{stop.Cancel();return Task.FromCanceled(stop.Token);};
            try
            {
                await s.Schedule.Tick(s.Execute,_=>Task.CompletedTask,stop.Token);
                throw new Exception("Cancellation was swallowed");
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            Verify.That(s.State=="Failed" && s.Stages==0,"Cancellation records a terminal receipt without staging");
        }
        using(var s=new Scheduler {Fail=true})
        {
            await s.Tick();s.Clock.Now=s.Clock.Now.AddMinutes(15);
            await Verify.Reject(s.Tick,"Stage failures propagate");
            Verify.That(s.State=="Failed" && JsonValues.Text(s.Window["message"])=="Signature failure","Operation failure is durable");
        }
        using(var s=new Scheduler())
        {
            foreach(var invalid in new[]{"{\"time\":\"25:00\",\"days\":[1]}","{\"time\":\"03:00\",\"days\":[]}","{\"time\":\"03:00\",\"days\":[true]}","{\"time\":\"03:00\",\"days\":[1],\"warningMinutes\":0}"})
                await Verify.Reject(()=>s.Schedule.Configure("schedule",JsonNode.Parse(invalid)!.AsObject(),null),"Reject invalid schedule fields");
            s.Folder.Write("settings.json","[]");
            await Verify.Reject(s.Tick,"Malformed settings cannot silently enable automatic deployment");
            s.Folder.Write("settings.json","{\"automatic\":false}");
            var paused=await s.Status();
            Verify.That(!JsonValues.Boolean(paused["automatic"]) && JsonValues.Integer(paused["schedule"]?["days"]?[0])==6,"Paused legacy settings retain their state and receive the Sunday default");
            await s.Schedule.Configure("schedule",UpdateSchedule.Validate("22:30",[4,0,0],30),null);
            Verify.That((await s.Status())["nextWindow"]==null,"Editing a paused schedule leaves it paused");
            await s.Schedule.Configure("enable",null,null);s.Clock.Now=s.Clock.Now.AddHours(21);
            Verify.That(JsonValues.Integer((await s.Status())["nextWindow"])==new DateTimeOffset(2026,10,9,22,30,0,TimeSpan.Zero).ToUnixTimeSeconds(),"Weekly selections are deduplicated and ordered");
            s.Clock.Zone=TimeZoneInfo.FindSystemTimeZoneById("America/Denver");
            s.Clock.Now=new DateTimeOffset(2026,3,8,7,0,0,TimeSpan.Zero);
            await s.Schedule.Configure("schedule",UpdateSchedule.Validate("02:30",[6],15),null);
            Verify.That(JsonValues.Integer((await s.Status())["nextWindow"])==new DateTimeOffset(2026,3,15,8,30,0,TimeSpan.Zero).ToUnixTimeSeconds(),"Skip a spring-forward gap");
            s.Clock.Now=new DateTimeOffset(2026,11,1,6,0,0,TimeSpan.Zero);
            await s.Schedule.Configure("schedule",UpdateSchedule.Validate("01:30",[6],15),null);
            Verify.That(JsonValues.Integer((await s.Status())["nextWindow"])==new DateTimeOffset(2026,11,1,7,30,0,TimeSpan.Zero).ToUnixTimeSeconds(),"Fall-back selects the earlier occurrence");
            s.Clock.Now=s.Clock.Now.AddHours(2);
            Verify.That(JsonValues.Integer((await s.Status())["nextWindow"])==new DateTimeOffset(2026,11,8,8,30,0,TimeSpan.Zero).ToUnixTimeSeconds(),"Fall-back cannot create a second window");
            await s.Schedule.Initialize();await s.Schedule.Initialize();
            Verify.That(s.Runtime.Commands.Count==2 && File.ReadAllText(s.Timer).Contains("OnUnitInactiveSec=1min"),"Legacy timer cadence is upgraded once");
            File.Delete(s.Timer);s.Runtime.OnRun=(_,_)=>throw new IOException("unavailable");
            await Verify.Reject(()=>s.Schedule.Initialize(),"Timer failures propagate");
            Verify.That(!File.Exists(s.Timer),"Failed timer installation retries on startup");
        }
        foreach(var reply in new[]{"skip",""})
        using(var s=new Scheduler())
        {
            await s.Tick();
            var notices=new UpdateNotices(s.Schedule,s.Runtime);
            s.Runtime.OnRun=(cmd,_)=>Task.FromResult(Encoding.UTF8.GetBytes(cmd[0] switch {
                "systemctl"=>cmd[1]=="show"?"xuruser":"xur-station-a.service loaded active",
                "getent"=>"xuruser:x:1001:1001::/var/home/xuruser:/bin/bash",
                "runuser"=>"WAYLAND_DISPLAY=wayland-0",
                "systemd-run"=>reply,
                _=>throw new Exception("Unexpected desktop command")}));
            await notices.Show(s.Id,1001,default);
            var dialog=s.Runtime.Commands.Last();
            Verify.That(dialog.Contains("--property=User=xuruser") && dialog.Contains("--property=Slice=user-1001.slice") &&
                dialog.Contains("--action=skip=Skip this window"),"Desktop notifications run in the active station user's slice");
            Verify.That(reply=="skip"?s.State=="Skipped":s.State=="Waiting" && JsonValues.Integer(s.Window["notified"]?[0])==1001,
                "Only an explicit desktop skip response changes the window");
        }
    }
}
