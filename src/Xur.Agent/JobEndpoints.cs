using Xur.Domain;
namespace Xur.Agent;

public static class JobEndpoints
{
    // Read each owner's existing snapshot. Files subscribers never have to
    // enumerate the container history, and summaries exclude build logs.
    public static void MapJobs(this WebApplication app,bool installer,Func<FileMoveStatus?> fileMove,Func<ContainerJobSummary[]> containers)
    {
        app.MapGet("/jobs",IResult(string? kind,string? id)=>
        {
            if(installer)return Results.Conflict();
            if(kind is not (null or "file-move" or "container-prepare"))
                return Results.BadRequest(new{error="Choose file-move or container-prepare."});

            var jobs=new List<object>();
            if(kind is null or "file-move" && fileMove() is {} move && (id==null||id==move.Id))
                jobs.Add(move);
            if(kind is null or "container-prepare")
                jobs.AddRange(containers().Where(job=>id==null||id==job.Id));
            return Results.Json(jobs);
        });
    }
}
