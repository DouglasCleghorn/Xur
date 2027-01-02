using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Xur.Domain;
using Xur.Util;

namespace Xur.Agent;

// A wireless pad can come back on the same event number with a new inode.
internal sealed record MoonlightPad(string Client, string Node, string Identity)
{
    internal static IEnumerable<MoonlightPad> Assigned(Workload w, StationDeviceInventory inventory,
        string[] nodes, string[] identities)
    {
        if (!ThinClients.Reserved(w.Id) || w.Recipe.Kind != ThinClients.Moonlight) yield break;
        for (int i = 0; i < nodes.Length; i++)
            if (Regex.IsMatch(nodes[i], @"\A/dev/input/event[0-9]+\z") && inventory.Devices.Any(d =>
                d.Node == nodes[i] && d.Kind == "Input" && d.ControllerId != null && d.Station == null))
                yield return new(w.Id, nodes[i], identities[i]);
    }
}

internal sealed class MoonlightExitHold
{
    bool armed;
    long? started;
    long last;

    internal bool Update(long now, bool left, bool right)
    {
        // Require neutral after attaching, missing samples or firing once.
        if (now - last > 500) armed = false;
        last = now;
        if (!left && !right) armed = true;
        if (!armed || !left || !right) { started = null; return false; }
        started ??= now;
        if (now - started < 3000) return false;
        armed = false;
        return true;
    }
}

// Observe current evdev state without grabbing the device or consuming
// Moonlight's events. This also works when a Qt dialog stops pumping SDL.
internal sealed class MoonlightController(SafeFileHandle handle, Workload client, string invocation,
    Func<SafeFileHandle,nuint,byte[],int>? ioctl = null) : IDisposable
{
    internal Workload Client => client;
    readonly MoonlightExitHold hold = new();
    readonly byte[] bits = new byte[40];
    const int South = 0x130, Left = 0x13d, Right = 0x13e; // BTN_SOUTH, BTN_THUMBL, BTN_THUMBR
    bool Down(int code) => (bits[code / 8] & (1 << (code % 8))) != 0;

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int InteropIoctl(SafeFileHandle fd, nuint request, [Out] byte[] value);

    void Read(uint number)
    {
        using var trace = Xur.IO.PlatformTrace.Native("libc.ioctl");
        // _IOR('E', number, byte[40]) covers all the gamepad buttons above.
        if ((ioctl ?? InteropIoctl)(handle, 0x80004500U | (uint)(bits.Length << 16) | number, bits) != bits.Length)
            throw new IOException("Gamepad disconnected.");
    }

    internal bool Matches(MoonlightPad pad)
    {
        if (StationDeviceAccess.Identity(Linux.Inspect(handle)) != pad.Identity) return false;
        Read(0x21); // EVIOCGBIT(EV_KEY) excludes sibling keyboard interfaces.
        return Down(South) && Down(Left) && Down(Right);
    }

    internal bool Poll(long now)
    {
        Read(0x18); // EVIOCGKEY
        return hold.Update(now, Down(Left), Down(Right));
    }

    internal bool StillHeld(RuntimeInstance? current)
    {
        if (current is not { State: "running" } || current.Id != client.Id || current.InstanceId != invocation ||
            current.Fingerprint != client.Fingerprint) return false;
        Read(0x18);
        return Down(Left) && Down(Right);
    }

    public void Dispose() => handle.Dispose();
}

public sealed partial class WorkloadRuntime
{
    async Task WatchMoonlightExit(CancellationToken stop)
    {
        var readers = new Dictionary<MoonlightPad, MoonlightController>();
        MoonlightPad[] previous = [];
        void Remove(MoonlightPad pad)
        {
            if (readers.Remove(pad, out var reader)) reader.Dispose();
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var pads = StationSeats.MoonlightPads;
                if (pads.Length > 0 && robotWeb.OwnsControllers) pads = [];
                // Retry unsupported interfaces and hot unplugs only when the
                // reconciler supplies a fresh snapshot, not on every button poll.
                var refresh = pads != previous;
                previous = pads;
                if (refresh) foreach (var stale in readers.Keys.Except(pads).ToArray()) Remove(stale);
                foreach (var pad in pads)
                {
                    try
                    {
                        if (openingClients.ContainsKey(pad.Client)) { Remove(pad); continue; }
                        if (!readers.TryGetValue(pad, out var reader))
                        {
                            if (!refresh) continue;
                            var w = StationSeats.ConsoleClients().SingleOrDefault(c => c.Id == pad.Client);
                            if (w?.Recipe.Kind != ThinClients.Moonlight ||
                                await clients.Inspect(w) is not { State: "running" } live ||
                                !StationSeats.MoonlightPads.Contains(pad) || robotWeb.OwnsControllers) continue;
                            reader = new(Linux.OpenRead(pad.Node, 0x800), w, live.InstanceId); // O_NONBLOCK
                            readers.Add(pad, reader);
                            if (!reader.Matches(pad)) { Remove(pad); continue; }
                        }
                        if (!reader.Poll(Environment.TickCount64)) continue;
                        await ReleaseClient(reader.Client, async () =>
                            !robotWeb.OwnsControllers && StationSeats.MoonlightPads.Contains(pad) &&
                            StationDeviceAccess.Identity(pad.Node) == pad.Identity &&
                            reader.StillHeld(await clients.Inspect(reader.Client)));
                        Remove(pad);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { Remove(pad); } // Hot unplug. Reopen only after the next assignment matches.
                    catch (Exception e)
                    {
                        Remove(pad);
                        Console.Error.WriteLine("Moonlight controller exit failed: " + Redaction.Logs(e.Message));
                    }
                }
                await Task.Delay(pads.Length == 0 ? 1000 : 100, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { foreach (var reader in readers.Values) reader.Dispose(); }
    }
}
