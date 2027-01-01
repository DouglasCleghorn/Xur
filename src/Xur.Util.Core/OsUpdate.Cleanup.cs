using System.Text;
using Xur.IO;

namespace Xur.Util;

public sealed partial class OsUpdate
{
    const string RecoveryRef = "xur/boot-cleanup";
    const string HostRepository = "--repo=/sysroot/ostree/repo";

    // A locally rebuilt driver can stage its own deployment between Xur
    // updates. Make room after a healthy boot, before that deployment exists.
    async Task MaintainBoot(CancellationToken token)
    {
        var marker = Path.Combine(runDirectory, "xur-os-boot-checked");
        if (bootSpace == null || File.Exists(marker) || !Automatic() || Deploying) return;
        Directory.CreateDirectory(state, (UnixFileMode)0x1c0);
        using var lease = FileLease.TryAcquire(PathOf("lock"));
        if (lease == null || File.Exists(marker) || Deploying) return;
        if (bootSpace() is not { Low: true, Images: >= 3 } space)
        {
            files.Write(marker, []);
            return;
        }
        var health = await runtime.Run(["systemctl", "show", "--property=ActiveState", "--value",
            "greenboot-healthcheck.service"], 10, token);
        if (Encoding.UTF8.GetString(health).Trim() != "active") return;
        using var guard = FileLease.TryAcquire(PathOf("power.lock"));
        if (guard == null || !Automatic()) return;
        // A failed write must not be retried every minute. Explicit staging
        // always performs a separate check, regardless of the boot marker.
        files.Write(marker, []);
        await ReclaimBoot(space, Guid.NewGuid(), null, token);
    }

    // Caller holds both the deployment and power leases. In particular, never
    // prune with a staged deployment: OSTree's early space recovery can drop it.
    async Task ReclaimBoot(BootSpace space, Guid id, Stream? log, CancellationToken token)
    {
        async Task Report(string message)
        {
            if (log == null) Console.Error.WriteLine(message);
            else
            {
                await log.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), token);
                await log.FlushAsync(token);
            }
        }
        async Task<OsDeployments.Deployment[]?> Order(BootSpace sample) =>
            OsDeployments.CleanupOrder(await Bootc(token), await RpmStatus(token), sample);

        await Report(space.Description);
        if (space.Images < 3) return;
        var before = await Order(space);
        var candidates = before?.Skip(1).Where(d => !d.Pinned).ToArray();
        if (before == null || candidates is not [var candidate] || !before.Skip(1).Any(d => d.Pinned))
        {
            await Report("Skipping /boot cleanup. No single redundant rollback could be verified.");
            return;
        }
        var retained = before.Where(d => d != candidate).ToArray();
        // Keep one recoverable commit in the OSTree repository. Do not
        // accumulate a new ref on every update or copy private /etc data.
        await Report($"Saving rollback {candidate.Checksum} as {RecoveryRef} before cleanup.");
        await RunNative(id, log ?? Stream.Null, "ostree",
            ["refs", HostRepository, "--force", "--create=" + RecoveryRef, candidate.Checksum], 60, token);
        async Task<bool> Saved() => Encoding.UTF8.GetString(
            await runtime.Run(["ostree", "rev-parse", HostRepository, RecoveryRef], 15, token)).Trim() == candidate.Checksum;
        if (!await Saved())
            throw new UserError("Cannot confirm the recovery commit. No rollback was removed.");

        if (bootSpace?.Invoke() is not { Low: true } current || current.Stateroot != space.Stateroot ||
            (await Order(current))?.SequenceEqual(before) != true)
            throw new UserError("Boot storage or deployment order changed. Cleanup cancelled.");
        await RunNative(id, log ?? Stream.Null, "rpm-ostree", ["cleanup", "--rollback"], 300, token);
        if (bootSpace() is not {} after || after.Stateroot != space.Stateroot ||
            (await Order(after))?.SequenceEqual(retained) != true || after.Available <= current.Available || !await Saved())
            throw new UserError("Could not verify /boot cleanup. Check the boot order and available space.");
        await Report($"Removed the redundant rollback. {after.Description}");
    }
}
