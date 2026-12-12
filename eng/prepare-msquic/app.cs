#!/usr/bin/env dotnet
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:include ../ToolProcess.cs
#:include MsQuic.cs
#:include ../../src/Xur.IO/HttpRetryHandler.cs

using System.IO.Compression;

if (args is not [var output])
{
    Console.Error.WriteLine("Usage: dotnet run eng/prepare-msquic/app.cs -- <manager-directory>");
    return 2;
}

const string repo = "https://packages.microsoft.com/ubuntu/26.04/prod";
const string dist = repo + "/dists/resolute";
const string signer = "AA86F75E427A19DD33346403EE4D7792F748182B";
const string index = "main/binary-amd64/Packages.gz";

using var http = new HttpClient(new Xur.IO.HttpRetryHandler(new HttpClientHandler())) { Timeout = TimeSpan.FromSeconds(60) };
string work = Directory.CreateDirectory(Path.Combine(".build", $"msquic-{Guid.NewGuid():N}")).FullName;
try
{
    string key = Path.Combine(work, "microsoft.gpg");
    string release = Path.Combine(work, "Release");
    await Download("https://packages.microsoft.com/keys/microsoft-2025.asc", key + ".asc");
    ToolProcess.Run("gpg", "--dearmor", "--output", key, key + ".asc");
    await Download($"{dist}/Release", release);
    await Download($"{dist}/Release.gpg", release + ".gpg");
    string status = ToolProcess.Run("gpgv", "--keyring", key, "--status-fd=1", release + ".gpg", release);
    if (!status.Split('\n').Any(line => line.StartsWith($"[GNUPG:] VALIDSIG {signer} ", StringComparison.Ordinal)))
        throw new InvalidDataException("Unexpected Microsoft repository signer.");

    string digest = MsQuic.IndexDigest(File.ReadAllLines(release), index);
    byte[] compressed = MsQuic.Verify(await http.GetByteArrayAsync($"{dist}/{index}"), digest);
    using var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
    using var reader = new StreamReader(gzip);
    var package = MsQuic.Latest(await reader.ReadToEndAsync());
    string archive = Path.Combine(work, "libmsquic.deb");
    byte[] deb = await http.GetByteArrayAsync($"{repo}/{package.Filename}");
    await File.WriteAllBytesAsync(archive, MsQuic.Verify(deb, package.Digest));
    ToolProcess.Run("dpkg-deb", "--extract", archive, Path.Combine(work, "root"));

    string notices = Directory.CreateDirectory(Path.Combine(output, "licenses", "msquic")).FullName;
    foreach (string name in new[] { "LICENSE", "THIRD-PARTY-NOTICES" })
        await Download($"https://raw.githubusercontent.com/microsoft/msquic/v{package.Version}/{name}", Path.Combine(notices, name));
    await File.WriteAllTextAsync(Path.Combine(notices, "package.txt"), package.Metadata + "\n");
    // Bundle entries must be regular files. Copy the library itself under the SONAME.
    string library = MsQuic.Library(Path.Combine(work, "root/usr/lib/x86_64-linux-gnu"));
    File.Copy(library, Path.Combine(output, "libmsquic.so.2"), overwrite: true);
    Console.WriteLine($"MsQuic {package.Version} verified and staged in {output}");
    return 0;
}
finally
{
    Directory.Delete(work, recursive: true);
}

async Task Download(string url, string path)
{
    byte[] bytes = await http.GetByteArrayAsync(url);
    if (bytes.Length == 0 || bytes.AsSpan().StartsWith("<"u8)) throw new InvalidDataException($"Invalid download from {url}");
    await File.WriteAllBytesAsync(path, bytes);
}
