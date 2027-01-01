#!/usr/bin/env dotnet
#:include ../../src/Xur.Agent/MoonlightRelease.cs
#:property RestorePackagesWithLockFile=false
using Xur.Agent;

// Releases contain a native server and a webpack bundle with hashed chunks.
// Stage only the viewer for LibMan's filesystem provider.
var target = Path.GetFullPath(args.Single());
if (File.Exists(Path.Combine(target, "SOURCE.txt"))) return;
using var client = new HttpClient { MaxResponseContentBufferSize = 80 << 20 };
client.DefaultRequestHeaders.UserAgent.ParseAdd("Xur");
var release = await MoonlightRelease.Latest(client, default);
var staging = target + "." + Guid.NewGuid().ToString("N");
try
{
    await release.Extract(client, staging, viewer: true, default);
    var license = await client.GetStringAsync(release.License);
    if (!license.Contains("GNU GENERAL PUBLIC LICENSE")) throw new InvalidDataException("Review the Moonlight Web license.");
    await File.WriteAllTextAsync(Path.Combine(staging, "LICENSE.txt"), license);
    await File.WriteAllTextAsync(Path.Combine(staging, "SOURCE.txt"), $"Moonlight Web {release.Tag}\n{release.Source}\nSHA-256 {release.Digest}\n");
    try { Directory.Move(staging, target); }
    catch (IOException) when (File.Exists(Path.Combine(target, "SOURCE.txt"))) { }
}
finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
