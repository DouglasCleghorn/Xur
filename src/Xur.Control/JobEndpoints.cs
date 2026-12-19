namespace Xur.Control;

public static class JobEndpoints
{
    public static void MapJobs(this WebApplication app,Appliance appliance)
    {
        app.MapGet("/api/jobs",async (HttpContext context,string? kind,string? id)=>
        {
            context.Response.Headers.CacheControl="no-store";
            var query=QueryString.Empty;
            if(kind!=null)query=query.Add("kind",kind);
            if(id!=null)query=query.Add("id",id);
            using var response=await appliance.Agent.GetAsync("/jobs"+query,context.RequestAborted);
            return Results.Content(await response.Content.ReadAsStringAsync(context.RequestAborted),"application/json",statusCode:(int)response.StatusCode);
        }).WithDescription("List the latest file move and recent container preparations. Filter by kind (file-move or container-prepare) and/or the returned job ID. Reading progress never starts a job.");
    }
}
