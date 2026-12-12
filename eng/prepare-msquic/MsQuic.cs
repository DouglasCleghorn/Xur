using System.Security.Cryptography;

internal sealed record MsQuic(Version Version, string Filename, string Digest, string Metadata)
{
    public static byte[] Verify(byte[] bytes, string digest)
    {
        if (bytes.Length == 0 || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Missing or incorrect Microsoft repository SHA-256 digest.");
        return bytes;
    }

    public static string IndexDigest(IEnumerable<string> release, string index) =>
        release.SkipWhile(line => line != "SHA256:").Skip(1)
            .TakeWhile(line => line.StartsWith(' '))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Single(fields => fields.Length == 3 && fields[2] == index)[0];

    public static string Library(string directory)
    {
        var soname = new FileInfo(Path.Combine(directory, "libmsquic.so.2"));
        var target = soname.ResolveLinkTarget(returnFinalTarget: true) ?? soname;
        if (!target.Exists || target is not FileInfo file || file.DirectoryName != soname.DirectoryName)
            throw new InvalidDataException("The MsQuic library must be inside the package library directory.");
        return target.FullName;
    }

    public static MsQuic Latest(string index)
    {
        MsQuic? latest = null;
        int latestRevision = 0;
        foreach (string record in index.ReplaceLineEndings("\n").Split("\n\n"))
        {
            if (!record.StartsWith("Package: libmsquic\n", StringComparison.Ordinal)) continue;
            var fields = record.Split('\n').Where(line => line.Length > 0 && !char.IsWhiteSpace(line[0]))
                .Select(line => line.Split(": ", 2)).Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);
            if (fields.GetValueOrDefault("Architecture") != "amd64" ||
                !fields.TryGetValue("Version", out string? packageVersion) ||
                !fields.TryGetValue("Filename", out string? path) || !fields.TryGetValue("SHA256", out string? digest)) continue;
            // A numeric Debian packaging revision is separate from the upstream release tag.
            string[] parts = packageVersion.Split('-', 2);
            int revision = 0;
            if (parts.Length == 2 && (!parts[1].All(char.IsAsciiDigit) || !int.TryParse(parts[1], out revision))) continue;
            if (Version.TryParse(parts[0], out var version) && version is { Major: 2, Build: >= 0, Revision: -1 } &&
                (latest is null || version > latest.Version || version == latest.Version && revision > latestRevision))
            {
                latest = new(version, path, digest, record);
                latestRevision = revision;
            }
        }
        return latest ?? throw new InvalidDataException("No stable Linux amd64 MsQuic 2.x package found.");
    }
}
