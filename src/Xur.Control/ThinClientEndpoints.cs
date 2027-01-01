using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed record ThinClientChoice(string Kind, string? Gpu = null, string? SeatId = null, long? SeatRevision = null);
public sealed record ClientTarget(string Gpu, string Label, string? Owner, string? SeatId, long? SeatRevision)
{
    public ThinClientChoice Select(string kind) => new(kind, Gpu, SeatId, SeatRevision);
}
public sealed record ThinClientMenu(ClientTarget[] Targets, ThinClientChoice[] Boot, string? Progress, string? Error);

public static class ThinClientEndpoints
{
    public static void MapThinClients(this WebApplication app, bool installer, HttpClient agent,
        ProfileManager manager, ProfileAccessSettings access)
    {
        async Task<IResult> Local(Func<Task> action)
        {
            if (installer || !access.ConsoleAllowed)
                return Results.Json(new { error = "Thin clients are disabled. Check Profile access in Settings." }, statusCode: 403);
            try
            {
                await action();
                return Results.Json(await manager.ClientMenu(agent));
            }
            catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
            {
                return Results.Json(new { error = "Cannot reach the thin client service. Refresh to retry." }, statusCode: 503);
            }
        }

        app.MapGet("/local/thin-clients", () => Local(() => Task.CompletedTask));
        if (!installer) app.MapPost("/local/thin-clients/closed", () =>
        {
            LocalConsole.Wake();
            return Results.Ok();
        });
        app.MapPost("/local/thin-clients/start", (ThinClientChoice choice) =>
            Local(() => manager.SelectClient(agent, access, choice, false)));
        app.MapPost("/local/thin-clients/boot", (ThinClientChoice choice) =>
            Local(() => manager.SelectClient(agent, access, choice, true)));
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
            var owner = display.Owner ?? active.FirstOrDefault(w => w.Recipe.Kind == "Robotics" || w.Gpus.Contains(display.Gpu))?.Name;
            foreach (var seat in seats.Where(s => s.Gpu == display.Gpu).DefaultIfEmpty())
            {
                var label = seat == null ? display.Name : $"{seat.Name} · {display.Name}";
                targets.Add(new(display.Gpu, label, owner, seat?.Id, seat?.Revision));
            }
        }
        return new(targets.ToArray(), store.List<BootClient>(ClientBoot).Select(b => b.Choice).ToArray(),
            state.Progress, bootError ?? state.Error);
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
        var launch = new ThinClientLaunch(choice.Kind, choice.Gpu!, ClientSeat(choice), seatOnly);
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
            var target = menu.Targets.SingleOrDefault(t => t.Select(choice.Kind) == choice)
                ?? throw new InvalidOperationException("The display or seat changed. Refresh and choose it again.");
            if (target.Owner != null) throw new InvalidOperationException("Hardware in use by " + target.Owner + ".");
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
                            if (target.Owner != null) throw new InvalidOperationException("Hardware in use by " + target.Owner + ".");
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
