using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xur.Domain;

// A linked target is a stable local link/workstation pair. Never persist its last
// address, credentials, pairing PIN or a client-supplied launch command.
public sealed record MoonlightSettings(string Host = "", int Port = 47989, string App = "Desktop",
    string Resolution = "1920x1080", int Fps = 60, int? BitrateKbps = null,
    string? NodeId = null, string? StationId = null)
{
    public const string RecipeId = "moonlight-client";
    [JsonIgnore] public bool Picker => NodeId == null && Host == "";
    // Specifying even the default port disambiguates multiple workstations on one IP.
    [JsonIgnore] public string Address => (Host.Contains(':') ? $"[{Host}]" : Host) + $":{Port}";

    public static void Validate(Workload workload)
    {
        if (workload.Recipe.Id != RecipeId)
        {
            if (workload.Moonlight != null) throw new InvalidOperationException("Only a Moonlight client can select a stream.");
            return;
        }
        if (workload.Recipe.Kind != "Moonlight" || workload.Moonlight is not {} settings)
            throw new InvalidOperationException("Choose a Moonlight destination.");
        if (workload.User != null)
            throw new InvalidOperationException("Moonlight manages its own local account.");
        settings.Validate();
    }

    public void Validate()
    {
        if (NodeId != null || StationId != null)
        {
            if (!Guid.TryParseExact(NodeId, "N", out _) || !ProfilePolicy.EntityIdentifier(StationId) ||
                Host != "" || Port != 47989 || App != "Desktop")
                throw new InvalidOperationException("Choose a desktop from a linked server.");
        }
        else if (Host == null || Host.Length > 253 || Host.Length > 0 &&
            !(IPAddress.TryParse(Host, out var ip) && !Host.Contains('%') && ip.ToString().Equals(Host, StringComparison.OrdinalIgnoreCase)
              || Uri.CheckHostName(Host) == UriHostNameType.Dns &&
                 Regex.IsMatch(Host, @"\A[a-zA-Z0-9][a-zA-Z0-9.-]*\z")))
            throw new InvalidOperationException("Enter a computer name or IP address without a scheme, brackets or port.");
        if (Port is < 1024 or > 65514 || string.IsNullOrWhiteSpace(App) || App.Length > 128 ||
            App != App.Trim() || App.StartsWith('-') || App.Any(char.IsControl))
            throw new InvalidOperationException("Enter a streaming port from 1024 to 65514 and a valid app name.");
        if (Resolution is not ("1280x720" or "1920x1080" or "2560x1440" or "3840x2160") ||
            Fps is < 10 or > 480 || BitrateKbps is < 500 or > 500000)
            throw new InvalidOperationException("Choose a resolution, 10–480 FPS and an optional bitrate of 500–500000 Kbps.");
    }

    public string[] StreamArguments()
    {
        Validate();
        if (Picker || NodeId != null) throw new InvalidOperationException("Resolve the Moonlight server before streaming.");
        var args = new List<string> { "stream", Address, App, "--display-mode", "fullscreen", "--resolution", Resolution,
            "--fps", Fps.ToString(CultureInfo.InvariantCulture), "--no-quit-after" };
        if (BitrateKbps is int bitrate) args.AddRange(["--bitrate", bitrate.ToString(CultureInfo.InvariantCulture)]);
        return args.ToArray();
    }
}
