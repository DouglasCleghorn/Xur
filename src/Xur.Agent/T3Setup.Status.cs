using System.Diagnostics;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

public sealed partial class T3Setup
{
    readonly DisplaySnapshot<T3SetupState[]> accounts = new(TimeSpan.FromSeconds(15));

    // Never cache a login interaction, sign-in code, or URL. GitHub has a
    // separate explicit check because it contacts the public service.
    public async Task<T3SetupState[]> Statuses(T3SetupRequest request)
    {
        if (request.Providers is not { Length: > 0 and <= 3 } names ||
            names.Any(n => n is not ("codex" or "opencode" or "claude")) || names.Distinct().Count() != names.Length)
            throw new InvalidOperationException("Choose supported local harnesses.");

        Task<T3SetupState[]> pending;
        List<T3SetupState> live = [];
        await gate.WaitAsync();
        try
        {
            pending = await workloads.WithT3Code(container =>
            {
                foreach (var flow in flows.Values.Where(f => names.Contains(f.Provider) && Active(f)))
                {
                    if (flow.Container != container) { Close(flow); throw new InvalidOperationException("T3's runtime changed. Start setup again."); }
                    live.Add(flow.State);
                }
                var due = names.Except(live.Select(s => s.Provider!)).Order(StringComparer.Ordinal).ToArray();
                if (request.Refresh) accounts.Invalidate();
                // Only hold the runtime allocation through process launch.
                return Task.FromResult(due.Length == 0 ? Task.FromResult(Array.Empty<T3SetupState>()) :
                    accounts.Read(() => CheckAccounts(container, due), identity: (container, string.Join(',', due))));
            });
        }
        finally { gate.Release(); }
        return [..live, ..await pending];
    }

    static async Task<T3SetupState[]> CheckAccounts(string container, string[] providers)
    {
        using var span = RequestTrace.Source.StartActivity("Read T3 provider status");
        var command = T3CodeRuntime.Exec(container, ["python3", "-u", "-c", script], interactive: true);
        return await RunHelper(command, new { action = "statuses", providers },
            output => ParseAccounts(output, providers), default);
    }

    // Keep credentials off the command line. Discard diagnostics and bound the response
    // even when the helper is running inside a user-controlled guest.
    internal static async Task<T> RunHelper<T>(string[] command, object request, Func<string,T> parse, CancellationToken cancellation)
    {
        var info = new ProcessStartInfo(command[0]) { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in command.Skip(1)) info.ArgumentList.Add(arg);
        using var process = Xur.IO.PlatformTrace.Start(info);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stop = timeout.Token;
        try
        {
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, stop);
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, json).AsMemory(), stop);
            process.StandardInput.Close();
            var buffer = new char[65537];
            var length = await process.StandardOutput.ReadBlockAsync(buffer, stop);
            if (length == buffer.Length) throw new IOException("Setup response exceeds its limit.");
            await process.WaitForExitAsync(stop);
            await drain;
            if (process.ExitCode != 0) throw new IOException("Provider check failed.");
            return parse(new string(buffer, 0, length));
        }
        catch (Exception e) when (e is JsonException or OperationCanceledException)
        { throw new IOException("Could not read provider status.", e); }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    internal static T3SetupState[] ParseAccounts(ReadOnlySpan<char> output, string[] providers)
    {
        var states = JsonSerializer.Deserialize<T3SetupState[]>(output, json);
        if (states == null || states.Length != providers.Length ||
            !states.Select(s => s?.Provider).SequenceEqual(providers) ||
            states.Any(s => s.State is not ("Missing" or "Installed" or "Signed in" or "Signed out" or "Other credentials" or "Unknown" or "Failed")))
            throw new IOException("Unexpected provider status.");
        return states.Select(s => new T3SetupState(s.State, s.Message, Provider: s.Provider, ProviderInstanceId: s.ProviderInstanceId)).ToArray();
    }
}
