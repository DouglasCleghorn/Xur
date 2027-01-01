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
        else if (status["staged"] != null && Text(result["pending"]?["image"]) != OsUpdate.Channel)
            result["problem"] = "Cannot verify the staged deployment. Check the boot order before updating.";
        else if (Boolean(result["rollbackQueued"]) && Text(result["previous"]?["image"]) != OsUpdate.Channel)
            result["problem"] = "Cannot verify the queued rollback. Check the boot order before updating.";
        if (Text(result["previous"]?["image"]) != OsUpdate.Channel) result["previous"] = null;
    }
}
