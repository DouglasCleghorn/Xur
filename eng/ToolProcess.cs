using System.Diagnostics;

// Shared by file-based build apps. Pass arguments directly, including paths with spaces.
internal static class ToolProcess
{
    public static string Dotnet => Environment.GetEnvironmentVariable("XUR_DOTNET")
        ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

    public static string Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{executable} {string.Join(' ', arguments)} exited with {process.ExitCode}.\n{output}");
        return output;
    }
}
