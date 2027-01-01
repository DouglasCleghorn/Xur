using Xur.Domain;

namespace Xur.Agent;

internal static class QEngineRuntime
{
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

    public static Task<string[]> EnsureCheckpoint(Recipe recipe,DataStorage storage,string state,Func<Task> download)
    {
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        using var metadata=ModelCatalog.CachedMetadata(state,hub.Repository,hub.Revision);
        var files=metadata==null?null:QEngineCheckpoint.Files(model,hub.Repository,hub.Revision,metadata.RootElement);
        return HubSnapshot.Ensure(recipe,storage,files,download,directory=>LocalFiles(directory,model));
    }

    public static string[] DownloadArguments(Recipe recipe,string image,DataStorage storage,HuggingFaceCredentials credentials)
    {
        var model=QEngineModel.For(recipe.Hub!);
        return HubSnapshot.DownloadArguments(recipe,image,storage,credentials,model.Include,model.Exclude);
    }

    public static string[] ServerArguments(Workload workload,DataStorage storage,params string[] sharedVolumes)
    {
        var recipe=workload.Recipe;
        var hub=recipe.Hub!;
        var model=QEngineModel.For(hub);
        // Preserve the relative layout of both Hub link hops. Only the selected
        // shared files need to appear alongside the read-only repository.
        var repository=HubSnapshot.Repository(recipe,storage);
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
