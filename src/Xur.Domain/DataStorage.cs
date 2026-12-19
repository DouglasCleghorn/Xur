namespace Xur.Domain;

public record StorageLocation(string? Uuid,string Path,string? ConnectionId=null,bool? IsDirectory=null);
public record DataStorageConfig(string Installation,string? DefaultUuid,Dictionary<string,string> Overrides,Dictionary<string,StorageLocation> Locations)
{
    // Keys are relative to a logical workload mount. Profiles never store host paths.
    public Dictionary<string,StorageLocation> Items {get;init;}=new();
}
public record DataStorageRequest(string Group,string Destination,string[]? Items=null,bool RemoveSource=false);
public record StorageItem(string Id,string Name,string Kind,string Drive,string[] Keys,string[] Paths,long Bytes,int Files,string[]? Folders=null)
{
    public const string HubPrefix="models/huggingface/hub/";
    public const string WorkspacePrefix="workspace/";
    public string BrowsePath(string path)=>Folders?.Contains(path)==true?path:Path.GetDirectoryName(path)!;
    public static IEnumerable<string> References(Recipe recipe)
    {
        if(UnslothWorkload.Is(recipe))yield return WorkspacePrefix;
        if(recipe.Hub!=null)yield return HubPrefix+"models--"+recipe.Hub.Repository.Replace("/","--");
        if(recipe.Model is {} model)yield return "models/"+model.Sha256+".gguf";
        if(recipe.Files is {} files)
        {
            yield return "model-sets/"+Canonical.Hash(files);
            foreach(var file in files)yield return "models/"+file.Asset.Sha256+".gguf";
        }
    }
}
public record StorageInventory(StorageItem[] Items,string[] Warnings,bool CanMove=true);
public record DriveProtection(string Path,string CurrentMode,string ProtectedMode,string Digest);
public record ProtectDriveRequest(string Destination,string Digest);
public record StorageEstimate(long Bytes,long Available,long Required,DriveProtection? Protection=null);
// Only the identities and run intent needed for a move leave the agent.
public record StorageService(string Id,string Name,long Revision,bool Failed);
public record StorageReview(DataStorageRequest Request,string? Profile,string Digest,StorageEstimate? Estimate,StorageService[] Services,string[] Workloads);
public record StorageApproval(DataStorageRequest Request,string Digest,bool StopAndRestart=false,bool ProtectDrive=false);
public record StorageExecution(DataStorageRequest Request,StorageService[] Services);
public record StorageTransfer(string Id,string Stage,string Message,bool Busy,string? JobId=null);
public record FileMoveStatus(string Id,string Name,string Destination,bool Busy,string Stage,int Completed=0,int Total=0,string? Error=null,string? ReconnectId=null,double? Progress=null,bool Verify=true)
{
    public string Kind=>"file-move";
}
public record DataStorageJob(string Id,string Stage,string Message,DateTimeOffset Updated,string[] RetainedPaths,bool ItemMove=false,string? CopyPath=null,string? RestartError=null);
public record DataStorageGroup(string Id,string Name,string Selection,string[] Paths,long? Available,string? Error,string? CurrentDrive=null);
public record DataStorageStatus(string DefaultSelection,StorageMount[] Drives,DataStorageGroup[] Groups,bool Busy,DataStorageJob? Job,SmbConnectionStatus[]? NetworkShares=null,long? SystemAvailable=null,bool PersistedBusy=false,StorageShare[]? ShareUsage=null,StorageService[]? Services=null);
public record StorageMoveState(bool Busy,DataStorageJob? Job);
