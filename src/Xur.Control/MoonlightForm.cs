using Xur.Domain;

namespace Xur.Control;

public static class MoonlightForm
{
    public static MoonlightSettings? Read(IFormCollection form, int index, string? recipe)
    {
        if (recipe != MoonlightSettings.RecipeId) return null;
        string Field(string key) => form[$"moonlight-{key}-{index}"].ToString().Trim();
        int Number(string key) => int.TryParse(Field(key), out var number) ? number :
            throw new InvalidOperationException("Enter whole numbers for Moonlight stream settings.");
        var target = Field("target");
        if (target == "picker") return new();
        var settings = new MoonlightSettings(Resolution:Field("resolution"), Fps:Number("fps"),
            BitrateKbps:Field("bitrate") == "" ? null : Number("bitrate"));
        if (target == "external" && Field("host") != "")
            return settings with { Host = Field("host"), App = Field("app"), Port = Number("port") };
        if (target.Split('/') is [var node, var station]) return settings with { NodeId = node, StationId = station };
        throw new InvalidOperationException("Choose a cluster desktop or enter an external server.");
    }
}
