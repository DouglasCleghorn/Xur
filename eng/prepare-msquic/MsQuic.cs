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

    public static MsQuic Latest(string index)
    {
        MsQuic? latest = null;
        foreach (string record in index.ReplaceLineEndings("\n").Split("\n\n"))
        {
            if (!record.StartsWith("Package: libmsquic\n", StringComparison.Ordinal)) continue;
            var fields = record.Split('\n').Where(line => line.Length > 0 && !char.IsWhiteSpace(line[0]))
                .Select(line => line.Split(": ", 2)).Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);
            if (fields["Architecture"] == "amd64" && Version.TryParse(fields["Version"], out var version)
                && version is { Major: 2, Build: >= 0, Revision: -1 } && (latest is null || version > latest.Version))
                latest = new(version, fields["Filename"], fields["SHA256"], record);
        }
        return latest ?? throw new InvalidDataException("No stable Linux amd64 MsQuic 2.x package found.");
    }
}
