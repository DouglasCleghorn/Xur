using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

internal static class ModelStorageEndpoints
{
    internal static void MapModelStorage(this WebApplication app,HttpClient agent,HttpClient modelPreviews)
    {
        async Task<IResult> PreviewModel(HttpContext ctx,bool moving,CancellationToken token)
        {
            try
            {
                var form=await ctx.Request.ReadFormAsync(token);
                var path=form["path"].ToString();
                using var response=moving
                    ?await modelPreviews.PostAsJsonAsync("/models/import/preview",new ModelImportRequest(path),token)
                    :await modelPreviews.PostAsJsonAsync("/models/delete/preview",new ModelDeleteRequest(path,form["deletePath"].ToString()),token);
                return Results.Content(await response.Content.ReadAsStringAsync(token),"application/json",statusCode:(int)response.StatusCode);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){return Results.Empty;}
            catch(Exception error) when(error is HttpRequestException or OperationCanceledException)
            {return Results.Json(new{error="Model storage is unavailable. Try again."},statusCode:503);}
        }
        app.MapPost("/models/import/preview",(HttpContext ctx,CancellationToken token)=>PreviewModel(ctx,true,token));
        app.MapPost("/models/delete/preview",(HttpContext ctx,CancellationToken token)=>PreviewModel(ctx,false,token));
        app.MapPost("/models/import",async(HttpContext ctx)=>{
            var form=await ctx.Request.ReadFormAsync();
            try
            {
                var request=new ModelImportRequest(form["path"].ToString(),form["destination"],form["reviewDigest"],form["confirm"]=="true");
                using var response=await agent.PostAsJsonAsync("/models/import",request);
                if(response.IsSuccessStatusCode)return Results.Redirect("/models");
                var error=await response.Content.ReadFromJsonAsync<JsonElement>();
                if(error.TryGetProperty("error",out var detail))return Results.Redirect("/models?error="+Uri.EscapeDataString(detail.GetString()??"Could not start the move."));
            }
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){ }
            return Results.Redirect("/models?error="+Uri.EscapeDataString("Could not confirm the move. Check both locations before retrying."));
        });
        app.MapPost("/models/delete",async(HttpContext ctx)=>{
            var form=await ctx.Request.ReadFormAsync();
            try
            {
                using var response=await agent.PostAsJsonAsync("/models/delete",new ModelDeleteRequest(form["path"].ToString(),form["deletePath"].ToString(),form["confirm"]=="true",form["reviewDigest"]));
                if(response.IsSuccessStatusCode)return Results.Redirect("/models?deleted=true");
                var error="Could not delete this model.";
                try{error=(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()??error;}catch(JsonException){}
                return Results.Redirect("/models?error="+Uri.EscapeDataString(error));
            }
            catch(HttpRequestException){return Results.Redirect("/models?error="+Uri.EscapeDataString("Model storage is unavailable. Refresh the page and check whether the model was deleted before retrying."));}
        });
    }
}
