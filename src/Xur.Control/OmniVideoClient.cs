using System.Net;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed class OmniVideoClient(HttpClient gateway,TimeSpan? pollInterval=null)
{
    async Task<HttpResponseMessage> Send(LabTarget target,HttpMethod method,string suffix,HttpContent? content,CancellationToken stop)
    {
        var path="/"+Uri.EscapeDataString(target.Workload.Route)+"/v1/videos"+suffix;
        using var request=new HttpRequestMessage(method,path){Content=content};
        request.Headers.Add("X-Xur-Expected-Workload",target.Workload.Id);
        request.Headers.Add("X-Xur-Expected-Endpoint",target.Instance.Endpoint);
        var response=await gateway.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop);
        if(response.IsSuccessStatusCode)return response;
        response.Dispose();
        throw new InvalidOperationException(response.StatusCode switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable=>
                "The video job or workload is no longer available. Check the loaded profile.",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity=>
                "The video model rejected the settings or media. Check the inputs and workload logs.",
            _=>$"Video endpoint returned HTTP {(int)response.StatusCode}. Check the workload logs."
        });
    }

    async Task<string> Field(LabTarget target,string suffix,HttpContent? body,string field,CancellationToken stop)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(body==null?TimeSpan.FromSeconds(30):TimeSpan.FromMinutes(2));
        using var response=await Send(target,body==null?HttpMethod.Get:HttpMethod.Post,suffix,body,timeout.Token);
        await response.Content.LoadIntoBufferAsync(1024*1024,timeout.Token);
        using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        if(document.RootElement.ValueKind!=JsonValueKind.Object||!document.RootElement.TryGetProperty(field,out var value)||
           value.ValueKind!=JsonValueKind.String)throw new InvalidOperationException("Unexpected video job response.");
        return value.GetString()!;
    }

    async Task Download(LabTarget target,string job,string path,CancellationToken stop)
    {
        const long max=512L*1024*1024;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var response=await Send(target,HttpMethod.Get,job+"/content",null,timeout.Token);
        if(response.Content.Headers.ContentLength>max)throw new InvalidOperationException("The video exceeds the 512 MiB download limit.");
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        var buffer=new byte[65536];
        await input.ReadExactlyAsync(buffer.AsMemory(0,12),timeout.Token);
        if(!buffer.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidOperationException("The endpoint did not return an MP4 video.");
        await output.WriteAsync(buffer.AsMemory(0,12),timeout.Token);
        int length;
        while((length=await input.ReadAsync(buffer,timeout.Token))>0)
        {
            if(output.Position+length>max)throw new InvalidOperationException("The video exceeds the 512 MiB download limit.");
            await output.WriteAsync(buffer.AsMemory(0,length),timeout.Token);
        }
        if(response.Content.Headers.ContentLength is long expected&&output.Position!=expected)
            throw new InvalidOperationException("The video download was interrupted.");
        await output.FlushAsync(timeout.Token);
        output.Flush(true);
    }

    public async Task Render(LabTarget target,MultipartFormDataContent body,string destination,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        // Finish a bounded submission even if Cancel arrives during upload. We
        // need the returned ID to stop the job instead of abandoning GPU work.
        var id=await Field(target,"",body,"id",CancellationToken.None);
        if(id.Length is 0 or >160||id.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='_'))
            throw new InvalidOperationException("Unexpected video job ID.");
        var job="/"+id;
        try
        {
            while(true)
            {
                stop.ThrowIfCancellationRequested();
                switch(await Field(target,job,null,"status",stop))
                {
                    case "completed":await Download(target,job,destination,stop);return;
                    case "queued":case "in_progress":await Task.Delay(pollInterval??TimeSpan.FromSeconds(3),stop);break;
                    case "failed":throw new InvalidOperationException("Video generation failed. Check the H3 workload logs.");
                    default:throw new InvalidOperationException("Unexpected video job status.");
                }
            }
        }
        finally
        {
            // Abort unfinished jobs and reclaim Omni's temporary output once copied.
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try{using var response=await Send(target,HttpMethod.Delete,job,null,cleanup.Token);}
            catch(Exception e)when(e is InvalidOperationException or OperationCanceledException or HttpRequestException or IOException)
            {
                if(stop.IsCancellationRequested)throw new InvalidOperationException("Xur stopped waiting, but the model did not confirm cancellation. Check the workload logs.");
            }
        }
    }
}
