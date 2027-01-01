using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Xur.Agent;

internal sealed class T3OsException(string message) : Exception(message);
internal record T3OsRelease(string Version, string Sha256, byte[] Archive);

internal interface IT3OsReleases
{
    Task<string> Latest(CancellationToken stop);
    Task<T3OsRelease> Download(string version, CancellationToken stop);
}

internal sealed class T3OsReleases(HttpClient http) : IT3OsReleases
{
    const string Releases = "https://github.com/pingdotgg/t3os/releases/";
    const string Archive = "t3os.tar.gz";
    const string VersionPattern = @"[0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}";

    public async Task<string> Latest(CancellationToken stop)
    {
        using var response = await http.GetAsync(Releases + "latest", HttpCompletionOption.ResponseHeadersRead, stop);
        response.EnsureSuccessStatusCode();
        var tag = response.RequestMessage?.RequestUri?.AbsoluteUri ?? "";
        var match = Regex.Match(tag, @"\A" + Regex.Escape(Releases + "tag/v") + "(" + VersionPattern + @")\z");
        if (!match.Success) throw new T3OsException("The latest t3os release uses an unrecognized tag.");
        return match.Groups[1].Value;
    }

    public async Task<T3OsRelease> Download(string version, CancellationToken stop)
    {
        if (!Regex.IsMatch(version, @"\A" + VersionPattern + @"\z")) throw new T3OsException("Invalid t3os version.");
        // Resolve latest once. A concurrent release must never change one of the two asset URLs.
        var url = Releases + "download/v" + version + "/" + Archive;
        var checksum = await http.GetStringAsync(url + ".sha256", stop);
        var bytes = await http.GetByteArrayAsync(url, stop);
        return Verify(version, checksum, bytes);
    }

    internal static T3OsRelease Verify(string version, string checksum, byte[] bytes)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(checksum.TrimEnd(), hash + "  " + Archive, StringComparison.OrdinalIgnoreCase))
            throw new T3OsException("The t3os download failed SHA-256 verification.");
        // Inspect metadata without extracting files into the host filesystem.
        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        var files = new HashSet<string>(StringComparer.Ordinal);
        long remaining = 64 * 1024 * 1024;
        while (tar.GetNextEntry() is { } entry)
        {
            // git archive puts its commit in a non-file PAX comment before the root directory.
            if (entry is PaxGlobalExtendedAttributesTarEntry metadata &&
                metadata.GlobalExtendedAttributes.Keys.All(key => key == "comment")) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory)
                || !entry.Name.StartsWith("t3os/", StringComparison.Ordinal) || entry.Name.Split('/').Contains("..")
                || entry.Length > remaining || files.Count >= 10000 || !files.Add(entry.Name))
                throw new T3OsException("The t3os archive has an unsupported layout.");
            remaining -= entry.Length;
            if (entry.Name != "t3os/VERSION") continue;
            if (entry.DataStream == null || entry.Length > 1024) throw new T3OsException("Invalid t3os release metadata.");
            using var reader = new StreamReader(entry.DataStream, Encoding.UTF8, leaveOpen: true);
            var versions = reader.ReadToEnd().Split('\n').Where(line => line.StartsWith("version=", StringComparison.Ordinal));
            if (!versions.SequenceEqual(["version=" + version]))
                throw new T3OsException("The downloaded t3os version does not match the release tag.");
        }
        if (!files.IsSupersetOf(["t3os/VERSION", "t3os/LICENSE", "t3os/bin/t3os-doctor", "t3os/stick/install-linux-user.sh",
            "t3os/stick/root/usr/local/sbin/t3os-desktop-setup", "t3os/stick/root/usr/local/bin/t3os-space",
            "t3os/stick/root/usr/local/lib/t3os/packages.sh", "t3os/stick/root/usr/local/lib/t3os/desktop_mcp.py"]))
            throw new T3OsException("This t3os release is missing required desktop or installer files.");
        return new(version, hash, bytes);
    }
}
