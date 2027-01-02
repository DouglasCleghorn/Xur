using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed record ThinClientChoice(string Kind, string? Gpu = null, string? SeatId = null, long? SeatRevision = null,
    LinkedWorkstation? Desktop = null);
public sealed record ThinClientDesktop(string Server, string Name, string State, LinkedWorkstation? Target);
public sealed record ClientTarget(string Gpu, string Label, string? Owner, string? SeatId, long? SeatRevision)
{
    public ThinClientChoice Select(string kind, LinkedWorkstation? desktop = null) => new(kind, Gpu, SeatId, SeatRevision, desktop);
}
public sealed record ThinClientMenu(ClientTarget[] Targets, ThinClientChoice[] Boot, string? Progress, string? Error,
    RoboticsReservation? Robotics);

public static class ThinClientEndpoints
{
    public static void MapThinClients(this WebApplication app, bool installer, HttpClient agent,
        ProfileManager manager, ProfileAccessSettings access, Func<CancellationToken, string?, Task<LinkedServer[]>>? directory = null)
    {
        IResult Disabled() => Results.Json(new { error = "Thin clients are disabled. Check Profile access in Settings." }, statusCode: 403);
        async Task<IResult> Local(Func<Task<IResult>> action)
        {
            if (installer || !access.ConsoleAllowed) return Disabled();
            try { return await action(); }
            catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
            {
                return Results.Json(new { error = "Cannot reach the thin client service. Refresh to retry." }, statusCode: 503);
            }
        }

        // Only contact peers on explicit discovery or selection. Console
        // refreshes and boot launches must work with every peer offline.
        async Task<ThinClientDesktop[]> Desktops(CancellationToken stop, string? onlyId = null)
        {
            if (directory == null) return [];
            var items = new List<ThinClientDesktop>();
            foreach (var server in await directory(stop, onlyId))
            {
                if (server.State is "Unreachable" or "Expired")
                    items.Add(new(server.Name, "", server.State, null));
                if (server.State != "Online") continue;
                if (server.Desktops.Length == 0) items.Add(new(server.Name, "", "No workstations loaded", null));
                foreach (var desktop in server.Desktops)
                    items.Add(new(server.Name, desktop.Name, desktop.State, desktop.State == "Ready"
                        ? new(server.Id, desktop.Id) : null));
            }
            return items.OrderBy(d => d.Target == null).ThenBy(d => d.Server, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        async Task<IResult> Menu() => Results.Json(await manager.ClientMenu(agent));
        Task<IResult> Select(ThinClientChoice choice, bool boot, CancellationToken stop) => Local(async () =>
        {
            if (choice.Desktop is { } target && (boot || choice.Kind != ThinClients.Moonlight || target.NodeId == null ||
                !(await Desktops(stop, target.NodeId)).Any(d => d.Target == target)))
                throw new InvalidOperationException("The linked workstation is unavailable. Open Moonlight to choose again.");
            await manager.SelectClient(agent, access, choice, boot);
            return await Menu();
        });
        app.MapGet("/local/thin-clients", () => Local(Menu));
        app.MapGet("/local/thin-clients/desktops", (CancellationToken stop) => Local(async () =>
        {
            var items = await Desktops(stop);
            return access.ConsoleAllowed ? Results.Json(items) : Disabled();
        }));
        if (!installer) app.MapPost("/local/thin-clients/closed", () =>
        {
            LocalConsole.Wake();
            return Results.Ok();
        });
        app.MapPost("/local/thin-clients/start", (ThinClientChoice choice, CancellationToken stop) => Select(choice, false, stop));
        app.MapPost("/local/thin-clients/boot", (ThinClientChoice choice, CancellationToken stop) => Select(choice, true, stop));
    }
}

public sealed partial class ProfileManager
{
    // Store only the explicit boot preference and the last attempted boot.
    // Neither interactive nor automatic launches edit the active profile.
    const string ClientBoot = "thin-client-boot";
    sealed record BootClient(ThinClientChoice Choice, string Boot);
    static readonly string CurrentBoot = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
    string? bootError;

    SeatDefinition? ClientSeat(ThinClientChoice choice) =>
        choice.SeatId == null ? null : store.Get<SeatDefinition>("seat", choice.SeatId);
    bool HasAssignedInput(ThinClientChoice choice) =>
        ClientSeat(choice) is { Controllers.Length: > 0 } or { Usb.Length: > 0 };

    async Task<ThinClientMenu> ReadClientMenu(HttpClient agent)
    {
        var state = await agent.GetFromJsonAsync<ThinClientInventory>("/thin-clients")
            ?? throw new InvalidOperationException("Thin client status unavailable.");
        var seats = store.List<SeatDefinition>("seat").OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var active = store.Get<Profile>("active", "current")?.Workloads ?? [];
        var targets = new List<ClientTarget>();
        foreach (var display in state.Displays)
        {
            // A committed workload may still be waiting for restoration.
            var owner = display.Owner ?? active.FirstOrDefault(w => w.Gpus.Contains(display.Gpu))?.Name;
            foreach (var seat in seats.Where(s => s.Gpu == display.Gpu).DefaultIfEmpty())
            {
                var label = seat == null ? display.Name : $"{seat.Name} · {display.Name}";
                targets.Add(new(display.Gpu, label, owner, seat?.Id, seat?.Revision));
            }
        }
        return new(targets.ToArray(), store.List<BootClient>(ClientBoot).Select(b => b.Choice).ToArray(),
            state.Progress, bootError ?? state.Error, state.Robotics);
    }

    public async Task<ThinClientMenu> ClientMenu(HttpClient agent)
    {
        await gate.WaitAsync();
        try { return await ReadClientMenu(agent); }
        finally { gate.Release(); }
    }

    async Task StartClient(HttpClient agent, ProfileAccessSettings access, ThinClientChoice choice, bool seatOnly = false)
    {
        if (!access.ConsoleAllowed || File.Exists(ApplicationMaintenance.Marker))
            throw new InvalidOperationException("Console launches are currently disabled.");
        var launch = new ThinClientLaunch(choice.Kind, choice.Gpu!, ClientSeat(choice), seatOnly, choice.Desktop);
        using var response = await agent.PostAsJsonAsync("/thin-clients/start", launch);
        if (!response.IsSuccessStatusCode)
        {
            var data = await response.Content.ReadFromJsonAsync<JsonElement>();
            throw new InvalidOperationException(data.TryGetProperty("error", out var message)
                ? message.GetString() : "The thin client could not start.");
        }
    }

    public async Task SelectClient(HttpClient agent, ProfileAccessSettings access, ThinClientChoice choice, bool boot)
    {
        await gate.WaitAsync();
        try
        {
            if (!access.ConsoleAllowed) throw new InvalidOperationException("Console launches are disabled.");
            ThinClients.Name(choice.Kind);
            if (boot && choice.Gpu == null)
            {
                store.Remove(ClientBoot, choice.Kind);
                bootError = null;
                return;
            }
            Idle();
            var menu = await ReadClientMenu(agent);
            var target = menu.Targets.SingleOrDefault(t => t.Select(choice.Kind, choice.Desktop) == choice)
                ?? throw new InvalidOperationException("The display or seat changed. Refresh and choose it again.");
            ThinClients.CheckAvailable(menu.Robotics, target.Owner);
            if (boot)
            {
                var other = menu.Boot.FirstOrDefault(c => c.Kind != choice.Kind);
                if (other != null && other.Gpu == choice.Gpu)
                    throw new InvalidOperationException($"Turn off Start on boot for {ThinClients.Name(other.Kind)} before using this display.");
                if (other != null && !HasAssignedInput(choice) && !HasAssignedInput(other))
                    throw new InvalidOperationException("To start both clients, choose a seat with its own controller or keyboard for one of them.");
                store.Put(ClientBoot, choice.Kind, new BootClient(choice, CurrentBoot));
            }
            else await StartClient(agent, access, choice);
            bootError = null;
        }
        finally { gate.Release(); }
    }

    public async Task<bool> RestoreThinClients(HttpClient agent, ProfileAccessSettings access, CancellationToken stop)
    {
        BootClient[] pending;
        await gate.WaitAsync(stop);
        try
        {
            pending = store.List<BootClient>(ClientBoot).Where(b => b.Boot != CurrentBoot)
                .OrderByDescending(b => HasAssignedInput(b.Choice)).ToArray();
            // Claim once before dispatch. Closing a client or restarting either
            // service during this boot must never reopen the native picker.
            foreach (var item in pending) store.Put(ClientBoot, item.Choice.Kind, item with { Boot = CurrentBoot });
        }
        finally { gate.Release(); }
        if (pending.Length == 0 || !access.ConsoleAllowed) return false;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < pending.Length; i++)
            {
                var choice = pending[i].Choice;
                var failures = 0;
                while (!stop.IsCancellationRequested)
                {
                    bool dispatching = false;
                    await gate.WaitAsync(stop);
                    try
                    {
                        if (!access.ConsoleAllowed || store.Get<BootClient>(ClientBoot, choice.Kind)?.Choice != choice) break;
                        var menu = await ReadClientMenu(agent);
                        if (menu.Progress == null)
                        {
                            Idle();
                            var target = menu.Targets.SingleOrDefault(t => t.Gpu == choice.Gpu && t.SeatId == choice.SeatId)
                                ?? throw new InvalidOperationException("The selected display or seat is unavailable.");
                            // Retry delayed hardware discovery, never an occupied
                            // display or an ambiguous result from a start request.
                            dispatching = true;
                            ThinClients.CheckAvailable(menu.Robotics, target.Owner, atBoot: true);
                            await StartClient(agent, access, target.Select(choice.Kind), seatOnly: i + 1 < pending.Length);
                            break;
                        }
                    }
                    catch (Exception e) when (e is InvalidOperationException or HttpRequestException or JsonException or OperationCanceledException)
                    {
                        if (dispatching || ++failures >= 12)
                        {
                            bootError = $"{ThinClients.Name(choice.Kind)} did not start at boot. " +
                                (e is InvalidOperationException ? e.Message : "The agent is unavailable.");
                            Console.Error.WriteLine(bootError);
                            break;
                        }
                    }
                    finally { gate.Release(); }
                    await Task.Delay(TimeSpan.FromSeconds(5), stop);
                }
            }
        }, stop);
        return true;
    }
}
