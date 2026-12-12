#!/usr/bin/env dotnet
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:include ../ToolProcess.cs

// Verify the committed restore graph by default. Only the refresh job rewrites it.
if (args is not ([] or ["--refresh"]))
{
    Console.Error.WriteLine("Usage: dotnet run eng/nuget-locks/app.cs -- [--refresh]");
    return 2;
}
bool refresh = args.Length == 1;
if (!File.Exists("Directory.Build.props"))
    throw new DirectoryNotFoundException("Run this tool from the repository root.");

// Also work in a source archive without Git. Skip generated trees and directory links.
var targets = new SortedSet<string>(StringComparer.Ordinal) { "tools/Xur.Robotics/print_markers.cs" };
var locks = new HashSet<string>(StringComparer.Ordinal);
foreach (string directory in new[] { "src", "tools", "containers", "tests", "eng" })
    Collect(directory);
// T3 resolves the MCP dependencies separately at installation time.
targets.Remove("tools/Xur.Mcp/Xur.Mcp.csproj");
foreach (string target in targets)
{
    string path = Path.Combine(Path.GetDirectoryName(target)!, "packages.lock.json");
    if (!locks.Remove(path) && !refresh)
        throw new FileNotFoundException($"Missing lock for {target}. Run dotnet run eng/nuget-locks/app.cs -- --refresh");
}
if (locks.Count > 0)
    throw new InvalidDataException($"No restore target for {string.Join(", ", locks)}");

if (refresh)
    foreach (string target in targets)
        Console.Write(ToolProcess.Run(ToolProcess.Dotnet, "restore", target, "--force-evaluate", "-p:RestoreLockedMode=false", "-v:q"));

// A parent restore can also update shared references. Recheck the complete final graph.
foreach (string target in targets)
    Console.Write(ToolProcess.Run(ToolProcess.Dotnet, "restore", target, "--locked-mode", "--force", "-v:q"));
Console.WriteLine($"Verified {targets.Count} NuGet lockfiles.");
return 0;

void Collect(string directory)
{
    foreach (var file in new DirectoryInfo(directory).EnumerateFileSystemInfos())
    {
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
        string path = Path.Combine(directory, file.Name);
        if (file is DirectoryInfo)
        {
            if (file.Name is not (".build" or "bin" or "obj" or "node_modules" or "dist" or "artifacts" or "TestResults" or ".venv" or "venv"))
                Collect(path);
        }
        else if (file.Extension == ".csproj") targets.Add(path);
        else if (file.Name == "packages.lock.json") locks.Add(path);
    }
}
