using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;

static class HttpRequestMetricsTests
{
    sealed class Clock:TimeProvider
    {
        public long Seconds;
        public override long GetTimestamp()=>Seconds;
        public override long TimestampFrequency=>1;
    }

    public static async Task Run(Action<bool,string> check,VictoriaMetrics? real)
    {
        var handler=new TelemetryTests.Handler();
        using var transport=new HttpClient(handler){BaseAddress=new Uri("http://metrics")};
        var store=real??new(transport);
        using var log=new ApplicationLog("fixture",TextWriter.Null);
        var collector=new HttpRequestMetrics("control",store,log);
        var builder=WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        builder.Services.AddHostedService(_=>collector);
        await using var app=builder.Build();
        app.MapGet("/fixture/{id}",(int id)=>Results.StatusCode(id));
        app.MapPost("/fixture/{id}",()=>Results.Ok());
        var clock=new Clock();
        app.MapHttpPerformance(store,collector,clock);
        var start=DateTimeOffset.UtcNow;
        await app.StartAsync();
        using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
        try
        {
            await Task.WhenAll(new[]{200,304,404,503}.Select(code=>client.GetAsync("/fixture/"+code+"?token=private")));
            await client.PostAsync("/fixture/other",null);
            await client.GetAsync("/private/unknown");
            check((await client.GetAsync("/api/monitoring/http?service=.*")).StatusCode==HttpStatusCode.BadRequest &&
                (await client.GetAsync("/api/monitoring/http?minutes=9999")).StatusCode==HttpStatusCode.BadRequest,
                "HTTP reports accept only bounded time ranges and known services");
            if(real==null)
            {
                var reports=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>client.GetAsync("/api/monitoring/http")));
                check(reports.All(r=>r.StatusCode==HttpStatusCode.ServiceUnavailable) && handler.Queries==1,
                    "Viewers share one query and a malformed response reports an outage instead of empty HTTP history");
                handler.QueryResponse="""{"status":"success","data":{"result":[]}}""";
                clock.Seconds=1;
                check((await client.GetAsync("/api/monitoring/http")).IsSuccessStatusCode && handler.Queries==3,
                    "HTTP reports recover one second after a failed query");
                clock.Seconds=15;
                check((await client.GetAsync("/api/monitoring/http")).IsSuccessStatusCode && handler.Queries==3,
                    "Healthy reports keep their full 15-second cache lifetime");
                check(handler.Imports==0,"Serving requests does not synchronously write HTTP histograms");
            }
            else
                check((await client.GetFromJsonAsync<HttpPerformanceReport>("/api/monitoring/http?service=gateway")) is
                    {Service:"gateway",Minutes:15,Routes.Length:0,Error:null},"A healthy empty HTTP history is available");
        }
        finally{await app.StopAsync();}
        await store.Checkpoint();
        var rows=await store.Read("http",start,DateTimeOffset.UtcNow);
        var get=rows.Single(r=>r.Entity=="control GET /fixture/{id}").Values;
        check(rows.All(r=>r.Entity is "control GET /fixture/{id}" or "control POST /fixture/{id}" or
            "control GET (unmatched)" or "control GET /api/monitoring/http") &&
            rows.Single(r=>r.Entity=="control GET (unmatched)").Values["client_errors"]==1 &&
            rows.Single(r=>r.Entity=="control POST /fixture/{id}").Values["requests"]==1,
            "Kestrel HTTP history groups by method and template without raw paths, IDs or query strings");
        check(get["requests"]==4 && get["client_errors"]==1 && get["server_errors"]==1 &&
            get.Where(k=>k.Key.StartsWith("bucket:")).Sum(k=>k.Value)==4,
            "HTTP histograms count every completed request including 304s and separate 4xx and 5xx responses");
        if(real==null)return;

        // The export checkpoint includes real, possibly sub-millisecond buckets.
        // End on the first complete second so the most recent flush is in scope.
        var recent=DateTimeOffset.FromUnixTimeSeconds(rows.Max(r=>r.At).ToUnixTimeSeconds()+1);
        var delay=recent.AddMilliseconds(10)-DateTimeOffset.UtcNow;
        if(delay>TimeSpan.Zero)await Task.Delay(delay);
        var live=await store.HttpPerformance("control",15,recent);
        var latest=live.Routes.Single(r=>r.Method=="GET" && r.Template=="/fixture/{id}");
        check(latest.Requests==4 && latest.History is [{Requests:4,P99Ms:>0}] && latest.History[0].At==recent,
            "Fresh Kestrel histograms are available in the latest 15-second interval");

        var end=DateTimeOffset.FromUnixTimeSeconds(start.AddHours(-1).ToUnixTimeSeconds());
        const string key="control GET /fixture/{id}";
        await store.Write("http",[
            new(key,end.AddSeconds(-70),new(){["requests"]=1000,["bucket:0.1...0.11"]=1000,["client_errors"]=7}),
            new(key,end.AddSeconds(-5),new(){["requests"]=1,["bucket:2...2.1"]=1,["server_errors"]=1}),
            new(key,end.AddMinutes(-18),new(){["requests"]=5,["bucket:2...2.1"]=5}),
            new("agent GET /fixture/{id}",end.AddSeconds(-5),new(){["requests"]=1,["bucket:2...2.1"]=1})]);
        await store.Checkpoint();
        var report=await store.HttpPerformance("control",15,end);
        var route=report.Routes.Single();
        check(route is {Method:"GET",Template:"/fixture/{id}",Requests:1001,ClientErrors:7,ServerErrors:1,
            P50Ms:>=100 and <=110,P95Ms:>=100 and <=110,P99Ms:>=100 and <=110} && route.P50Ms<route.P95Ms && route.P95Ms<route.P99Ms,
            "VictoriaMetrics estimates percentiles across the full request distribution in the chosen service and window");
        check(route.History is [{Requests:1000,P99Ms:<110},{Requests:1,P99Ms:>2000}] &&
            route.History[1].At-route.History[0].At==TimeSpan.FromMinutes(1),
            "P99 history retains slow quiet intervals and leaves gaps where no requests completed");
        foreach(var minutes in new[]{60,1440})
        {
            var longer=(await store.HttpPerformance("control",minutes,end)).Routes.Single();
            check(longer.Requests==1006 && longer.History.Sum(p=>p.Requests)==1006,
                $"HTTP totals and history cover the same {minutes}-minute range");
        }
    }
}
