using Xur.Domain;

namespace Xur.Control;

public static class HttpPerformanceEndpoints
{
    public static void MapHttpPerformance(this WebApplication app,VictoriaMetrics store,HttpRequestMetrics collector,TimeProvider? clock=null)
    {
        var time=clock??TimeProvider.System;
        // At most nine reports. Share in-flight work across viewers, even when
        // the first viewer disconnects or changes the selected range.
        var reports=new Dictionary<(string,int),(long Created,Task<HttpPerformanceReport?> Report)>();
        async Task<HttpPerformanceReport?> Read(string service,int minutes)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try{return await store.HttpPerformance(service,minutes,time.GetUtcNow(),deadline.Token);}
            catch(Exception error)
            {
                // Observe query failures here even if every viewer has disconnected.
                app.Logger.LogWarning("HTTP history unavailable for {Service}: {Error}",service,Redaction.Logs(error.Message));
                return null;
            }
        }
        bool Expired((long Created,Task<HttpPerformanceReport?> Report) entry)
        {
            if(!entry.Report.IsCompleted)return false;
            // A query may see only part of a histogram while a batch is arriving.
            var seconds=entry.Report.IsCompletedSuccessfully && entry.Report.Result!=null?15:1;
            return time.GetElapsedTime(entry.Created)>=TimeSpan.FromSeconds(seconds);
        }
        app.MapGet("/api/monitoring/http",async Task<IResult>(string? service,int? minutes,CancellationToken stop)=>
        {
            service??="control";
            minutes??=15;
            if(service is not ("control" or "agent" or "gateway") || minutes is not (15 or 60 or 1440))
                return Results.BadRequest(new {error="Choose control, agent or gateway and 15, 60 or 1440 minutes."});
            Task<HttpPerformanceReport?> pending;
            lock(reports)
            {
                var key=(service,minutes.Value);
                if(!reports.TryGetValue(key,out var saved) || Expired(saved))
                    reports[key]=saved=(time.GetTimestamp(),Read(service,minutes.Value));
                pending=saved.Report;
            }
            var report=await pending.WaitAsync(stop);
            if(report==null)
                return Results.Json(new {error="HTTP history is unavailable. Check the local VictoriaMetrics service."},statusCode:503);
            return Results.Ok(report with{Error=service=="control"?collector.Error:null});
        });
    }
}
