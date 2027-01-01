using System.Text;
using System.Text.Json.Nodes;
using Xur.IO;

namespace Xur.Util.Tests;

static class BootCleanupTests
{
    const long MiB = 1 << 20;
    const string Source = "ostree-image-signed:docker://" + OsUpdate.Channel;
    static string Commit(char letter) => new(letter, 64);
    static JsonObject Slot(char id) => new()
    {
        ["incompatible"] = true,
        ["ostree"] = new JsonObject { ["checksum"] = Commit(id), ["deploySerial"] = 0, ["stateroot"] = "default" }
    };
    static JsonObject Row(char id) => new()
    {
        ["checksum"] = Commit(id), ["serial"] = 0, ["osname"] = "default", ["unlocked"] = "none",
        ["pinned"] = id == 'c', ["booted"] = id == 'a', ["staged"] = id == 'd',
        ["container-image-reference"] = Source,
        // The two rollbacks have different commits but the same version and image.
        ["container-image-reference-digest"] = "sha256:" + Commit(id == 'c' ? 'b' : id),
        ["version"] = id is 'b' or 'c' ? "44.20261012.1" : "45.20261228"
    };

    sealed class Host : IDisposable
    {
        public readonly Fixture Files = new();
        public readonly RuntimeTests.OsRuntime Runtime = new();
        public readonly List<string> Writes = [];
        public readonly JsonObject Slots = new() { ["booted"] = Slot('a'), ["rollback"] = Slot('b') };
        public readonly JsonArray Rows = new(Row('a'), Row('b'), Row('c'));
        public readonly JsonObject Rpm;
        public readonly OsUpdate Updater;
        public BootSpace? Space = new("default", 3, 104 * MiB, 330 * MiB);
        public string Health = "active", Saved = Commit('b');
        public Action? AfterSave, AfterCleanup;
        public bool CleanupNoop;
        public Host()
        {
            Files.Write("installed", "");
            Files.Write("config", new JsonObject { ["channel"] = OsUpdate.Channel }.ToJsonString());
            Files.Write("updates/operation.json", """{"stage":"Complete","message":"Earlier check"}""");
            // Keep the scheduler outside a window regardless of the test's day/time.
            var day = ((int)DateTime.Now.DayOfWeek + 2) % 7;
            Files.Write("updates/settings.json", new JsonObject
            {
                ["automatic"] = true, ["schedule"] = UpdateSchedule.Validate("03:00", [day], 15)
            }.ToJsonString());
            Rpm = new() { ["deployments"] = Rows, ["transaction"] = null };
            var raw = new JsonObject { ["status"] = Slots, ["spec"] = new JsonObject { ["bootOrder"] = "default" } };
            Updater = new(Files.PathOf("updates"), Files.PathOf("config"), Files.PathOf("installed"),
                Runtime, new DurableFiles(), Files.Root, bootSpace: () => Space);
            Runtime.OnRun = (args, _) => Task.FromResult(Encoding.UTF8.GetBytes(args switch
            {
                ["bootc", "status", "--json"] => raw.ToJsonString(),
                ["rpm-ostree", "status", "--json"] => Rpm.ToJsonString(),
                ["systemctl", "show", "--property=ActiveState", "--value", "greenboot-healthcheck.service"] => Health + "\n",
                ["ostree", "rev-parse", "--repo=/sysroot/ostree/repo", "xur/boot-cleanup"] => Saved + "\n",
                _ => throw new Exception("Unexpected read " + string.Join(' ', args))
            }));
            Runtime.Logged = (args, _, _, _) =>
            {
                Verify.That(Updater.PowerBlocked() && FileLease.Busy(Files.PathOf("updates/lock")),
                    "All boot changes hold the power and update leases");
                Writes.Add(args[1]);
                switch (args)
                {
                    case ["ostree", "refs", "--repo=/sysroot/ostree/repo", "--force", "--create=xur/boot-cleanup", var checksum] when checksum == Commit('b'):
                        AfterSave?.Invoke();
                        break;
                    case ["rpm-ostree", "cleanup", "--rollback"]:
                        if (CleanupNoop) break;
                        Rows.Remove(Rows.Single(row => JsonValues.Text(row!["checksum"]) == Commit('b')));
                        Slots["rollback"] = Slot('c');
                        Space = Space! with { Available = 333 * MiB, Images = 2 };
                        AfterCleanup?.Invoke();
                        break;
                    case ["rpm-ostree", "upgrade"]:
                        Rows.Insert(0, Row('d'));
                        Slots["staged"] = Slot('d');
                        break;
                    default: throw new Exception("Unexpected write " + string.Join(' ', args));
                }
                return Task.CompletedTask;
            };
        }
        public Task Auto() => Updater.Execute("auto", user: 0);
        public Task Stage() => Updater.Execute("stage", user: 0);
        public void Dispose() => Files.Dispose();
    }

    public static async Task Run()
    {
        using (var files = new Fixture())
        {
            void Payload(char id, long size)
            {
                var path = "ostree/default-" + Commit(id);
                files.Write(path + "/vmlinuz-kernel", "vmlinuz");
                files.Write(path + "/initramfs-kernel.img", "");
                using var image = File.OpenWrite(files.PathOf(path + "/initramfs-kernel.img"));
                image.SetLength(size);
            }
            Payload('a', 244 * MiB);
            Payload('b', 229 * MiB);
            Payload('c', 328 * MiB);
            var dir = files.PathOf("ostree");
            Verify.That(BootSpace.Measure(dir, 104 * MiB) is { Low: true, Images: 3, Required: 330 * MiB } &&
                BootSpace.Measure(dir, 333 * MiB) is { Low: false }, "Use the largest local boot image, including the pinned build");
            files.Write("ostree/default-" + Commit('a') + "/vmlinuz-other", "extra");
            Verify.That(BootSpace.Measure(dir, 1) == null, "An ambiguous boot layout cannot trigger cleanup");
        }
        using (var host = new Host())
        {
            Verify.That((await host.Updater.Observe())["bootSpaceWarning"] != null && host.Writes.Count == 0,
                "Viewing low boot space never initiates cleanup");
            await host.Stage();
            var status = await host.Updater.Observe();
            Verify.That(host.Writes.SequenceEqual(["refs", "cleanup", "upgrade"]) && status["pending"] != null &&
                status["bootSpaceWarning"] == null && JsonValues.Text(status["logs"])!.Contains("333 MiB free"),
                "Verify the saved commit, order and recovered space before staging");
        }
        using (var host = new Host())
        {
            // A pinned rollback can appear before the redundant one.
            host.Rows.RemoveAt(2);
            host.Rows.Insert(1, Row('c'));
            host.Slots["rollback"] = Slot('c');
            host.Health = "activating";
            await host.Auto();
            Verify.That(host.Writes.Count == 0, "Wait for a healthy boot");
            host.Health = "active";
            await host.Auto();
            host.Runtime.Commands.Clear();
            await host.Auto();
            Verify.That(host.Writes.SequenceEqual(["refs", "cleanup"]) && host.Runtime.Commands.Count == 0 &&
                JsonValues.Text(DurableFiles.ReadObject(host.Files.PathOf("updates/operation.json"))["message"]) == "Earlier check",
                "Healthy boot maintenance runs once without replacing the previous operation receipt");
        }
        foreach (var (reason, change) in new (string, Action<Host>)[]
        {
            ("plenty of room", h => h.Space = h.Space! with { Available = 800 * MiB }),
            ("unknown mount", h => h.Space = null),
            ("paused", h => h.Files.Write("updates/settings.json", """{"automatic":false}""")),
            ("writer still running", h => Directory.CreateDirectory(h.Files.PathOf("xur-os-deploy"))),
            ("queued update", h => h.Slots["staged"] = Slot('d')),
            ("rollback requested", h => h.Slots["rollbackQueued"] = true),
            ("staging in progress", h => h.Rpm["transaction"] = new JsonArray("upgrade")),
            ("unreported queue", h => h.Rows[1]!["staged"] = true),
            ("no pinned fallback", h => h.Rows[2]!["pinned"] = false),
            ("all pinned", h => h.Rows[1]!["pinned"] = true),
            ("only rollback", h => { h.Rows.RemoveAt(2); h.Space = h.Space! with { Images = 2 }; }),
            ("shared boot files", h => h.Space = h.Space! with { Images = 2 }),
            ("missing pin state", h => h.Rows[1]!.AsObject().Remove("pinned")),
            ("incorrect boot order", h => { h.Rows.RemoveAt(0); h.Rows.Insert(1, Row('a')); }),
            ("different running serial", h => h.Rows[0]!["serial"] = 1),
            ("different root", h => h.Rows[1]!["osname"] = "other"),
            ("untrusted fallback", h => h.Rows[2]!["container-image-reference"] = "unverified"),
            ("invalid commit", h => h.Rows[1]!["checksum"] = "--delete"),
            ("live change", h => h.Rows[0]!["live-inprogress"] = Commit('f')),
            ("multiple candidates", h => { h.Rows.Add((JsonNode)Row('e')); h.Space = h.Space! with { Images = 4 }; })
        })
        {
            using var host = new Host();
            change(host);
            await host.Auto();
            Verify.That(host.Writes.Count == 0, "No automatic removal with " + reason);
        }
        using (var host = new Host())
        {
            using (FileLease.TryAcquire(host.Files.PathOf("updates/lock"))) await host.Auto();
            using (FileLease.TryAcquire(host.Files.PathOf("updates/power.lock"))) await host.Auto();
            Verify.That(host.Writes.Count == 0, "Defer to a concurrent deployment or power operation");
        }
        using (var host = new Host())
        {
            host.Rows.Insert(0, Row('d'));
            await Verify.Reject(host.Stage, "rpm-ostree can report a new queue before bootc", "staged deployment");
            Verify.That(host.Writes.Count == 0, "An inconsistent queue stops both cleanup and upgrade");
        }
        foreach (var change in new Action<Host>[]
        {
            h => h.Saved = Commit('f'),
            h => h.AfterSave = () => h.Rows[1]!["pinned"] = true,
            h => h.AfterSave = () => h.Slots["staged"] = Slot('d'),
            h => h.AfterSave = () => h.Rows[1]!["serial"] = 1
        })
        {
            using var host = new Host();
            change(host);
            await Verify.Reject(host.Stage, "Do not proceed after an unverified backup or changed inventory");
            Verify.That(host.Writes.SequenceEqual(["refs"]) && !host.Updater.PowerBlocked(),
                "A failed precondition leaves all deployments alone and releases the power lease");
        }
        using (var host = new Host { CleanupNoop = true })
        {
            await Verify.Reject(host.Stage, "Successful cleanup exit alone is insufficient", "verify /boot");
            Verify.That(host.Writes.SequenceEqual(["refs", "cleanup"]) && !host.Updater.PowerBlocked(),
                "Stop before upgrade if cleanup did not reclaim space");
        }
        using (var host = new Host())
        {
            host.AfterCleanup = () => host.Saved = "";
            await Verify.Reject(host.Stage, "The recovery commit must still resolve after pruning", "verify /boot");
            Verify.That(host.Writes.SequenceEqual(["refs", "cleanup"]), "Do not continue if recovery verification fails");
        }
        using (var host = new Host { Saved = "" })
        {
            await Verify.Reject(host.Auto, "A failed timer cleanup is reported", "recovery");
            host.Saved = Commit('b');
            await host.Auto();
            Verify.That(host.Writes.SequenceEqual(["refs"]), "A failed background attempt cannot repeat every minute");
            await host.Stage();
            Verify.That(host.Writes.SequenceEqual(["refs", "refs", "cleanup", "upgrade"]),
                "Staging checks space independently of the per-boot marker");
        }
    }
}
