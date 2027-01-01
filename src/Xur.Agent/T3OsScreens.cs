using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

// Share one demand-driven exec connection across viewers. It reads only the
// requested visible tiles and exits on idle. No pixels are cached on the host.
internal sealed class T3OsScreens
{
    static readonly Lazy<string> Script = new(() =>
    {
        using var reader = new StreamReader(typeof(T3OsScreens).Assembly.GetManifestResourceStream("Xur.T3OsScreens")!);
        return reader.ReadToEnd();
    });
    internal static string Reader => Script.Value;
    readonly SemaphoreSlim gate = new(1, 1);
    Process? worker;
    string? system;

    public async Task Close()
    {
        await gate.WaitAsync();
        try { Disconnect(); }
        finally { gate.Release(); }
    }

    void Disconnect()
    {
        if (worker == null) return;
        using var current = worker;
        worker = null;
        try { current.StandardInput.Close(); }
        catch (IOException) { }
        // An idle reader can exit while we close its input. Teardown must
        // never prevent the normal stop of the guest.
        try { if (!current.HasExited) current.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public async Task<T3OsScreen[]> Read(string slot, T3OsScreenRequest request,
        Func<CancellationToken, Task<ProcessStartInfo>> start, CancellationToken stop)
    {
        if (!request.Valid()) throw new T3OsException("Invalid preview selection.");
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(1), stop)) throw new T3OsException("Screens are busy. Retrying…");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            if (worker == null || worker.HasExited || system != slot)
            {
                Disconnect();
                var command = await start(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                command.UseShellExecute = false;
                command.RedirectStandardInput = command.RedirectStandardOutput = command.RedirectStandardError = true;
                system = slot;
                worker = Process.Start(command) ?? throw new IOException();
                // Never log guest text, window names or image data.
                _ = worker.StandardError.BaseStream.CopyToAsync(Stream.Null);
            }
            var payload = JsonSerializer.Serialize(new object?[] { request.Visible.Keys, request.Focus });
            await worker.StandardInput.WriteLineAsync(payload.AsMemory(), timeout.Token);
            return await ReadFrames(worker.StandardOutput.BaseStream, request, timeout.Token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException
            or System.ComponentModel.Win32Exception or JsonException or OperationCanceledException)
        {
            Disconnect();
            stop.ThrowIfCancellationRequested();
            throw new T3OsException("Could not read t3os screens. Check the desktop and screen manager.");
        }
        finally { gate.Release(); }
    }

    sealed record Header(int Display, string Name, int Size);

    // Treat the entire guest output as untrusted. Bound every allocation,
    // allow only current t3os display numbers and never send unsolicited pixels.
    internal static async Task<T3OsScreen[]> ReadFrames(Stream input, T3OsScreenRequest request, CancellationToken stop)
    {
        byte[] length = new byte[4];
        await input.ReadExactlyAsync(length, stop);
        int size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size is < 1 or > 65536) throw new InvalidDataException();
        var bytes = new byte[size];
        await input.ReadExactlyAsync(bytes, stop);
        var list = JsonSerializer.Deserialize<Header[]>(bytes, JsonSerializerOptions.Web);
        if (list is not { Length: >= 1 and <= 41 } || list[0]?.Display != 99) throw new InvalidDataException();
        List<T3OsScreen> screens = [];
        int previous = 0;
        foreach (var tile in list)
        {
            if (tile == null || !T3OsScreenRequest.KnownDisplay(tile.Display) || tile.Display <= previous ||
                tile.Name is not { Length: >= 1 and <= 160 } || tile.Size < 0 ||
                tile.Size > (tile.Display == request.Focus ? 2_000_000 : 600_000)) throw new InvalidDataException();
            previous = tile.Display;
            byte[]? jpeg = null;
            string? version = null;
            if (tile.Size > 0)
            {
                if (!request.Visible.TryGetValue(tile.Display, out var last)) throw new InvalidDataException();
                jpeg = new byte[tile.Size];
                await input.ReadExactlyAsync(jpeg, stop);
                if (jpeg is not [0xff, 0xd8, .., 0xff, 0xd9]) throw new InvalidDataException();
                version = Convert.ToHexStringLower(SHA256.HashData(jpeg).AsSpan(0, 12));
                if (version == last) jpeg = null;
            }
            screens.Add(new(tile.Display, tile.Display == 99 ? "Main desktop" : tile.Name, version, jpeg));
        }
        return screens.ToArray();
    }
}
