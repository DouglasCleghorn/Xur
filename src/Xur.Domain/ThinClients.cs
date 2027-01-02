namespace Xur.Domain;

// The control service resolves a seat revision before sending the hardware to
// the agent. The local menu never supplies a workload, account or command.
public sealed record LinkedWorkstation(string NodeId, string StationId);
public sealed record ThinClientLaunch(string Kind, string Gpu, SeatDefinition? Seat, bool SeatOnly = false,
    LinkedWorkstation? Desktop = null);
public sealed record ThinClientDisplay(string Gpu, string Name, string? Owner);
public sealed record ThinClientInventory(ThinClientDisplay[] Displays, string? Progress, string? Error,
    RoboticsReservation? Robotics = null);

// Only the agent can verify gamepad ownership. A saved definition can
// outlive its container, and recovery can reserve input without a definition.
public sealed record RoboticsReservation(string? WorkloadName)
{
    public string Reason() => WorkloadName == null ? "Robotics gamepad access needs verification."
        : $"{WorkloadName} reserves all gamepads.";
}

public static class ThinClients
{
    public const string Moonlight = "Moonlight", SteamLink = "SteamLink";
    public static void CheckAvailable(RoboticsReservation? robotics, string? displayOwner, bool atBoot = false)
    {
        if (robotics != null) throw new InvalidOperationException(atBoot
            ? $"Gamepads were unavailable at startup ({robotics.WorkloadName ?? "robotics"})." : robotics.Reason());
        if (displayOwner != null) throw new InvalidOperationException(atBoot
            ? $"The display was in use by {displayOwner}." : $"Display in use by {displayOwner}.");
    }

    public static string Name(string kind) => kind switch
    {
        Moonlight => "Moonlight",
        SteamLink => "Steam Link",
        _ => throw new InvalidOperationException("Choose Moonlight or Steam Link.")
    };

    // Keep native credentials separate from profile workloads and other seats.
    // Neither connector numbering nor the seat's display name is an identity.
    const string Prefix = "thin-client-";
    const int SuffixLength = 24;
    public static bool Reserved(string? id) => id?.Length == Prefix.Length + SuffixLength && id.StartsWith(Prefix, StringComparison.Ordinal)
        && id.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static Workload Build(ThinClientLaunch request, RecipeCatalog catalog)
    {
        var name = Name(request.Kind);
        var recipe = catalog.Recipes.SingleOrDefault(r => r.Kind == request.Kind)
            ?? throw new InvalidOperationException($"{name} is missing from the installed catalog.");
        if (string.IsNullOrEmpty(request.Gpu) || request.Seat != null && request.Seat.Gpu != request.Gpu)
            throw new InvalidOperationException("Choose a display on the selected seat.");
        var hardware = new { request.Kind, Seat = request.Seat?.Id, Gpu = request.Seat == null ? request.Gpu : null };
        MoonlightSettings? moonlight = request.Kind == Moonlight ? new() : null;
        if (request.Desktop is { } target)
        {
            if (moonlight == null || target.NodeId == null || target.StationId == null)
                throw new InvalidOperationException("Choose a linked workstation for Moonlight.");
            moonlight = new(NodeId:target.NodeId, StationId:target.StationId);
            moonlight.Validate();
        }
        // Keep managed pairings out of the native picker. A renamed server
        // or a new streaming port still resolves to the same private home.
        var identity = request.Desktop == null ? Canonical.Hash(hardware) : Canonical.Hash(new { hardware, request.Desktop });
        var id = Prefix + identity[..SuffixLength];
        var w = new Workload(id, name, recipe, [request.Gpu], id, Moonlight: moonlight);
        return request.Seat?.Assign(w) ?? w;
    }

    // Profile changes never stop console clients. Check before planning any
    // stops so a conflicting load cannot leave a partially unloaded profile.
    public static void CheckProfile(Workload[] target, Workload[] clients)
    {
        if (clients.Length == 0) return;
        if (target.FirstOrDefault(w => w.Recipe.Kind == "Robotics") is { } robot)
            throw new InvalidOperationException($"Quit all thin clients before loading {robot.Name}. It needs exclusive access to gamepads.");
        foreach (var client in clients)
        {
            if (target.Any(w => w.Gpus.Contains(client.Gpus.Single())))
                throw new InvalidOperationException($"Quit {client.Name} in Thin clients before using its hardware.");
        }
        if (clients.Any(c => c.Devices?.Primary == true) &&
            (target.Count(w => w.Recipe.UsesSeat) == 1 || target.Any(w => w.Devices?.Primary == true)))
            throw new InvalidOperationException("Quit the thin client using unassigned input before starting a profile display session.");
        StationDevicePolicy.Validate([.. target, .. clients]);
    }

    // Explicit controllers override hubs, and a hub can claim multiple input
    // devices. Comparing identifiers alone would miss a transfer of open nodes.
    public static StationDeviceAllocation[] CheckHandoff(Workload[] current, Workload[] target,
        StationDeviceInventory inventory, bool protectClientsOnly)
    {
        if (inventory.Errors.Length > 0)
            throw new InvalidOperationException("Could not verify input and audio devices. Refresh and try again.");
        var before = StationDevicePolicy.Plan(current, inventory);
        var after = StationDevicePolicy.Plan(target, inventory);
        if (after.Any(a => a.Problems.Contains(StationDevicePolicy.HubConflict)))
            throw new InvalidOperationException(StationDevicePolicy.HubConflict);
        foreach (var old in before)
        {
            if (protectClientsOnly && !Reserved(old.WorkloadId)) continue;
            var next = after.Single(a => a.WorkloadId == old.WorkloadId);
            if (old.Primary != next.Primary || old.Nodes.Except(next.Nodes).Any())
                throw new InvalidOperationException("Input or audio is in use by " +
                    current.Single(w => w.Id == old.WorkloadId).Name + ".");
        }
        return after;
    }
}
