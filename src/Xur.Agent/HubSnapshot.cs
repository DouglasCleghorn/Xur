using System.Text.RegularExpressions;
using Xur.Domain;

namespace Xur.Agent;

// For engines that serve a local, read-only snapshot. Only the short-lived
// Hub CLI container gets a writable library and the optional credential.
internal static class HubSnapshot
{
    public static string Repository(Recipe recipe,DataStorage storage)=>storage.ItemPath(StorageItem.References(recipe).Single());

    public static string[] DownloadArguments(Recipe recipe,string image,DataStorage storage,HuggingFaceCredentials credentials,
        string[] include,string[] exclude)
    {
        var hub=recipe.Hub!;
        return ["run","--rm","--pull=never","--image-volume=ignore","--cap-drop=ALL","--security-opt=no-new-privileges",
            "--env","NVIDIA_VISIBLE_DEVICES=void","--env","HF_HUB_DISABLE_PROGRESS_BARS=1",
            ..SharedModelCache.Arguments(storage),..storage.ItemArguments(recipe,"/root/.cache/huggingface"),
            ..credentials.ContainerArguments(),"--entrypoint","hf",image,"download",hub.Repository,"--revision",hub.Revision,
            ..include.SelectMany(pattern=>new[]{"--include",pattern}),
            ..exclude.SelectMany(pattern=>new[]{"--exclude",pattern})];
    }

    // A repository blob can itself be a link into the cache-wide Xet store.
    // Accept only those two relative hops, even with separate library drives.
    static FileInfo? ResolveFile(FileInfo file,string blobs,string sharedRoot,HashSet<string> volumes)
    {
        if(file.LinkTarget is not {} link)return file;
        if(Path.IsPathRooted(link))return null;
        var blob=Path.GetFullPath(link,file.DirectoryName!);
        if(Path.GetDirectoryName(blob)!=blobs||link!=Path.GetRelativePath(file.DirectoryName!,blob))return null;
        var local=new FileInfo(blob);
        if(local.LinkTarget is not {} shared)return local;

        var hash=Path.GetFileName(shared);
        if(!Regex.IsMatch(hash,@"\A[0-9a-f]{64}\z"))return null;
        var relative=hash[..2]+"/"+hash;
        if(shared!="../../blobs/"+relative)return null;
        var target=new FileInfo(Path.Combine(sharedRoot,relative));
        DataStorage.NoLinks(target.DirectoryName!);
        if(target.LinkTarget!=null)return null;
        volumes.Add(target.FullName+":/app/blobs/"+relative+":ro");
        return target;
    }

    public static async Task<string[]> Ensure(Recipe recipe,DataStorage storage,IReadOnlyDictionary<string,long>? files,
        Func<Task> download,Func<string,IEnumerable<string>>? discover=null,Action<string,FileInfo>? validateFile=null)
    {
        var repository=Repository(recipe,storage);
        var directory=Path.Combine(repository,"snapshots",recipe.Hub!.Revision);
        DataStorage.NoLinks(directory);
        var sharedRoot=Path.Combine(storage.HuggingFacePath,"hub","blobs");
        var volumes=new HashSet<string>(StringComparer.Ordinal);

        // A Hub snapshot directory can exist after a partial download. Avoid
        // contacting the Hub on restart when every selected file is present.
        bool Complete()
        {
            volumes.Clear();
            if(!Directory.Exists(directory))return false;
            var blobs=Path.Combine(repository,"blobs");
            DataStorage.NoLinks(blobs);
            var folders=new HashSet<string>(StringComparer.Ordinal);
            bool found=false;
            foreach(var name in files?.Keys??discover?.Invoke(directory)??[])
            {
                var entry=new FileInfo(Path.Combine(directory,name));
                if(folders.Add(entry.DirectoryName!))DataStorage.NoLinks(entry.DirectoryName!);
                var file=ResolveFile(entry,blobs,sharedRoot,volumes);
                if(file==null||!file.Exists||files!=null&&file.Length!=files[name])return false;
                validateFile?.Invoke(name,file);
                found=true;
            }
            return found;
        }
        if(files==null||!Complete())
        {
            await download();
            DataStorage.NoLinks(directory);
            if(!Complete())throw new InvalidOperationException("The "+recipe.Engine+" checkpoint download is incomplete. Check model storage and retry.");
        }
        return volumes.ToArray();
    }
}
