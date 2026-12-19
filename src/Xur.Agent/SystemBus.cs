using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xur.Domain;

namespace Xur.Agent;

// The shared connection reconnects on demand. Only fixed method and interface
// names go in traces. Paths, arguments and replies can identify users or hosts.
internal static class SystemBus
{
    internal const string Properties = "org.freedesktop.DBus.Properties";
    internal static bool Unavailable(Exception error) => error is DBusExceptionBase or IOException or
        TimeoutException or InvalidOperationException or KeyNotFoundException or NotSupportedException;

    public static Task<T> Call<T>(string destination, string path, string contract, string method,
        MessageValueReader<T> read, params string[] strings) =>
        Send(destination, path, contract, method, read, strings, null);

    public static Task<T> ListUnits<T>(string destination, string path, string contract, string pattern,
        MessageValueReader<T> read) => Send(destination, path, contract, "ListUnitsByPatterns", read, [], pattern);

    static async Task<T> Send<T>(string destination, string path, string contract, string method,
        MessageValueReader<T> read, string[] strings, string? pattern)
    {
        var operation = contract == Properties ? strings[0] + "." + (strings.Length == 2 ? strings[1] : method) : contract + "." + method;
        using var span = RequestTrace.Source.StartActivity("D-Bus " + operation);
        try
        {
            var bus = DBusConnection.System;
            MessageBuffer message;
            using (var writer = bus.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(destination, path, contract, method, pattern == null ? new string('s', strings.Length) : "asas");
                if (pattern == null)
                    foreach (var value in strings) writer.WriteString(value);
                else
                {
                    writer.WriteArray(Array.Empty<string>());
                    writer.WriteArray(new[] { pattern });
                }
                message = writer.CreateMessage();
            }
            return await bus.CallMethodAsync(message, read).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch { span?.SetStatus(ActivityStatusCode.Error); throw; }
    }

    public static Task<VariantValue> Get(string bus, string path, string contract, string property) =>
        Call(bus, path, Properties, "Get", static (m, _) => m.GetBodyReader().ReadVariantValue(), contract, property);

    public static Task<Dictionary<string, VariantValue>> GetAll(string bus, string path, string contract) =>
        Call(bus, path, Properties, "GetAll", static (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue(), contract);
}
