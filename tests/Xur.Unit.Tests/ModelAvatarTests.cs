using System.Net;
using System.Text.Json;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class ModelAvatarTests
{
    const string Hub="https://huggingface.co/api/";
    const string Cdn="https://cdn-avatars.huggingface.co/";
    static readonly string Revision=new('a',40);
    static readonly byte[] Png=File.ReadAllBytes("src/Xur.Control/wwwroot/icons/xur-icon-32.png");
    sealed class Source:HttpMessageHandler
    {
        public readonly List<string> Requests=[];
        public readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Offline,HasCredentials;
        public string LatestBase="Qwen/original";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Started.TrySetResult();
            try{await Ready.Task.WaitAsync(token);}
            catch(OperationCanceledException){Cancelled.TrySetResult();throw;}
            var url=request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            HasCredentials|=request.Headers.Authorization!=null;
            if(Offline)throw new HttpRequestException("Offline");
            HttpResponseMessage Json(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data))};
            HttpResponseMessage Image(byte[] data)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(data)};
            if(url==Hub+"models/unsloth/quant/revision/"+Revision+"?expand=cardData")return Json(new{cardData=new{base_model=new[]{"Qwen/original"}}});
            if(url==Hub+"models/unsloth/latest?expand=cardData")return Json(new{cardData=new{base_model=LatestBase}});
            if(url==Hub+"models/unsloth/new/revision/"+Revision+"?expand=cardData")return Json(new{cardData=new{base_model="invalid/original"}});
            if(url==Hub+"models/unsloth/merge/revision/"+Revision+"?expand=cardData")return Json(new{cardData=new{base_model=new[]{"Qwen/one","other/two"}}});
            return url switch
            {
                Hub+"organizations/Qwen/overview"=>Json(new{avatarUrl=Cdn+"qwen.jpeg"}),
                Hub+"organizations/unsloth/overview"=>Json(new{avatarUrl=Cdn+"unsloth.png"}),
                Hub+"organizations/deepseek-ai/overview"=>Json(new{avatarUrl=Cdn+"deepseek.png"}),
                Hub+"users/artist/overview"=>Json(new{avatarUrl=Cdn+"artist.png"}),
                Hub+"organizations/unsafe/overview"=>Json(new{avatarUrl="https://cdn-avatars.huggingface.co.example.test/image"}),
                Hub+"organizations/invalid/overview"=>Json(new{avatarUrl=Cdn+"invalid.png"}),
                Hub+"organizations/large/overview"=>Json(new{avatarUrl=Cdn+"large.png"}),
                Cdn+"invalid.png"=>Image("<svg></svg>"u8.ToArray()),
                Cdn+"large.png"=>Image([..Png,..new byte[512*1024]]),
                Cdn+"qwen.jpeg"=>Image(Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA")),
                Cdn+"unsloth.png" or Cdn+"artist.png" or Cdn+"deepseek.png"=>Image(Png),
                _=>new(HttpStatusCode.NotFound)
            };
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(".build/evidence/avatars-"+Guid.NewGuid().ToString("N"));
        using var source=new Source();using var client=new HttpClient(source);
        ModelLibrary Library(ModelAvatarCache cache)=>new(root,volumes:root+"/volumes",avatars:cache);
        static async Task<ModelScanStatus> Wait(ModelLibrary library,bool avatars=true)
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(true)
            {
                var status=library.Status();
                if(!status.Scanning&&(!avatars||!status.AvatarsPending))return status;
                await Task.Delay(10,limit.Token);
            }
        }
        void Write(string path,string content="GGUFtest")
        {Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,content);}
        string Snapshot(string name)=>root+"/models/huggingface/hub/models--"+name+"/snapshots/"+Revision;
        try
        {
            var secret="hf_"+new string('x',16);
            new HuggingFaceCredentials(root).Save(secret);
            var hash=new string('a',64);
            ModelFile[] files=[new("weights.gguf",new("https://huggingface.co/unsloth/quant/resolve/"+Revision+"/weights.gguf",hash,8,"MIT","unsloth/quant",Revision))];
            var recipe=new Recipe("test-avatar","Quantized model","mirror.gcr.io/library/alpine:latest",[],8080,"/health","CPU",0,0,"Fixture",Files:files);
            Write(root+"/catalog-selected/model.json",JsonSerializer.Serialize(recipe));
            var blob=root+"/models/"+hash+".gguf";var set=root+"/model-sets/"+Canonical.Hash(files)+"/weights.gguf";
            Write(blob);Write(set);Write(root+"/models/Qwen-local.gguf");
            foreach(var owner in new[]{"Qwen","deepseek-ai","artist","unsafe","invalid","large"})Write(Snapshot(owner+"--model")+"/model.safetensors");
            Write(Snapshot("unsloth--merge")+"/model.gguf");
            Write(Snapshot("unsloth--cached")+"/model.gguf");
            var latest=root+"/models/huggingface/hub/models--unsloth--latest/snapshots/main/model.gguf";
            Write(latest);
            var url=Hub+"models/unsloth/cached/revision/"+Revision+"?blobs=true";
            Write(root+"/catalog-cache/"+Canonical.Hash(url+"\n"+secret)+".cache","""{"cardData":{"base_model":"deepseek-ai/base"}}""");
            var cache=new ModelAvatarCache(root,client);
            var library=Library(cache);library.Load();
            var pending=await Wait(library,avatars:false);
            check(pending.AvatarsPending&&pending.Models.Length==12,"A slow Hub never blocks model inventory");
            await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            library.Start(false);
            await source.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check((await Wait(library,avatars:false)).AvatarsPending,"A new inventory supersedes the previous background avatar requests");
            source.Ready.SetResult();
            var status=await Wait(library);
            var scanning=status with{Scanning=true};
            var refreshing=scanning with{AvatarsPending=true,Models=status.Models.Select(m=>m with{AvatarPublisher=null}).ToArray()};
            check(PagePolling.Models(refreshing)==PagePolling.Models(scanning)&&PagePolling.Models(scanning)!=PagePolling.Models(status),"Only scan completion triggers a page reload when avatars finish during a scan");
            var moving=status with{Import=new("Checking files",true)};
            check(PagePolling.Models(moving)!=PagePolling.Models(moving with{Import=new("Originals kept",false,true)}),
                "An import failure refreshes the Models page even when the inventory timestamp stays unchanged");
            string? Publisher(string path)=>status.Models.Single(m=>m.Path==path).AvatarPublisher;
            check(Publisher(blob)=="Qwen"&&Publisher(set)=="Qwen"&&Publisher(Snapshot("Qwen--model"))=="Qwen","Blob, set and Hub snapshot share the original developer avatar");
            check(Publisher(Snapshot("unsloth--cached")+"/model.gguf")=="deepseek-ai"&&source.Requests.All(r=>!r.Contains("unsloth/cached")),"Pinned catalog metadata supplies a string base_model without another request");
            check(Publisher(Snapshot("unsloth--merge")+"/model.gguf")=="unsloth","Mixed base model owners retain the repository publisher");
            check(Publisher(Snapshot("artist--model"))=="artist"&&cache.Read("artist") is {Type:"image/png"} image&&image.Bytes.SequenceEqual(Png),"Individual user profiles and PNG avatars work");
            check(!source.HasCredentials&&source.Requests.Count(r=>r.Contains("/models/unsloth/quant/"))==1&&source.Requests.Count(r=>r==Cdn+"qwen.jpeg")==1,"Avatar requests are anonymous and deduplicated");
            check(Publisher(root+"/models/Qwen-local.gguf")==null&&source.Requests.All(r=>r.StartsWith(Hub)||r.StartsWith(Cdn))&&
                new[]{"unsafe","invalid","large"}.All(owner=>Publisher(Snapshot(owner+"--model"))==null&&cache.Read(owner)==null),"Local files, unsafe origins, SVG and oversized images keep the cube");
            var requests=source.Requests.Count;
            check(cache.Read("Qwen") is {Type:"image/webp"}&&cache.Read("../Qwen")==null&&cache.Read("unknown")==null&&source.Requests.Count==requests,"Serving images uses local bytes, validates paths and detects WebP regardless of extension");
            source.Offline=true;source.Requests.Clear();
            library=Library(new ModelAvatarCache(root,client));library.Load();status=await Wait(library);
            check(Publisher(set)=="Qwen"&&Publisher(Snapshot("artist--model"))=="artist"&&source.Requests.All(r=>!r.Contains("Qwen")&&!r.Contains("unsloth/")),"Fresh avatars and base attribution survive offline restart without refetching");
            foreach(var path in Directory.GetFiles(root+"/model-avatars"))File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-10));
            library.Start(false);status=await Wait(library);
            check(source.Requests.Contains(Hub+"organizations/Qwen/overview")&&Publisher(blob)=="Qwen"&&Publisher(latest)=="Qwen"&&cache.Read("Qwen")!=null,"Failed refresh preserves stale avatars and attribution");
            var added=Snapshot("unsloth--new")+"/model.gguf";
            Write(added);
            source.Offline=false;source.LatestBase="invalid/original";
            library.Start(false);status=await Wait(library);
            check(cache.Read("unsloth")!=null&&Publisher(added)==null,"A new GGUF with a known developer but no usable image never inherits the cached Unsloth logo");
            check(Publisher(latest)==null&&Publisher(blob)=="Qwen","A changed base publisher clears the old logo only for the affected model");
        }
        finally{source.Ready.TrySetResult();Directory.Delete(root,true);}
    }
}
