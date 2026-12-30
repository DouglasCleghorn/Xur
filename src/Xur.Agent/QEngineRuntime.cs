using Xur.Domain;

namespace Xur.Agent;

internal static class QEngineRuntime
{
    static string Repository(Recipe recipe,DataStorage storage)=>storage.ItemPath(StorageItem.References(recipe).Single());

    public static async Task EnsureCheckpoint(Recipe recipe,DataStorage storage,string state,Func<Task> download)
    {
        var hub=recipe.Hub!;
        var repository=Repository(recipe,storage);
        var directory=Path.Combine(repository,"snapshots",hub.Revision);
        DataStorage.NoLinks(directory);
        using var metadata=ModelCatalog.CachedMetadata(state,hub.Repository,hub.Revision);
        var files=metadata==null?null:QEngineCheckpoint.Files(QEngineModel.For(hub),hub.Repository,hub.Revision,metadata.RootElement);

        // A Hub snapshot directory can exist after a partial download. Avoid
        // contacting the Hub on restart when every selected file is present.
        bool Complete()
        {
            if(!Directory.Exists(directory))return false;
            if(files==null)return true;
            var blobs=Path.Combine(repository,"blobs");
            DataStorage.NoLinks(blobs);
            foreach(var folder in files.Keys.Select(Path.GetDirectoryName).Distinct())
                if(!string.IsNullOrEmpty(folder))DataStorage.NoLinks(Path.Combine(directory,folder));
            foreach(var (name,bytes) in files)
            {
                var file=new FileInfo(Path.Combine(directory,name));
                if(file.LinkTarget is {} link)
                {
                    if(Path.IsPathRooted(link))return false;
                    file=new FileInfo(Path.GetFullPath(link,file.DirectoryName!));
                    if(file.DirectoryName!=blobs||file.LinkTarget!=null)return false;
                }
                if(!file.Exists||file.Length!=bytes)return false;
            }
            return true;
        }
        if(files!=null&&Complete())return;
        await download();
        DataStorage.NoLinks(directory);
        if(!Complete())throw new InvalidOperationException("The QEngine checkpoint download is incomplete. Check model storage and retry.");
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

    public static string[] ServerArguments(Workload workload,DataStorage storage)
    {
        var recipe=workload.Recipe;
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        // Snapshot entries can be relative links into the repository's blobs.
        // Bind the repository, not just the snapshot or the whole library.
        var repository=Repository(recipe,storage);
        var snapshot="snapshots/"+hub.Revision+(model.Subdirectory==null?"":"/"+model.Subdirectory);
        var directory=Path.Combine(repository,snapshot);
        DataStorage.NoLinks(directory);
        if(!Directory.Exists(directory))throw new InvalidOperationException("The selected QEngine checkpoint was not downloaded. Check the model storage and retry.");
        var args=new List<string>{"--ipc=host","--ulimit=memlock=-1:-1","--security-opt=label=disable",
            "--volume",repository+":/app/models:ro","--env","QE_MODEL=/app/models/"+snapshot,
            "--volume","xur-cache-"+workload.Id+":/root/.cache/qengine:Z"};
        if(model.Layout=="deepseek")args.AddRange(["--env","DSV4_NC="+recipe.GpuCount]);
        return args.ToArray();
    }
}
