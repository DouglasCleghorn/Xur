using Xur.Domain;

namespace Xur.Control;

public static class HttpPerformanceEndpoints
{
    public static void MapHttpPerformance(this WebApplication app,VictoriaMetrics store,HttpRequestMetrics collector)
    {
        // At most nine reports. Share in-flight work across viewers, even when
        // the first viewer disconnects or changes the selected range.
        var reports=new Dictionary<(string,int),(long Created,Task<HttpPerformanceReport> Report)>();
        async Task<HttpPerformanceReport> Read(string service,int minutes)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await store.HttpPerformance(service,minutes,DateTimeOffset.UtcNow,deadline.Token);
        }
        app.MapGet("/api/monitoring/http",async Task<IResult>(string? service,int? minutes,CancellationToken stop)=>
        {
            service??="control";
            minutes??=15;
            if(service is not ("control" or "agent" or "gateway") || minutes is not (15 or 60 or 1440))
                return Results.BadRequest(new {error="Choose control, agent or gateway and 15, 60 or 1440 minutes."});
            Task<HttpPerformanceReport> pending;
            lock(reports)
            {
                var key=(service,minutes.Value);
                var now=Environment.TickCount64;
                if(!reports.TryGetValue(key,out var saved) || now-saved.Created>=15000)
                    reports[key]=saved=(now,Read(service,minutes.Value));
                pending=saved.Report;
            }
            try
            {
                var report=await pending.WaitAsync(stop);
                return Results.Ok(report with{Error=service=="control"?collector.Error:null});
            }
            catch(Exception e) when(!stop.IsCancellationRequested && (VictoriaMetrics.Unavailable(e) ||
                e is OperationCanceledException or InvalidOperationException or KeyNotFoundException or FormatException))
            {
                return Results.Json(new {error="HTTP history is unavailable. Check the local VictoriaMetrics service."},statusCode:503);
            }
        });
    }
}
