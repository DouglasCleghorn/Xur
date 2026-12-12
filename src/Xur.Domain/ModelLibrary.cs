namespace Xur.Domain;
public record ModelFolder(string Name,string Path,string Format,long Bytes,int Files,string Source,string? DeletePath=null,string? DeleteUnavailableReason=null,string? AvatarPublisher=null,bool External=false)
{
    public static bool ValidPublisher(string? value)=>value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,95}\z");
}
public record ModelDeleteRequest(string Path,string DeletePath,bool Confirm=false,string? ReviewDigest=null);
public record ModelStorageEntry(string Path,string Kind,long Bytes,string? Destination=null);
public record ModelDeleteReview(string Path,string DeletePath,ModelStorageEntry[] Entries,string Digest);
public record ModelImportRequest(string Path,string? Destination=null,string? ReviewDigest=null,bool Confirm=false);
public record ModelImportReview(string Path,string Source,string Destination,ModelStorageEntry[] Entries,string Digest);
public record ModelImportStatus(string Message,bool Busy,bool Error=false);
public record ModelScanStatus(DateTimeOffset? CapturedAt,bool Scanning,ModelFolder[] Models,string[] Searched,string[] Warnings,bool AvatarsPending=false,ModelImportStatus? Import=null);
public record NetworkPoint(DateTimeOffset At,double? ReceiveBytesPerSecond,double? SendBytesPerSecond,long ReceivedBytes,long SentBytes);
public record NetworkAdapterUsage(string Name,string State,NetworkPoint Reading,NetworkPoint[] History);
public record NetworkUsageSnapshot(DateTimeOffset CapturedAt,NetworkAdapterUsage[] Adapters,string? Error=null);
