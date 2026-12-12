using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Xur.Domain;

// Each installed service has one ASP.NET Core host. Collect the hosting measurement
// after the response completes, including streamed bodies, redirects and 304s.
public sealed class HttpRequestMetrics(string service, VictoriaMetrics store, ApplicationLog log) : BackgroundService
{
    readonly MeterListener listener=new();
    readonly TelemetryBuffer buffer=new(store,"http",capacity:4096);
    readonly object gate=new();
    Dictionary<(string Method,string Route),Dictionary<string,double>> current=[];
    long dropped;
    public string? Error => buffer.Error;

    // Sparse, non-cumulative VictoriaMetrics buckets with 16 intervals per doubling.
    // Compute the shared boundaries once so adjacent intervals always agree.
    static readonly string[] Buckets=Enumerable.Range(-320,640).Select(i=>
        FormattableString.Invariant($"bucket:{Math.Pow(2,i/16d):R}...{Math.Pow(2,(i+1)/16d):R}")).ToArray();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        listener.InstrumentPublished=(instrument,owner)=>
        {
            if(instrument.Meter.Name=="Microsoft.AspNetCore.Hosting" && instrument.Name=="http.server.request.duration")
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_,duration,tags,_)=>Record(duration,tags));
        listener.Start();
        return base.StartAsync(cancellationToken);
    }

    void Record(double seconds,ReadOnlySpan<KeyValuePair<string,object?>> tags)
    {
        if(!double.IsFinite(seconds) || seconds<0)return;
        string method="OTHER",route="(unmatched)";
        int status=0;
        foreach(var (key,value) in tags)
        {
            if(key=="http.route" && value is string { Length: >0 and <=512 } template)route=template;
            if(key=="http.request.method" && value is "GET" or "POST" or "HEAD" or "PUT" or "DELETE" or "PATCH" or "OPTIONS" or "CONNECT" or "TRACE")method=(string)value;
            if(key=="http.response.status_code" && value is int code)status=code;
        }
        var bin=(int)Math.Clamp(Math.Floor(Math.Log2(seconds)*16)+320,0,Buckets.Length-1);
        lock(gate)
        {
            if(!current.TryGetValue((method,route),out var counts))
            {
                if(current.Count>=1024){dropped++;return;}
                current[(method,route)]=counts=[];
            }
            var bucket=Buckets[bin];
            counts[bucket]=counts.GetValueOrDefault(bucket)+1;
            counts["requests"]=counts.GetValueOrDefault("requests")+1;
            if(status>=500)counts["server_errors"]=counts.GetValueOrDefault("server_errors")+1;
            else if(status>=400)counts["client_errors"]=counts.GetValueOrDefault("client_errors")+1;
        }
    }

    async Task Flush(CancellationToken stop)
    {
        Dictionary<(string Method,string Route),Dictionary<string,double>> completed;
        long overflow;
        lock(gate){completed=current;current=[];overflow=dropped;dropped=0;}
        var now=DateTimeOffset.UtcNow;
        var rows=completed.Select(pair=>new VictoriaMetrics.Row(
            $"{service} {pair.Key.Method} {pair.Key.Route}",now,pair.Value));
        var prior=buffer.Error;
        var lost=buffer.Dropped;
        await buffer.Append(rows,stop);
        if(overflow>0 || buffer.Dropped>lost)
            log.Write("HTTP metrics",LogLevel.Warning,$"Dropped {overflow} requests and {buffer.Dropped-lost} buffered HTTP histograms.");
        if(prior==null && buffer.Error!=null)log.Write("HTTP metrics",LogLevel.Warning,buffer.Error);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while(await timer.WaitForNextTickAsync(stoppingToken))await Flush(stoppingToken);
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
        finally
        {
            listener.Dispose();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Flush(deadline.Token);
        }
    }
}
