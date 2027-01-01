using System.Text.Json.Nodes;
using static Xur.Util.JsonValues;

namespace Xur.Util;

// bootc deliberately omits the image for deployments with local RPMs or a
// regenerated initramfs. Resolve the same OSTree deployment, never just the
// first entry in rpm-ostree's boot order (that can be the next deployment).
static class OsDeployments
{
    const string SignedSource = "ostree-image-signed:docker://" + OsUpdate.Channel;

    public static bool NeedsRpm(JsonObject status) =>
        new[] { "booted", "staged", "rollback" }.Any(slot => Boolean(status[slot]?["incompatible"]));

    static JsonObject? Match(JsonNode? slot, JsonArray deployments, string role)
    {
        if (slot?["ostree"] is not JsonObject ostree || !Boolean(slot["incompatible"])) return null;
        var checksum = Text(ostree["checksum"]);
        var serial = Integer(ostree["deploySerial"]);
        var root = Text(ostree["stateroot"]);
        if (string.IsNullOrWhiteSpace(checksum) || serial == null || string.IsNullOrWhiteSpace(root)) return null;
        var matches = deployments.OfType<JsonObject>().Where(row =>
            Text(row["checksum"]) == checksum && Integer(row["serial"]) == serial && Text(row["osname"]) == root &&
            Boolean(row["booted"]) == (role == "booted") && Boolean(row["staged"]) == (role == "staged")).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    static bool IsDigest(string? value) => value is { Length: 71 } &&
        value.StartsWith("sha256:", StringComparison.Ordinal) && value.Skip(7).All(char.IsAsciiHexDigit);

    // The registry contributes display metadata only. Staging still follows
    // the verified signed origin, never a reference supplied by this cache.
    public static JsonObject? RegistryImage(JsonObject status, JsonObject info)
    {
        var installed = Text(status["current"]?["digest"]);
        var digest = Text(info["Digest"]);
        if (!IsDigest(installed) || !IsDigest(digest) || Text(info["Architecture"]) != "amd64" || Text(info["Os"]) != "linux")
            throw new UserError("Could not verify the stable Bazzite image metadata.");
        if (digest == installed) return null;
        var label = Text(info["Labels"]?["org.opencontainers.image.version"]);
        return new()
        {
            ["installed"] = installed, ["digest"] = digest,
            ["version"] = label is { Length: > 0 and <= 80 } && !label.Any(char.IsControl) ? label : digest
        };
    }

    public static JsonObject? CachedImage(JsonObject status, JsonObject cache)
    {
        var installed = Text(status["current"]?["digest"]);
        var digest = Text(cache["digest"]);
        if (Text(cache["installed"]) != installed || !IsDigest(digest) || digest == installed) return null;
        return new()
        {
            ["image"] = OsUpdate.Channel, ["digest"] = digest, ["downloadOnly"] = false,
            ["version"] = Text(cache["version"]) is { Length: > 0 } version ? version : digest
        };
    }

    static JsonObject? Image(JsonObject? row)
    {
        var digest = Text(row?["container-image-reference-digest"]);
        if (Text(row?["container-image-reference"]) != SignedSource || !IsDigest(digest)) return null;
        return new()
        {
            ["image"] = OsUpdate.Channel, ["digest"] = digest,
            ["version"] = Text(row?["version"]) is { Length: > 0 } version ? version : digest,
            ["downloadOnly"] = false
        };
    }

    internal sealed record Deployment(string Checksum, long Serial, string Digest, bool Pinned);

    // rpm-ostree cleanup --rollback removes *all* unpinned deployments after
    // the booted one. Account for the entire order, including entries that
    // bootc omits from its three named slots. Never select by version or index.
    public static Deployment[]? CleanupOrder(JsonObject raw, JsonObject rpm, BootSpace space)
    {
        // Missing flags cannot establish that a deployment is safe to remove.
        static bool? Flag(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<bool>(out var flag) ? flag : null;
        if (raw["status"] is not JsonObject status || status["staged"] != null ||
            status["rollbackQueued"] != null && Flag(status["rollbackQueued"]) != false ||
            raw["spec"]?["bootOrder"] is {} bootOrder && Text(bootOrder) != "default" ||
            !rpm.ContainsKey("transaction") || rpm["transaction"] != null ||
            rpm["deployments"] is not JsonArray rows || rows.Count < 2 || rows.Count != space.Images)
            return null;
        var order = new List<Deployment>();
        var commits = new HashSet<string>();
        foreach (var node in rows)
        {
            if (node is not JsonObject row || Text(row["osname"]) != space.Stateroot ||
                Text(row["checksum"]) is not {} checksum || !BootSpace.Checksum(checksum) || !commits.Add(checksum) ||
                Integer(row["serial"]) is not long serial || serial < 0 ||
                Text(Image(row)?["digest"]) is not {} digest || Text(row["unlocked"]) != "none" ||
                row["live-inprogress"] != null || row["live-replaced"] != null ||
                Flag(row["booted"]) != (order.Count == 0) || Flag(row["staged"]) != false ||
                Flag(row["pinned"]) is not bool pinned) return null;
            order.Add(new(checksum, serial, digest, pinned));
        }
        var snapshot = OsUpdate.Snapshot(raw, rpm);
        bool Matches(string role, string field, Deployment item) =>
            status[role]?["ostree"] is JsonObject entry && Text(entry["stateroot"]) == space.Stateroot &&
            Text(entry["checksum"]) == item.Checksum && Integer(entry["deploySerial"]) == item.Serial &&
            Text(snapshot[field]?["digest"]) == item.Digest;
        if (snapshot["problem"] != null || !Matches("booted", "current", order[0]) ||
            !order.Skip(1).Any(item => Matches("rollback", "previous", item))) return null;
        return order.ToArray();
    }

    public static void Resolve(JsonObject result, JsonObject status, JsonObject? rpm)
    {
        var deployments = rpm?["deployments"] as JsonArray ?? [];
        var running = Match(status["booted"], deployments, "booted");
        if (Boolean(status["booted"]?["incompatible"]))
        {
            result["layered"] = true;
            result["current"] = Image(running);
            result["available"] = null;
            // rpm-ostree's cached update describes a diff against this exact
            // commit. Its reference digest is the installed base, not the target.
            if (running != null && result["current"] != null && rpm?["cached-update"] is JsonObject update &&
                Text(update["update-sha256"]) == Text(running["checksum"]) &&
                (update["manifest-diff"] != null || update["rpm-diff"] != null))
            {
                result["available"] = new JsonObject
                {
                    ["version"] = Text(update["version"]) is { Length: > 0 } version ? version : "Package update",
                    ["digest"] = null, ["image"] = OsUpdate.Channel, ["downloadOnly"] = false
                };
            }
        }
        foreach (var (role, field) in new[] { ("staged", "pending"), ("rollback", "previous") })
            if (Boolean(status[role]?["incompatible"]))
                result[field] = Image(Match(status[role], deployments, role));

        if (result["current"] == null)
            result["problem"] = "Cannot verify the running OS image. Check the signed Bazzite origin in rpm-ostree status.";
        else if (Text(result["current"]?["image"]) != OsUpdate.Channel)
            result["problem"] = "The booted deployment does not track the configured upstream channel.";
        else if (status["staged"] != null ? Text(result["pending"]?["image"]) != OsUpdate.Channel
            : deployments.OfType<JsonObject>().Any(row => Boolean(row["staged"])))
            result["problem"] = "Cannot verify the staged deployment. Check the boot order before updating.";
        else if (Boolean(result["rollbackQueued"]) && Text(result["previous"]?["image"]) != OsUpdate.Channel)
            result["problem"] = "Cannot verify the queued rollback. Check the boot order before updating.";
        if (Text(result["previous"]?["image"]) != OsUpdate.Channel) result["previous"] = null;
    }
}
