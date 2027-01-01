namespace Xur.Domain;

public sealed record T3OsStatus(string? Installed, string? Latest, DateTimeOffset? Checked,
    bool Enabled, bool Running, string? Operation, string? Error, string[] Missing)
{
    public const int Port = 3774;
    public const int SshPort = 2223;
    public bool UpdateAvailable => Installed != null && Latest != null && Version.Parse(Latest) > Version.Parse(Installed);
}
