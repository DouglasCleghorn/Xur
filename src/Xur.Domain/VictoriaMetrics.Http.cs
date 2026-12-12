using System.Globalization;
using System.Text.Json;

namespace Xur.Domain;

public sealed record HttpHistoryPoint(DateTimeOffset At,long Requests,double P99Ms);
public sealed record HttpRoutePerformance(string Method,string Template,long Requests,long ClientErrors,long ServerErrors,
    double P50Ms,double P95Ms,double P99Ms,HttpHistoryPoint[] History);
public sealed record HttpPerformanceReport(string Service,DateTimeOffset At,int Minutes,int StepSeconds,HttpRoutePerformance[] Routes,string? Error=null);

public sealed partial class VictoriaMetrics
{
    public async Task<HttpPerformanceReport> HttpPerformance(string service,int minutes,DateTimeOffset end,CancellationToken stop=default)
    {
        if(service is not ("control" or "agent" or "gateway"))throw new ArgumentOutOfRangeException(nameof(service));
        var step=minutes switch {15=>15,60=>60,1440=>900,_=>throw new ArgumentOutOfRangeException(nameof(minutes))};
        var last=end.ToUnixTimeSeconds();
        var window=minutes*60;
        // Query the full distribution again for the totals. Averaging interval
        // percentiles would give a quiet interval the same weight as a busy one.
        var totals=await HttpSeries(service,last,last,window,true,stop);
        var history=await HttpSeries(service,last-window+step,last,step,false,stop);
        var points=history.Where(p=>p.Value.Requests>0 && p.Value.P99!=null)
            .ToLookup(p=>p.Key.Entity,p=>new HttpHistoryPoint(DateTimeOffset.FromUnixTimeSeconds(p.Key.At),p.Value.Requests,p.Value.P99!.Value));
        var routes=new List<HttpRoutePerformance>();
        foreach(var ((entity,_),stats) in totals)
        {
            var parts=entity.Split(' ',3);
            if(parts.Length!=3 || parts[0]!=service || stats.Requests<=0 ||
                stats.P50==null || stats.P95==null || stats.P99==null)throw new IOException("Incomplete HTTP metrics.");
            routes.Add(new(parts[1],parts[2],stats.Requests,stats.ClientErrors,stats.ServerErrors,
                stats.P50.Value,stats.P95.Value,stats.P99.Value,points[entity].OrderBy(p=>p.At).ToArray()));
        }
        return new(service,DateTimeOffset.FromUnixTimeSeconds(last),minutes,step,
            routes.OrderByDescending(r=>r.P99Ms).ThenBy(r=>r.Template,StringComparer.Ordinal).ThenBy(r=>r.Method,StringComparer.Ordinal).ToArray());
    }

    sealed class HttpValues
    {
        public long Requests,ClientErrors,ServerErrors;
        public double? P50,P95,P99;
    }

    async Task<Dictionary<(string Entity,long At),HttpValues>> HttpSeries(string service,long start,long end,int step,bool totals,CancellationToken stop)
    {
        // Only fixed service names and time windows enter MetricsQL. Per-interval
        // counts are deltas, so sum them before estimating quantiles from vmrange.
        var selector=$"{{kind=\"http\",entity=~\"{service} .*\",run=\"\"}}[{step}s]";
        string Count(string field)=>$"label_set(sum_over_time(xur_http_{field}{selector}),\"stat\",\"{field}\")";
        var buckets=$"sum_over_time(xur_http_duration_seconds_bucket{selector})";
        var query=(totals ? $"histogram_quantiles(\"stat\",0.5,0.95,0.99,{buckets})" :
            $"label_set(histogram_quantile(0.99,{buckets}),\"stat\",\"0.99\")")+" or "+Count("requests");
        if(totals)query+=" or "+Count("client_errors")+" or "+Count("server_errors");
        // The default latency offset can suppress or repeat recent intervals
        // for small steps. Return only the deltas already ingested locally.
        var path=$"/api/v1/query_range?latency_offset=1ms&start={start}&end={end}&step={step}&query="+Uri.EscapeDataString(query);
        using var response=await http.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,stop);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(16*1024*1024,stop);
        using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop));
        var root=document.RootElement;
        if(root.GetProperty("status").GetString()!="success" || root.TryGetProperty("isPartial",out var partial)&&partial.GetBoolean())
            throw new IOException("HTTP metrics query failed.");
        var result=new Dictionary<(string,long),HttpValues>();
        foreach(var series in root.GetProperty("data").GetProperty("result").EnumerateArray())
        {
            var labels=series.GetProperty("metric");
            var entity=labels.GetProperty("entity").GetString() ?? throw new IOException("Missing HTTP route.");
            var field=labels.GetProperty("stat").GetString();
            foreach(var sample in series.GetProperty("values").EnumerateArray())
            {
                if(sample.GetArrayLength()!=2)throw new IOException("Invalid HTTP sample.");
                var at=sample[0].GetInt64();
                if(at<start || at>end)continue;
                if(!double.TryParse(sample[1].GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) ||
                    !double.IsFinite(value) || value<0)throw new IOException("Invalid HTTP measurement.");
                if(!result.TryGetValue((entity,at),out var row))result[(entity,at)]=row=new();
                switch(field)
                {
                    case "requests":row.Requests=(long)value;break;
                    case "client_errors":row.ClientErrors=(long)value;break;
                    case "server_errors":row.ServerErrors=(long)value;break;
                    case "0.5":row.P50=value*1000;break;
                    case "0.95":row.P95=value*1000;break;
                    case "0.99":row.P99=value*1000;break;
                }
            }
        }
        return result;
    }
}
