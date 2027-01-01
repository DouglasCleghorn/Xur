using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xur.Agent;

// Shared by the browser asset restore and the independent host-side installer.
// Resolve the digest and download URL from the same stable release.
internal sealed record MoonlightRelease(string Tag, string Digest)
{
    const string Project = "MrCreativ3001/moonlight-web-stream";
    const string Asset = "moonlight-web-x86_64-unknown-linux-gnu.tar.gz";
    public string Source => $"https://github.com/{Project}/tree/{Tag}";
    public string License => $"https://raw.githubusercontent.com/{Project}/{Tag}/LICENSE";

    public static async Task<MoonlightRelease> Latest(HttpClient client, CancellationToken stop)
    {
        var release = JsonElement.Parse(await client.GetByteArrayAsync($"https://api.github.com/repos/{Project}/releases/latest", stop));
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var asset = release.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("name").GetString() == Asset);
        var digest = asset.GetProperty("digest").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") || !Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z"))
            throw new InvalidDataException("Missing Moonlight Web stable release or SHA-256 digest.");
        return new(tag, digest[7..]);
    }

    public async Task Extract(HttpClient client, string destination, bool viewer, CancellationToken stop)
    {
        var bytes = await client.GetByteArrayAsync($"https://github.com/{Project}/releases/download/{Tag}/{Asset}", stop);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != Digest)
            throw new InvalidDataException("Moonlight Web archive checksum failed.");
        Directory.CreateDirectory(destination);
        using var compressed = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var archive = new TarReader(compressed);
        while (await archive.GetNextEntryAsync(cancellationToken: stop) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            if (viewer ? !Regex.IsMatch(entry.Name, @"\Apackage/static/(stream\.js|[0-9]+\.js|[a-zA-Z0-9]+\.(wasm|svg|png))\z")
                       : entry.Name != "package/web-server") continue;
            await using var output = new FileStream(Path.Combine(destination, Path.GetFileName(entry.Name)), FileMode.CreateNew);
            await entry.DataStream!.CopyToAsync(output, stop);
        }
        if (!File.Exists(Path.Combine(destination, viewer ? "stream.js" : "web-server")) ||
            viewer && (!Directory.EnumerateFiles(destination, "*.wasm").Any() || !Directory.EnumerateFiles(destination, "*.js").Skip(1).Any()))
            throw new InvalidDataException("Unexpected Moonlight Web release layout.");
    }
}
