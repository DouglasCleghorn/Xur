using Xur.Domain;

namespace Xur.Agent;

internal static class ModelStorageEndpoints
{
    internal static void MapModelStorage(this WebApplication app,ModelLibrary modelLibrary,WorkloadRuntime workloads,bool installer,Action invalidate)
    {
        app.MapPost("/models/import/preview",async Task<IResult>(ModelImportRequest request,CancellationToken token)=>{
            if(installer)return Results.Conflict();
            try{return Results.Json(await modelLibrary.ReviewImport(request.Path,workloads.SavedWorkloads(),token));}
            catch(InvalidOperationException error){return Results.Conflict(new{error=error.Message});}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {return Results.Conflict(new{error="Could not inspect the source or model library. Check storage permissions and scan storage again."});}
        });
        app.MapPost("/models/import",async Task<IResult>(ModelImportRequest request)=>{
            if(installer)return Results.Conflict();
            try
            {
                await workloads.ImportModel(modelLibrary,request,invalidate);
                return Results.Accepted();
            }
            catch(InvalidOperationException error){return Results.Conflict(new{error=error.Message});}
        });
        app.MapPost("/models/delete/preview",IResult(ModelDeleteRequest request)=>{
            if(installer)return Results.Conflict();
            try{return Results.Json(modelLibrary.ReviewDeletion(request,workloads.SavedWorkloads()));}
            catch(InvalidOperationException error){return Results.Conflict(new{error=error.Message});}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {return Results.Conflict(new{error="Could not inspect all model files. Check storage permissions and scan storage again."});}
        });
        app.MapPost("/models/delete",async Task<IResult>(ModelDeleteRequest request)=>{
            if(installer)return Results.Conflict();
            try{await workloads.DeleteModel(modelLibrary,request);return Results.Ok();}
            catch(InvalidOperationException error){return Results.Conflict(new{error=error.Message});}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                app.Logger.LogError(error,"Model deletion failed");
                return Results.Conflict(new{error="Could not finish deleting this model. Check storage permissions and search storage again before retrying."});
            }
            finally{invalidate();}
        });
    }
}
