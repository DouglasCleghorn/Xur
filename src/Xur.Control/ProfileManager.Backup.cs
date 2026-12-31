using Xur.Domain;
namespace Xur.Control;

public sealed partial class ProfileManager
{
    public async Task<ConfigurationSnapshot> BackupConfiguration(string destination)
    {
        await gate.WaitAsync();
        try
        {
            if(UpdateBusy)throw new InvalidOperationException("Wait for the profile or storage change to finish before taking a backup.");
            store.Backup(destination);
            return new(store.List<Profile>("profile"),store.List<StationDefinition>("station"),store.List<SeatDefinition>("seat"));
        }
        finally { gate.Release(); }
    }
}
public record ConfigurationSnapshot(Profile[] Profiles,StationDefinition[] Workstations,SeatDefinition[]? Seats=null);
