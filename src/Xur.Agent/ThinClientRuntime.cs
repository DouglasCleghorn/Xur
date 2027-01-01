using Xur.Domain;

namespace Xur.Agent;

public sealed partial class WorkloadRuntime
{
    // Only one console launch can acquire unassigned input at a time. A
    // registered client remains discoverable after an agent restart via /run.
    sealed record OpeningClient(Workload Workload, string Message, long Started);
    readonly SemaphoreSlim thinClientGate = new(1, 1);
    volatile OpeningClient? opening;
    volatile string? thinClientError;

    // Game input belongs to the native app, so the TUI's idle timer can
    // expire during play. Wake it before handing the display back.
    static async Task WakeAfterClient()
    {
        try
        {
            using var control = LocalClient.Create(Path.Combine(Environment.GetEnvironmentVariable("XUR_RUN") ?? "/run/xur", "control.sock"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var response = await control.PostAsync("/local/thin-clients/closed", null, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { /* Control may be restarting. Never keep the display reserved for a wake request. */ }
    }

    Workload[] ConsoleReservations()
    {
        var pending = opening;
        var running = StationSeats.ConsoleClients();
        return pending == null || running.Any(w => w.Id == pending.Workload.Id)
            ? running : [.. running, pending.Workload];
    }

    Workload[] ReservedHardware() => Definitions().Concat(StationSeats.ProfileSeats())
        .Concat(Compute?.Services().Where(s => s.Enabled).Select(s => s.Workload) ?? [])
        .DistinctBy(w => w.Id).ToArray();

    internal static ThinClientDisplay[] ClientDisplays(GpuDevice[] gpus, Workload[] reserved)
    {
        return gpus.Where(g => g.Cards is { Length: > 0 } && g.Displays is { Length: > 0 }).Select(g =>
        {
            var outputs = string.Join(", ", g.Displays!.Select(d =>
                DisplayPower.MonitorName(d) is { Length: > 0 } name ? $"{name} ({d})" : d));
            var owner = reserved.FirstOrDefault(w => w.Gpus.Contains(g.Pci))?.Name;
            return new ThinClientDisplay(g.Pci, $"{outputs} · {g.DisplayName}", owner);
        }).ToArray();
    }

    public async Task<ThinClientInventory> ThinClientStatus()
    {
        var gpus = await GpuInventory.Observe(probeRuntime: false);
        var reserved = ReservedHardware();
        var current = opening;
        var progress = current == null ? null : $"{current.Message} ({(Environment.TickCount64-current.Started)/1000}s)";
        return new(ClientDisplays(gpus, reserved), progress, thinClientError,
            await robotWeb.ControllerReservation(reserved));
    }

    public async Task LaunchThinClient(ThinClientLaunch request)
    {
        if (!await thinClientGate.WaitAsync(0)) throw new InvalidOperationException("A thin client is already starting.");
        try
        {
            var w = ThinClients.Build(request, catalog);
            var reserved = ReservedHardware();
            var gpus = await GpuInventory.Observe(probeRuntime: false);
            var selected = ClientDisplays(gpus, reserved).SingleOrDefault(d => d.Gpu == request.Gpu)
                ?? throw new InvalidOperationException("Connect a display to the selected GPU and try again.");
            ThinClients.CheckAvailable(await robotWeb.ControllerReservation(reserved), selected.Owner);
            var seats = reserved.Where(s => s.Recipe.UsesSeat).ToArray();
            w = StationSeats.AssignClientDevices(seats, w, StationDeviceInventoryReader.Read(gpus), request.SeatOnly);
            thinClientError = null;
            opening = new(w, $"Checking {w.Name}", Environment.TickCount64);
            display.Invalidate();
            // The request returns before package installation. The TUI and
            // other consoles can refresh status throughout the download.
            _ = Task.Run(() => OpenThinClient(w));
        }
        catch
        {
            thinClientGate.Release();
            throw;
        }
    }

    async Task OpenThinClient(Workload w)
    {
        var pci = w.Gpus.Single();
        var handoff = false;
        try
        {
            await using var operation = await Stops.Enter();
            await using var allocation = await Stops.Resources(["workload:"+w.Id, "user:"+StationAccounts.Username(w), "gpu:"+pci, RobotControllers]);
            if (StorageMoveBusy) throw new InvalidOperationException("Wait for the storage move to finish.");
            var gpu = (await GpuInventory.Observe()).SingleOrDefault(g => g.Pci == pci)
                ?? throw new InvalidOperationException("The display adapter was disconnected.");
            var card = StreamingClientRuntime.DisplayCard(gpu);
            async Task CheckAvailable()
            {
                var reserved = ReservedHardware();
                var other = reserved.FirstOrDefault(d => d.Id != w.Id && d.Gpus.Contains(pci));
                ThinClients.CheckAvailable(await robotWeb.ControllerReservation(reserved), other?.Name);
            }
            await CheckAvailable();
            if (StationSeats.Registered(w.Id) || !await clients.Closed(w))
                throw new InvalidOperationException($"{w.Name} is already running.");
            await GpuInventory.VerifyReleased([gpu]);
            openingClients[w.Id] = 0;
            try
            {
                opening = opening! with { Message = $"Preparing {w.Name} · installing if needed" };
                await clients.Start(w, gpu, async () =>
                {
                    await CheckAvailable();
                    var current = (await GpuInventory.Observe(probeRuntime:false)).SingleOrDefault(g => g.Pci == pci);
                    if (current == null || StreamingClientRuntime.DisplayCard(current) != card)
                        throw new InvalidOperationException("The display changed during setup. Choose it again.");
                    opening = opening! with { Message = $"Opening {w.Name}" };
                    handoff = true;
                    if (consoles != null) await consoles.Release(pci);
                    await GpuInventory.VerifyReleased([gpu]);
                });
            }
            finally
            {
                openingClients.TryRemove(w.Id, out _);
                if (handoff && consoles != null) await consoles.FinishHandoff(pci);
            }
        }
        catch (Exception error)
        {
            var reason = error is InvalidOperationException ? Redaction.Logs(error.Message) : "Check the display, network and client logs.";
            thinClientError = $"{w.Name} failed to start. {reason}";
            Console.Error.WriteLine(thinClientError);
            await WakeAfterClient();
        }
        finally
        {
            opening = null;
            display.Invalidate();
            thinClientGate.Release();
        }
    }
}
