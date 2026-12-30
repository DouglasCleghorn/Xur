using System.Text.RegularExpressions;
using Xur.Domain;

namespace Xur.Agent;

internal static class QEngineRuntime
{
    static string Repository(Recipe recipe,DataStorage storage)=>storage.ItemPath(StorageItem.References(recipe).Single());

    // If the Hub metadata was evicted, the downloader still knows the pinned
    // revision. Discover its selected files without following directory links.
    static IEnumerable<string> LocalFiles(string directory,QEngineModel model)
    {
        var folders=new Stack<DirectoryInfo>();
        folders.Push(new(directory));
        while(folders.TryPop(out var folder))
        {
            foreach(var item in folder.EnumerateFileSystemInfos())
            {
                if(item is DirectoryInfo child)
                {
                    if(child.LinkTarget!=null)throw new InvalidOperationException("Invalid QEngine snapshot directory link.");
                    folders.Push(child);
                    continue;
                }
                var name=Path.GetRelativePath(directory,item.FullName);
                if(QEngineCheckpoint.Selected(model,name))yield return name;
            }
        }
    }

    // Hugging Face can deduplicate a repository blob in the cache-wide Xet
    // store. Resolve exactly those two relative hops, including when the
    // repository and the Hub cache live on separately mounted drives.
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

    public static async Task<string[]> EnsureCheckpoint(Recipe recipe,DataStorage storage,string state,Func<Task> download)
    {
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        var repository=Repository(recipe,storage);
        var directory=Path.Combine(repository,"snapshots",hub.Revision);
        DataStorage.NoLinks(directory);
        using var metadata=ModelCatalog.CachedMetadata(state,hub.Repository,hub.Revision);
        var files=metadata==null?null:QEngineCheckpoint.Files(model,hub.Repository,hub.Revision,metadata.RootElement);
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
            foreach(var name in files?.Keys??LocalFiles(directory,model))
            {
                var entry=new FileInfo(Path.Combine(directory,name));
                if(folders.Add(entry.DirectoryName!))DataStorage.NoLinks(entry.DirectoryName!);
                var file=ResolveFile(entry,blobs,sharedRoot,volumes);
                if(file==null||!file.Exists||files!=null&&file.Length!=files[name])return false;
                found=true;
            }
            return found;
        }
        if(files==null||!Complete())
        {
            await download();
            DataStorage.NoLinks(directory);
            if(!Complete())throw new InvalidOperationException("The QEngine checkpoint download is incomplete. Check model storage and retry.");
        }
        return volumes.ToArray();
    }

    // Use the hf CLI in the selected image. Only this short-lived download
    // container gets write access to the Hub cache and the optional token.
    public static string[] DownloadArguments(Recipe recipe,string image,DataStorage storage,HuggingFaceCredentials credentials)
    {
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        return ["run","--rm","--pull=never","--image-volume=ignore","--cap-drop=ALL","--security-opt=no-new-privileges",
            "--env","NVIDIA_VISIBLE_DEVICES=void","--env","HF_HUB_DISABLE_PROGRESS_BARS=1",
            ..SharedModelCache.Arguments(storage),..storage.ItemArguments(recipe,"/root/.cache/huggingface"),
            ..credentials.ContainerArguments(),"--entrypoint","hf",image,"download",hub.Repository,"--revision",hub.Revision,
            ..model.Include.SelectMany(pattern=>new[]{"--include",pattern}),
            ..model.Exclude.SelectMany(pattern=>new[]{"--exclude",pattern})];
    }

    public static string[] ServerArguments(Workload workload,DataStorage storage,params string[] sharedVolumes)
    {
        var recipe=workload.Recipe;
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        // Preserve the relative layout of both Hub link hops. Only the selected
        // shared files need to appear alongside the read-only repository.
        var repository=Repository(recipe,storage);
        var snapshot="snapshots/"+hub.Revision+(model.Subdirectory==null?"":"/"+model.Subdirectory);
        var directory=Path.Combine(repository,snapshot);
        DataStorage.NoLinks(directory);
        if(!Directory.Exists(directory))throw new InvalidOperationException("The selected QEngine checkpoint was not downloaded. Check the model storage and retry.");
        var args=new List<string>{"--ipc=host","--ulimit=memlock=-1:-1","--security-opt=label=disable",
            "--volume",repository+":/app/models:ro","--env","QE_MODEL=/app/models/"+snapshot,
            "--volume","xur-cache-"+workload.Id+":/root/.cache/qengine:Z"};
        foreach(var volume in sharedVolumes)args.AddRange(["--volume",volume]);
        if(model.Layout=="deepseek")args.AddRange(["--env","DSV4_NC="+recipe.GpuCount]);
        return args.ToArray();
    }
}
