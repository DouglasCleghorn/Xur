using System.Text.Json;
using Xur.Agent;
using Xur.Domain;

static class SeatSessionTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var root = Directory.CreateDirectory(".build/evidence/seat-session-" + Guid.NewGuid().ToString("N")).FullName;
        var proc = Directory.CreateDirectory(Path.Combine(root, "proc")).FullName;
        var user = new HostAccount(1000, 1000);
        var recipe = new Recipe("gaming-workstation","Desktop","host:plasma",[],0,"","Display",1,0,"",Kind:"Workstation",Engine:"Plasma");
        var workstation = new Workload("1","Desktop",recipe,["0000:01:00.0"],"desktop",new("alex",1000));
        var seat = StationSeats.Seat(workstation.Id);
        const string slice = "/user.slice/user-1000.slice/";
        string Process(int pid, string name, string group, int uid = 1000)
        {
            var dir = Directory.CreateDirectory(Path.Combine(proc, pid.ToString())).FullName;
            File.WriteAllText(Path.Combine(dir,"status"), $"Name:\t{name}\nUid:\t{uid}\t{uid}\t{uid}\t{uid}\n");
            File.WriteAllText(Path.Combine(dir,"cgroup"), "0::" + group + "\n");
            return dir;
        }
        bool Blocked()
        {
            try { SeatSession.RequireAvailable(user, proc); return false; }
            catch (InvalidOperationException) { return true; }
        }
        try
        {
            Process(1, "node", "/system.slice/" + T3NativeRuntime.Unit);
            Process(2, "kwin_wayland", "/machine.slice/libpod-test.scope/container");
            Process(3, "ksplashqml", "/system.slice/" + T3NativeRuntime.Unit + "/child");
            Process(4, "other", "/user.slice/user-1000.slice-extra/session-3.scope");
            Process(5, "foreign", slice + "session-9.scope", 1001);
            check(!Blocked() && user.SessionProcesses(proc).Count == 0,
                "Native T3 and container processes sharing a UID neither block a display nor satisfy desktop readiness");
            check(user.Processes(proc).SetEquals(["node","kwin_wayland","ksplashqml","other"]),
                "Disposable account deletion still sees every process with the effective UID");
            var login = Process(6, "bash", slice + "session-7.scope");
            check(Blocked(), "A real login still blocks display startup with a same-UID system service running");
            Directory.Delete(login,true);
            var desktop = Process(7, "plasmashell", slice + "user@1000.service/session.slice/plasma-plasmashell.service");
            var station = Process(8, "startplasma", slice + "xur-station-1.service");
            check(Blocked() && user.SessionProcesses(proc).SetEquals(["plasmashell","startplasma"]),
                "The user manager and workstation unit share the display boundary");

            var receipt = Path.Combine(root,workstation.Id + ".json");
            check(StationSeats.RegisteredAccount(workstation,root,_ => throw new Exception("Unexpected account lookup")) == null,
                "A pending workstation that failed before registration owns no login");
            File.WriteAllText(receipt,JsonSerializer.Serialize(new {Workload=workstation,Uid=1000,Graphics=Array.Empty<string>()}));
            check(StationSeats.RegisteredAccount(workstation,root,_ => user) == user, "A registered station matches its original user");
            bool changed = false;
            try { StationSeats.RegisteredAccount(workstation,root,_ => new HostAccount(1001,1001)); }
            catch (InvalidOperationException) { changed = true; }
            check(changed, "Reassignment of the registered user blocks login teardown");

            var calls = new List<string>();
            Task<ProcessResult> Run(string exe, string[] args, int seconds)
            {
                calls.Add(exe + " " + string.Join(' ',args));
                if (args is ["list-sessions","--json=short"])
                    return Task.FromResult(new ProcessResult(0, $$"""
                        [{"session":"1","uid":1000,"seat":null,"class":"manager"},
                         {"session":"2","uid":1000,"seat":"seat0"},
                         {"session":"3","uid":1001,"seat":"{{seat}}"},
                         {"session":"c4","uid":1000,"seat":"{{seat}}"}]
                        """));
                if (args is not ["terminate-session","c4"]) throw new Exception("Unexpected session change");
                Directory.Delete(desktop,true);
                Directory.Delete(station,true);
                return Task.FromResult(new ProcessResult(0,""));
            }
            await SeatSession.StopLogin(user,seat,Run,proc);
            check(calls.SequenceEqual(["loginctl list-sessions --json=short","loginctl terminate-session c4"]) &&
                user.Processes(proc).Contains("node") && !Blocked(),
                "Unload targets only the registered user's Xur seat and allows a new start while T3 keeps running");
            bool unavailable = false;
            try { await SeatSession.StopLogin(user,seat,(_,_,_) => Task.FromResult(new ProcessResult(1,"")),proc); }
            catch (InvalidOperationException) { unavailable = true; }
            check(unavailable, "Failed login inspection cannot authorize session cleanup");
            var unknown = Process(9, "node", "/");
            foreach (var record in new string?[]{"invalid",null})
            {
                var path = Path.Combine(unknown,"cgroup");
                if (record == null) File.Delete(path); else File.WriteAllText(path,record);
                bool refused = false;
                try { SeatSession.RequireAvailable(user,proc); } catch (IOException) { refused = true; }
                check(refused, "An unverifiable process slice blocks display changes");
            }
        }
        finally { Directory.Delete(root,true); }
    }
}
