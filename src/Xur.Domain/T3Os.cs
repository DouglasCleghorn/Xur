namespace Xur.Domain;

public sealed record T3OsStatus(string? Installed, string? Latest, DateTimeOffset? Checked,
    bool Enabled, bool Running, string? Operation, string? Error, string[] Missing)
{
    public const int Port = 3774;
    public const int SshPort = 2223;
    public T3OsOpenCode? OpenCode { get; init; }
    public bool UpdateAvailable => Installed != null && Latest != null && Version.Parse(Latest) > Version.Parse(Installed);
}

public sealed record T3OsOpenCode(T3SetupState Status, T3OpenCodeModel[] Models);

// Each entry requests a visible display and names the last frame already
// painted there. The guest always supplies the complete screen list.
public sealed record T3OsScreenRequest(Dictionary<int, string?> Visible, int? Focus)
{
    public const int MaxVisible = 12;
    public static bool KnownDisplay(int number) => number == 99 || number is >= 101 and <= 140;
    public bool Valid() => Visible is { Count: <= MaxVisible }
        && Visible.All(item => KnownDisplay(item.Key) && (item.Value == null ||
            item.Value.Length == 24 && item.Value.All(char.IsAsciiHexDigit)))
        && (Focus == null || Visible.ContainsKey(Focus.Value));
}

public sealed record T3OsScreen(int Display, string Name, string? Version, byte[]? Image);
