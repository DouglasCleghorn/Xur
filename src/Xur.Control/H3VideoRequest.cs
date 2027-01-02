using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xur.Control;

public record VideoCanvas(int Width,int Height,string Ratio)
{
    public string Size=>$"{Width}x{Height}";
}

public record VideoGuide(string Soundscape,string Music,string Subjects,string Summary,string Retention);
public record VideoSettings(string Task,string Prompt,string NegativePrompt,VideoCanvas Canvas,decimal Duration,
    int Steps,int Seed,string[] Inputs,VideoGuide? Guide=null)
{
    // MiniMax's single-shot format. Rebuild the alignment from this request's
    // ordered keyframes and duration, including when reusing an earlier prompt.
    public string EnginePrompt()
    {
        if(Guide is null)return Prompt;
        var sections=new List<string>();
        if(Task=="ref2va")
        {
            sections.Add("subject_definitions: "+Guide.Subjects);
            sections.Add("summary: "+Guide.Summary);
            sections.Add("retention_analysis: "+Guide.Retention);
            sections.Add("detailed_description: [Shot 1] "+Prompt);
        }
        else
        {
            for(int i=0;i<Inputs.Length;i++)
            {
                var time=Inputs[i]=="first"?"0.00":Duration.ToString("0.00",CultureInfo.InvariantCulture);
                sections.Add($"Align <Picture {i+1}> in [Shot 1] with {time} seconds in the target video.");
            }
            sections.Add("integrated_multimodal_description: [Shot 1] "+Prompt);
        }
        sections.Add("overall_soundscape: "+Guide.Soundscape);
        sections.Add("non_diegetic_music: "+Guide.Music);
        return string.Join("\n\n",sections);
    }
}

// The browser supplies files and generation settings only. Xur chooses the model,
// task, keyframe indices, upload names and the complete set of engine parameters.
public sealed class H3VideoRequest
{
    public const int MaxUploadMiB=24; // Leave room for the multipart envelope at both Kestrel listeners.
    public static readonly VideoCanvas[] Canvases=[
        new(672,384,"16:9"),new(384,672,"9:16"),new(512,512,"1:1"),
        new(640,480,"4:3"),new(480,640,"3:4"),new(960,576,"16:9"),
        new(576,960,"9:16"),new(1344,768,"16:9"),new(768,1344,"9:16")];

    sealed record Input(IFormFile File,string Role,string Type,string Extension);
    readonly Input[] inputs;
    public VideoSettings Settings {get;}

    static Input ReadInput(IFormFile file,bool reference)
    {
        if(file.Length==0)throw new InvalidOperationException("Remove empty attachments.");
        var (type,extension)=file.ContentType.ToLowerInvariant() switch
        {
            "image/jpeg"=>("image/jpeg","jpg"),"image/png"=>("image/png","png"),"image/webp"=>("image/webp","webp"),
            "video/mp4"=>("video/mp4","mp4"),"video/webm"=>("video/webm","webm"),"video/quicktime"=>("video/quicktime","mov"),
            "audio/mpeg"=>("audio/mpeg","mp3"),"audio/wav" or "audio/x-wav"=>("audio/wav","wav"),
            "audio/flac" or "audio/x-flac"=>("audio/flac","flac"),
            _=>throw new InvalidOperationException("Use JPEG, PNG or WebP images, MP4, WebM or MOV videos, or MP3, WAV or FLAC audio.")
        };
        var kind=type.Split('/')[0];
        if(reference?file.Name!="references":file.Name is not ("first" or "last")||kind!="image")
            throw new InvalidOperationException("These attachments do not match the loaded video task.");
        return new(file,reference?kind:file.Name,type,extension);
    }

    public H3VideoRequest(IFormCollection form,string variant)
    {
        string Field(string name)=>form[name].ToString().Trim();
        var prompt=Field("prompt");var negative=Field("negativePrompt");
        if(prompt.Length is 0 or >16000||negative.Length>4000)
            throw new InvalidOperationException("Enter a prompt of up to 16,000 characters and up to 4,000 characters to avoid.");
        var canvas=Canvases.SingleOrDefault(c=>c.Size==Field("size"))??throw new InvalidOperationException("Select a video resolution.");
        if(!decimal.TryParse(Field("duration"),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var seconds)||
           seconds is <4 or >15||decimal.Round(seconds,1)!=seconds||!int.TryParse(Field("steps"),out var steps)||steps is <1 or >100)
            throw new InvalidOperationException("Choose 4–15 seconds in tenths of a second and 1–100 steps.");
        var seed=RandomNumberGenerator.GetInt32(int.MaxValue);
        if(Field("seed").Length!=0&&(!int.TryParse(Field("seed"),out seed)||seed<0))
            throw new InvalidOperationException("Use a seed from 0 to 2147483647 or leave it blank for a random seed.");
        var reference=variant=="ref2va";
        if(form.Files.Count>12||form.Files.Sum(f=>f.Length)>MaxUploadMiB*1024*1024)
            throw new InvalidOperationException($"Attach up to 12 files totalling at most {MaxUploadMiB} MiB.");
        inputs=form.Files.Select(f=>ReadInput(f,reference)).OrderBy(i=>i.Role=="last").ToArray();
        int Count(string role)=>inputs.Count(i=>i.Role==role);
        if(reference)
        {
            if(Count("image")+Count("video")==0)throw new InvalidOperationException("Ref2VA needs at least one image or video. Audio is optional.");
            if(Count("image")>9||Count("video")>3||Count("audio")>3)
                throw new InvalidOperationException("Ref2VA accepts up to 9 images, 3 videos and 3 audio files, 12 in total.");
        }
        else if(Count("first")>1||Count("last")>1)
            throw new InvalidOperationException("Choose at most one first frame and one last frame.");
        string Cue(string name)
        {
            var value=Field(name);
            if(value.Length is 0 or >2000)throw new InvalidOperationException("Fill each guided prompt field with up to 2,000 characters.");
            return value;
        }
        var guide=Field("guided")=="true"?new VideoGuide(Cue("soundscape"),Cue("music"),reference?Cue("subjects"):"",
            reference?Cue("summary"):"",reference?Cue("retention"):""):null;
        Settings=new(reference?"ref2va":inputs.Length==0?"t2va":"fl2va",prompt,negative,canvas,seconds,steps,seed,
            inputs.Select(i=>i.Role).ToArray(),guide);
        if(Settings.EnginePrompt().Length>16000)throw new InvalidOperationException("Shorten the combined video prompt to 16,000 characters.");
    }

    // The HTTP request can end long before this job reaches the front of the queue.
    // Keep only private, delete-on-close streams for uploads, never user filenames.
    public async Task<MultipartFormDataContent> Stage(string directory,string id,CancellationToken stop)
    {
        var body=new MultipartFormDataContent();
        try
        {
            var s=Settings;
            void Add(string name,object value)=>body.Add(new StringContent(Convert.ToString(value,CultureInfo.InvariantCulture)!),name);
            Add("prompt",s.EnginePrompt());
            if(s.NegativePrompt.Length>0)Add("negative_prompt",s.NegativePrompt);
            Add("width",s.Canvas.Width);Add("height",s.Canvas.Height);
            if(s.Task!="fl2va")Add("aspect_ratio",s.Canvas.Ratio);
            Add("fps",24);Add("quality","lossless");Add("seed",s.Seed);Add("num_inference_steps",s.Steps);Add("flow_shift",12);
            var extra=new Dictionary<string,object>{{"task",s.Task},{"duration",s.Duration},{"audio_flow_shift",3}};
            if(s.Task=="fl2va")extra["frame_indices"]=s.Inputs.Select(role=>role=="first"?0:-1).ToArray();
            Add("extra_params",JsonSerializer.Serialize(extra));
            for(int i=0;i<inputs.Length;i++)
            {
                var input=inputs[i];
                var stream=new FileStream(Path.Combine(directory,$"{id}-{i}.input"),FileMode.CreateNew,FileAccess.ReadWrite,
                    FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
                var part=new StreamContent(stream);
                part.Headers.ContentType=new MediaTypeHeaderValue(input.Type);
                body.Add(part,inputs.Length==1?"input_reference":"input_references",$"input-{i}.{input.Extension}");
                await input.File.CopyToAsync(stream,stop);
                stream.Position=0;
            }
            return body;
        }
        catch{body.Dispose();throw;}
    }
}
