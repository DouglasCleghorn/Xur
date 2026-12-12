#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk.Web
#:property RunWorkingDirectory=$(MSBuildStartupDirectory)
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:include ../../../eng/ToolProcess.cs
#:include ../../../eng/prepare-msquic/MsQuic.cs

using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

string work = Directory.CreateDirectory(Path.Combine(".build", $"dependencies-{Guid.NewGuid():N}")).FullName;
try
{
    CheckMsQuic();
    await CheckBootstrap();
    await CheckNuGet();
    Console.WriteLine("SDK verification, MsQuic selection, locked restores and transitive advisory checks passed.");
}
finally
{
    Directory.Delete(work, recursive: true);
}

void CheckMsQuic()
{
    var versions = new[] { ("amd64", "2.9.0"), ("amd64", "2.10.0"), ("arm64", "2.12.0"), ("amd64", "2.11.0-rc1"), ("amd64", "3.0.0") };
    string index = string.Join("\n\n", versions.Select(pair =>
        $"Package: libmsquic\nArchitecture: {pair.Item1}\nVersion: {pair.Item2}\nFilename: fixture.deb\nSHA256: fixture"));
    if (MsQuic.Latest(index).Version != new Version(2, 10, 0))
        throw new Exception("Expected the latest stable amd64 MsQuic 2.x release.");
    var revised = MsQuic.Latest(index + "\n\nPackage: libmsquic\nArchitecture: amd64\nVersion: 2.10.0-2\nFilename: revision.deb\nSHA256: fixture");
    if (revised.Filename != "revision.deb" || revised.Version != new Version(2, 10, 0))
        throw new Exception("MsQuic packaging revision changed the upstream release tag.");
    var library = Directory.CreateDirectory(Path.Combine(work, "lib")).FullName;
    string soname = Path.Combine(library, "libmsquic.so.2");
    string target = Path.Combine(library, "libmsquic.so.2.10.0");
    File.WriteAllText(target, "library");
    File.CreateSymbolicLink(soname, Path.GetFileName(target));
    if (MsQuic.Library(library) != target) throw new Exception("MsQuic SONAME not resolved");
    File.Delete(soname);
    File.CreateSymbolicLink(soname, Environment.ProcessPath!);
    try { MsQuic.Library(library); throw new Exception("Accepted a library outside the package"); }
    catch (InvalidDataException) { }

    byte[] bytes = "package"u8.ToArray();
    string expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
    string digest = MsQuic.IndexDigest(["SHA256:", $" {expected} 7 Packages.gz", "SHA512:", " invalid 7 Packages.gz"], "Packages.gz");
    MsQuic.Verify(bytes, digest);
    foreach (string invalid in new[] { "", "malformed", new string('0', 64) })
    {
        try { MsQuic.Verify(bytes, invalid); }
        catch (InvalidDataException) { continue; }
        throw new Exception("Accepted an unverified MsQuic package.");
    }
}

async Task CheckBootstrap()
{
    if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The SDK installer targets Linux.");
    // Stand in for curl so the actual bootstrap verifies isolated metadata and archive bytes.
    string curl = Path.Combine(work, "curl");
    File.WriteAllText(curl, """
        #!/bin/bash
        set -eu
        while [[ "$1" != --output ]]; do shift; done
        if [[ "$3" == */releases.json ]]; then
          printf '%s' "$FIXTURE_METADATA" > "$2"
        else
          printf 'corrupt archive' > "$2"
        fi
        """);
    File.SetUnixFileMode(curl, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    var command = new ProcessStartInfo("bash") { ArgumentList = { "eng/dotnet-sdk.sh" } };
    command.Environment.Remove("XUR_DOTNET");
    command.Environment["XUR_BUILD_ROOT"] = work;
    command.Environment["PATH"] = work + Path.PathSeparator + command.Environment["PATH"];
    string version = JsonNode.Parse(File.ReadAllText("global.json"))!["sdk"]!["version"]!.GetValue<string>();
    var sdk = new { version, files = new[] { new { rid = "linux-x64", url = "https://fixture.invalid/sdk.tar.gz", hash = new string('0', 128) } } };
    var metadata = new JsonObject { ["releases"] = JsonValue.Create(new[] { new { sdks = new[] { sdk } } }) };
    foreach (var (candidate, error) in new[] { (version + "-preview.1", "Invalid stable"), (version, "SHA-512 mismatch") })
    {
        metadata["latest-sdk"] = candidate;
        command.Environment["FIXTURE_METADATA"] = metadata.ToJsonString();
        await Expect(command, error);
        if (Directory.Exists(Path.Combine(work, "sdks", candidate))) throw new Exception("Installed an invalid SDK.");
    }
}

async Task CheckNuGet()
{
    foreach (string file in new[] { "Xur.IO.csproj", "packages.lock.json" })
        File.Copy(Path.Combine("src/Xur.IO", file), Path.Combine(work, file));
    string path = Path.Combine(work, "packages.lock.json");
    byte[] original = File.ReadAllBytes(path);
    var graph = JsonNode.Parse(original)!;
    var packages = graph["dependencies"]!.AsObject().First().Value!.AsObject();
    string transitive = packages.First(p => (string?)p.Value!["type"] == "Transitive").Key;

    // Serve synthetic advisories to the real NuGet client on loopback only.
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var server = builder.Build();
    string url = "";
    var advisories = new JsonObject();
    server.MapGet("/index.json", () => Results.Json(new JsonObject {
        ["version"] = "3.0.0", ["resources"] = new JsonArray(new JsonObject {
            ["@id"] = url + "/index", ["@type"] = "VulnerabilityInfo/6.7.0" }) }));
    server.MapGet("/index", () => Results.Json(new JsonArray(new JsonObject {
        ["@name"] = "fixture", ["@id"] = url + "/data", ["@updated"] = "2026-01-01T00:00:00Z" })));
    server.MapGet("/data", () => Results.Json(advisories));
    await server.StartAsync();
    url = server.Urls.Single();
    File.WriteAllText(Path.Combine(work, "NuGet.Config"), $"""
        <configuration><auditSources><clear/>
          <add key="fixture" value="{url}/index.json" allowInsecureConnections="true" />
        </auditSources></configuration>
        """);

    async Task Restore(string? error = null, bool refresh = false)
    {
        var command = new ProcessStartInfo(ToolProcess.Dotnet) {
            WorkingDirectory = work, ArgumentList = { "restore", "--force", "--disable-build-servers" }
        };
        command.Environment["GITHUB_ACTIONS"] = "true";
        command.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Combine(work, Guid.NewGuid().ToString("N"));
        if (refresh)
        {
            command.ArgumentList.Add("--force-evaluate");
            command.ArgumentList.Add("-p:RestoreLockedMode=false");
        }
        await Expect(command, error);
    }

    await Restore();
    packages.Remove(packages.First(p => (string?)p.Value!["type"] == "Direct").Key);
    File.WriteAllText(path, graph.ToJsonString());
    await Restore("error NU1004");
    await Restore(refresh: true);
    if (!File.ReadAllBytes(path).SequenceEqual(original)) throw new Exception("Refresh did not recover the original lock.");
    foreach (var (severity, error) in new[] { (1, (string?)null), (2, "error NU1903"), (3, "error NU1904") })
    {
        advisories[transitive.ToLowerInvariant()] = new JsonArray(new JsonObject {
            ["severity"] = severity, ["url"] = "https://example.invalid/advisory", ["versions"] = "[0.0.0,)" });
        await Restore(error);
    }
    if (!File.ReadAllBytes(path).SequenceEqual(original)) throw new Exception("Auditing changed a locked dependency.");
}

static async Task Expect(ProcessStartInfo command, string? error)
{
    command.RedirectStandardOutput = command.RedirectStandardError = true;
    using var process = Process.Start(command)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
    catch (TimeoutException) { process.Kill(entireProcessTree: true); throw; }
    string output = await stdout + await stderr;
    if (error is null ? process.ExitCode != 0 : process.ExitCode == 0 || !output.Contains(error))
        throw new Exception($"Expected {error ?? "success"} from {command.FileName}, got {process.ExitCode}.\n{output}");
}
