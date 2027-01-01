using System.Text.Json;
using Xur.Agent;
using Xur.Domain;

static class MiniMaxH3Tests
{
    const string Model="MiniMaxAI/MiniMax-H3",Engine="vLLM-Omni";
    static readonly string Revision=new('c',40);
    const long GiB=1L<<30;

    sealed class Source:HttpMessageHandler
    {
        // Git blob ID and LFS digest of the fixture's 100 zero bytes.
        public string BlobId="eeb576070df6ab6d3f9dfdf278414e6c3f3ca6b7";
        static readonly string LfsId=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(new byte[100]));
        public string Supported="`MiniMaxAI/MiniMax-H3-Image` `MiniMaxAI/MiniMax-H3`";
        public string Sha=Revision;
        public bool Gated;
        public readonly Dictionary<string,(long Bytes,string? Content)> Files=new();
        public readonly List<string> Reads=[];
        public void Partition(string name)
        {
            void Add(string path,string? content=null,long bytes=100)=>Files[name+"/"+path]=(bytes,content);
            Add("model_index.json",JsonSerializer.Serialize(new{_class_name="MiniMaxH3Pipeline",_minimax_h3=new{partition=name.ToLowerInvariant()}}));
            foreach(var folder in new[]{"text_encoder","transformer"})
            {
                Add(folder+"/config.json","{}");
                Add(folder+"/model.safetensors.index.json","""{"weight_map":{"a":"one.safetensors","b":"two.safetensors"}}""");
                Add(folder+"/one.safetensors",bytes:31*GiB);
                Add(folder+"/two.safetensors",bytes:31*GiB);
            }
            Add("tokenizer/tokenizer.json");
            Add("processor/preprocessor_config.json");
            Add("audio_vae/config.json","{}");
            Add("audio_vae/minimax_h3_audio_vae.py");
            Add("audio_vae/model.safetensors",bytes:GiB);
            Add("video_vae/config.json","{}");
            Add("video_vae/source/config.json","{}");
            Add("video_vae/source/model.safetensors",bytes:9*GiB);
            Add("video_vae/minimax_h3_video_vae.py");
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
        {
            var uri=request.RequestUri!;
            string body;
            if(uri.Host=="raw.githubusercontent.com")body=Supported;
            else if(uri.AbsolutePath=="/api/models/"+Model||uri.AbsolutePath=="/api/models/"+Model+"/revision/"+Revision)
                body=JsonSerializer.Serialize(new{id=Model,sha=Sha,gated=Gated,cardData=new{license="other",license_name="h3-license"},
                    siblings=Files.Select(f=>new{rfilename=f.Key,size=f.Value.Bytes,blobId=BlobId,
                        lfs=f.Key.EndsWith("minimax_h3_audio_vae.py")?new{sha256=LfsId}:null})});
            else
            {
                var prefix="/"+Model+"/raw/"+Revision+"/";
                if(!uri.AbsolutePath.StartsWith(prefix,StringComparison.Ordinal))throw new Exception("Unexpected H3 request "+uri);
                var file=uri.AbsolutePath[prefix.Length..];Reads.Add(file);
                body=Files[file].Content??throw new Exception("Unexpected H3 weight or code read "+file);
            }
            return Task.FromResult(new HttpResponseMessage{Content=new StringContent(body)});
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(".build/h3-tests-"+Guid.NewGuid().ToString("N"));
        var source=new Source();
        using var http=new HttpClient(source);
        GpuDevice Card(int id,int memory=24564,string vendor="NVIDIA")=>new($"0000:0{id}:00.0",vendor,"GPU fixture","driver","card-"+id,memory,[],[]);
        GpuDevice[] devices=[Card(1,32768,"Intel"),Card(2),Card(3),Card(4,8192)];
        ModelCatalog Catalog(string name)=>new(Path.Combine(root,name),()=>Task.FromResult(devices),http);
        var select=new ModelSelection(Model,Revision,"fl2va",Engine);
        static string Arg(Recipe recipe,string flag)=>recipe.Command[Array.IndexOf(recipe.Command,flag)+1];
        static async Task<bool> Reject(Func<Task> action,string text)
        {
            try{await action();return false;}
            catch(InvalidOperationException e){return e.Message.Contains(text,StringComparison.OrdinalIgnoreCase);}
        }
        try
        {
            source.Partition("FL2VA");source.Partition("Ref2VA");
            source.Files["model_index.json"]=(100,"""{"_class_name":"MiniMaxH3ModularPipeline","transformer":["diffusers","Other",{}]}""");
            source.Files["transformer/model.safetensors"]=(70*GiB,null);
            source.Files["Ref2VA/processor/merges.txt"]=(251,null);
            var catalog=Catalog("valid");
            check((await catalog.Search("Minmax h3",Engine)).Single().Id==Model&&(await catalog.Search("MiniMax H3",Engine)).Single().Id==Model,
                "H3 aliases find the upstream video checkpoint without substituting the image model");
            var options=await catalog.Options(Model,Engine);
            var bytes=source.Files.Where(p=>p.Key.StartsWith("FL2VA/")).Sum(p=>p.Value.Bytes);
            check(options.Variants.Select(v=>v.Id).SequenceEqual(["fl2va","fl2va-disk","ref2va"])&&
                options.Variants.Select(v=>v.Bytes).SequenceEqual([bytes,bytes,bytes+251])&&options.License=="h3-license",
                "H3 reports complete per-task downloads including the nested video VAE, excluding modular duplicates");
            var pair=await catalog.Resolve(select);
            var validated=(await Catalog("start").PrepareEngineCheckpoint(pair))!;
            check(pair.Hub?.Revision==Revision&&pair.Image==EngineImages.Image("omni")&&pair.Command[1]=="/app/models/snapshots/"+Revision+"/FL2VA"&&
                Arg(pair,"--served-model-name")==Model&&Arg(pair,"--task-type")=="fl2va"&&pair.Command.Contains("--omni")&&pair.Command.Contains("--trust-remote-code")&&
                pair.GpuCount==2&&pair.Vendor=="NVIDIA"&&pair.MemoryMiB<=24564&&Arg(pair,"--tensor-parallel-size")=="2"&&
                Arg(pair,"--dlo-resident-layers")=="12"&&Arg(pair,"--diffusion-attention-backend")=="CUDNN_ATTN"&&!pair.Command.Contains("--load-format"),
                "MiniMax H3 fits the two-card 24 GiB offload recipe and serves the selected snapshot");
            check(source.Reads.All(p=>p.StartsWith("FL2VA/"))&&source.Reads.Count(p=>p=="FL2VA/video_vae/source/config.json")==2&&
                source.Reads.Count(p=>p=="FL2VA/text_encoder/model.safetensors.index.json")==2,
                "H3 validates only the selected task at resolution and again at startup");
            check(await Reject(()=>{validated.CheckHostMemory(pair,128*GiB);return Task.CompletedTask;},"200 GiB"),
                "H3 checks the upstream dual-GPU host RAM requirement before download");
            validated.CheckHostMemory(pair,200*GiB);
            devices=Enumerable.Range(1,4).Select(i=>Card(i) with{Name="NVIDIA GeForce RTX 3090"}).ToArray();
            var four=await catalog.Resolve(select);
            var fourRef=await catalog.Resolve(select with{Variant="ref2va",Device="NVIDIA",GpuCount=4});
            check((await catalog.Options(Model,Engine)).H3GpuCounts!.SequenceEqual([1,2,4])&&
                four.Id==(await catalog.Resolve(select with{Device="NVIDIA",GpuCount=4})).Id&&four.Id!=pair.Id&&
                (await catalog.Resolve(select with{GpuCount=2})).Id==pair.Id&&
                (await catalog.Resolve(select with{GpuCount=1})).GpuCount==1,
                "Four RTX 3090s default to four GPUs with explicit one and two GPU choices");
            foreach(var recipe in new[]{four,fourRef})
            {
                var task=recipe==four?"fl2va":"ref2va";
                check(recipe.GpuCount==4&&recipe.Vendor=="NVIDIA"&&recipe.MemoryMiB==pair.MemoryMiB&&
                    Arg(recipe,"--task-type")==task&&Arg(recipe,"--num-gpus")=="4"&&
                    Arg(recipe,"--tensor-parallel-size")=="2"&&Arg(recipe,"--usp")=="2"&&Arg(recipe,"--ring")=="1"&&
                    Arg(recipe,"--text-encoder-tp-size")=="4"&&Arg(recipe,"--vae-patch-parallel-size")=="4"&&
                    Arg(recipe,"--vae-parallel-mode")=="tile"&&recipe.Command.Contains("--vae-use-tiling")&&
                    recipe.Command.Contains("--enable-distributed-layerwise-offload")&&recipe.Command.Contains("--dlo-no-use-allgather")&&
                    Arg(recipe,"--dlo-resident-layers")=="12"&&Arg(recipe,"--diffusion-attention-backend")=="CUDNN_ATTN"&&
                    recipe.Command.Contains("--enforce-eager")&&(await catalog.PrepareEngineCheckpoint(recipe))?.TaskType==task,
                    "H3 "+task+" splits one video across two tensor-parallel pairs and tiles decoding across all four GPUs");
            }
            var workload=new Workload("h3","H3",four,[devices[2].Pci,devices[0].Pci,devices[3].Pci,devices[1].Pci],"video");
            var profile=new Profile("video","Video",1,[workload]);
            ProfilePolicy.Validate(profile,new("observed",devices,[]));
            check(ModelGpuArguments.For(workload,devices).Contains("CUDA_VISIBLE_DEVICES=card-3,card-1,card-4,card-2"),
                "H3 passes the four GPUs to CUDA in profile order");
            validated.CheckHostMemory(four,200*GiB);
            check(await Reject(()=>{validated.CheckHostMemory(four,200*GiB-1);return Task.CompletedTask;},"200 GiB"),
                "Four-GPU H3 enforces the available host RAM requirement before download");
            check(await Reject(()=>catalog.Resolve(select with{GpuCount=3}),"one, two or four")&&
                await Reject(()=>catalog.Resolve(select with{GpuCount=4,Device="AMD"}),"NVIDIA")&&
                await Reject(()=>catalog.Resolve(select with{GpuCount=4,Variant="fl2va-disk"}),"one NVIDIA")&&
                await Reject(()=>catalog.Resolve(select with{GpuCount=4,Engine="vLLM"}),"GPU count"),
                "GPU count overrides are limited to supported H3 tasks, layouts and devices");
            devices[3]=devices[3] with{Problems=["unavailable"]};
            check((await catalog.Options(Model,Engine)).H3GpuCounts!.SequenceEqual([1,2])&&
                (await catalog.Resolve(select)).Id==pair.Id&&await Reject(()=>catalog.Resolve(select with{GpuCount=4}),"4 healthy"),
                "Automatic H3 falls back to two GPUs while an explicit four-GPU selection fails if a GPU is unhealthy");
            devices[3]=Card(4,16384);
            check(await Reject(()=>catalog.Resolve(select with{GpuCount=4}),"24 GiB")&&
                await Reject(()=>{ProfilePolicy.Validate(profile,new("changed",devices,[]));return Task.CompletedTask;},"cannot run"),
                "Four-GPU H3 requires enough VRAM on each GPU during resolution and profile validation");
            devices=[Card(1,32607),Card(2,32607)];
            var reference=await catalog.Resolve(select with{Variant="ref2va"});
            check(Arg(reference,"--dlo-resident-layers")=="20"&&reference.MemoryMiB>24576&&Arg(reference,"--task-type")=="ref2va"&&
                reference.Command[1].EndsWith("/Ref2VA")&&reference.Id!=pair.Id&&ModelLaunchSettings.VideoVariant(reference)=="ref2va",
                "Ref2VA selects its own directory, identity and 32 GiB resident layer count");
            devices=[Card(1),Card(2) with{Problems=["unavailable"]}];
            var single=await catalog.Resolve(select);
            check(single.GpuCount==1&&Arg(single,"--diffusion-offload-config").Contains("text_encoder")&&!single.Command.Contains("--tensor-parallel-size"),
                "A single healthy CUDA GPU uses layer offload for the DiT and text encoder");
            devices=[Card(1,16384)];
            var disk=await catalog.Resolve(select with{Variant="fl2va-disk"});
            check(disk.GpuCount==1&&disk.Id!=single.Id&&Arg(disk,"--task-type")=="fl2va"&&Arg(disk,"--additional-config")==ModelLaunchSettings.H3DiskConfig&&
                disk.Command.Contains("--enforce-eager")&&!disk.Command.Contains("--diffusion-offload-config")&&ModelLaunchSettings.VideoVariant(disk)=="fl2va-disk",
                "File-backed H3 uses a single GPU and reopens with the same storage mode");
            (await catalog.PrepareEngineCheckpoint(disk))!.CheckHostMemory(disk,32*GiB);
            var saved=new RecipeCatalog(root+"/empty",root+"/valid/catalog-selected");
            foreach(var recipe in new[]{single,pair,four,fourRef,disk,reference})saved.Verify(recipe);
            check(await Reject(()=>catalog.Resolve(select),"24 GiB")&&await Reject(()=>catalog.Resolve(select with{Device="Intel"}),"NVIDIA")&&
                await Reject(()=>catalog.Resolve(select with{Variant="ref2va-disk"}),"Select")&&await Reject(()=>catalog.Resolve(select with{NgramPlacement="disk"}),"n-gram"),
                "H3 refuses unsupported devices, undersized GPUs, unknown task modes and text-only overrides");
            devices=[Card(1,192*1024,"AMD")];
            var amd=await catalog.Resolve(select);
            check(amd.Vendor=="AMD"&&amd.Image==EngineImages.Image("omni-rocm")&&amd.GpuCount==1&&Arg(amd,"--diffusion-attention-backend")=="FLASH_ATTN"&&
                !amd.Command.Contains("--diffusion-offload-config")&&await Reject(()=>catalog.Resolve(select with{Variant="fl2va-disk",Device="AMD"}),"one NVIDIA"),
                "A large ROCm card uses the resident H3 recipe without CUDA offload flags");

            var storage=new DataStorage(root);
            var credentials=new HuggingFaceCredentials(root);
            credentials.Save("hf_fixtureOnly123");
            var download=validated.DownloadArguments(pair,"image-id",storage,credentials);
            var server=MiniMaxH3.ServerArguments(pair,storage,[]);
            check(download.TakeLast(8).SequenceEqual(["hf","image-id","download",Model,"--revision",Revision,"--include","FL2VA/*"])&&
                download.Contains("HF_TOKEN_PATH=/run/secrets/huggingface-token")&&server.Any(a=>a.EndsWith(":/app/models:ro,z"))&&
                server.Contains("HF_HUB_OFFLINE=1")&&!server.Any(a=>a.Contains("HF_TOKEN")||a.Contains("secrets")||a.Contains(":rw")),
                "H3 downloads one pinned partition and keeps the Hub credential and writable library out of the server");
            var small=validated with{Files=validated.Files.ToDictionary(p=>p.Key,_=>100L)};
            var snapshot=Path.Combine(HubSnapshot.Repository(four,storage),"snapshots",Revision);
            int downloads=0;
            Task Download()
            {
                downloads++;
                foreach(var name in small.Files.Keys)
                {
                    var path=Path.Combine(snapshot,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path,new byte[100]);
                }
                return Task.CompletedTask;
            }
            await small.EnsureCheckpoint(pair,storage,Download);
            await small.EnsureCheckpoint(four,storage,Download);
            check(downloads==1,"Two and four GPUs reuse one verified MiniMax H3 partition offline");
            foreach(var name in small.Files.Keys.Where(f=>f.EndsWith(".py")))
            {
                var path=Path.Combine(snapshot,name);
                File.WriteAllBytes(path,Enumerable.Repeat((byte)1,100).ToArray());
                check(await Reject(()=>small.EnsureCheckpoint(four,storage,Download),"differs from the selected revision"),
                    "H3 rejects a same-size change to cached "+name);
                File.WriteAllBytes(path,new byte[100]);
            }
            var blobId=source.BlobId;source.BlobId="";
            check(await Reject(()=>Catalog("code-id").Resolve(select),"code identity"),"H3 requires upstream identities for its executable code");
            source.BlobId=blobId;
            source.Supported="`MiniMaxAI/MiniMax-H3-Image`";
            check(await Reject(()=>Catalog("unlisted").Resolve(select),"supported-model list"),"H3 aliases cannot bypass the Omni catalog");
            source.Supported="`"+Model+"`";source.Gated=true;
            check(await Reject(()=>Catalog("gated").Resolve(select),"access approval"),"Gated H3 resolution requires a configured credential");
            source.Gated=false;source.Sha=new string('d',40);
            check(await Reject(()=>Catalog("revision").Resolve(select),"revision"),"H3 checks repository identity and immutable revision");
            source.Sha=Revision;
            source.Files["FL2VA/model_index.json"]=source.Files["Ref2VA/model_index.json"];
            check(await Reject(()=>Catalog("mismatch").Resolve(select),"pipeline"),"H3 refuses a manifest for a different partition");
            source.Partition("FL2VA");
            source.Files["FL2VA/text_encoder/model.safetensors.index.json"]=(100,"""{"weight_map":{"embed_tokens.weight_packed":"one.safetensors"}}""");
            check(await Reject(()=>Catalog("packed").Resolve(select),"packed token embeddings")&&
                await Reject(()=>Catalog("packed-start").ValidateEngineCheckpoint(pair),"packed token embeddings"),
                "H3 native component indexes retain packed-embedding protections on startup and selection");
            source.Partition("FL2VA");source.Files.Remove("FL2VA/transformer/one.safetensors");
            check(await Reject(()=>Catalog("missing").Resolve(select),"unavailable weight file"),"H3 fails before loading an incomplete transformer shard set");
            source.Files.Remove("FL2VA/video_vae/source/model.safetensors");
            check(await Reject(()=>Catalog("vae").ValidateEngineCheckpoint(pair),"video_vae/source"),"H3 cannot start without the nested video VAE");
            source.Files["FL2VA/../other"]=(100,null);
            check(await Reject(()=>Catalog("path").Resolve(select),"file path"),"H3 rejects paths outside the selected snapshot");
        }
        finally{Directory.Delete(root,true);}
    }
}
