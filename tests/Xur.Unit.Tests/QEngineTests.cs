using System.Text.Json;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class QEngineTests
{
    sealed class CatalogSource:HttpMessageHandler
    {
        public int Requests;
        public object? Listing;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
        {
            if(request.RequestUri?.AbsoluteUri!=QEngineCheckpoint.Catalog||request.Headers.Authorization!=null)
                throw new Exception("Unexpected catalog request");
            Requests++;
            if(Listing==null)throw new HttpRequestException("Offline");
            return Task.FromResult(new HttpResponseMessage{Content=new StringContent(JsonSerializer.Serialize(Listing))});
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(".build/qengine-tests-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root+"/catalog-cache");
        const string qwen="bpx03/Qwen4-35B-A3B-KF4-DenseINT8-QEngine",dense="RedHatAI/Qwen3.8-27B-INT4";
        const string deep="bpx03/DeepSeek-V4.1-Flash-1214-UD-IQ2_XXS-QEngine",gpt="openai/gpt-oss-120b";
        var revision=new string('b',40);
        void Cache(string url,object value)=>File.WriteAllText(root+"/catalog-cache/"+Canonical.Hash(url+"\n")+".cache",JsonSerializer.Serialize(value));
        void Metadata(string id,string[] files,bool latest=false,string? sha=null,bool gated=false)
        {
            var metadata=new{id,sha=sha??revision,gated,cardData=new{license="fixture"},siblings=files.Select(rfilename=>new{rfilename,size=rfilename=="base.safetensors"?40L<<30:100L})};
            var url="https://huggingface.co/api/models/"+id;
            if(latest)Cache(url+"?blobs=true",metadata);
            Cache(url+"/revision/"+revision+"?blobs=true",metadata);
        }
        static bool Reject(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
        static async Task<bool> Refuses(Func<Task> action){try{await action();return false;}catch(InvalidOperationException){return true;}}
        var hardware=RecipeGpuSelectionTests.Hardware();
        var devices=hardware.Reverse().ToArray();
        var source=new CatalogSource();
        using var http=new HttpClient(source);
        var catalog=new ModelCatalog(root,()=>Task.FromResult(devices),http);
        var selected=new RecipeCatalog(root+"/empty",root+"/catalog-selected");
        var selection=new ModelSelection(qwen,revision,"upstream","QEngine");
        try
        {
            Cache(QEngineCheckpoint.Catalog,new{schema=1,models=new object[]{new{hfRepo=qwen},new{hfRepo=dense,revision,@with=new[]{new{hfRepo="owner/assistant"}}},new{hfRepo=gpt}},more=new[]{new{hfRepo=deep}}});
            string[] flash=["config.json","tokenizer.json","base.safetensors","mtp.safetensors","mtp-int4.safetensors","ngram_int8.safetensors","qengine-assets/conversion.bin",
                ..Enumerable.Range(0,40).SelectMany(i=>new[]{$"layer-{i:00}.safetensors",$"experts-{i:00}.safetensors"})];
            Metadata(qwen,flash,true);
            Metadata(dense,["config.json","tokenizer.json","model.safetensors","model_mtp.safetensors"]);
            check((await catalog.Search("","QEngine")).Select(m=>m.Id).SequenceEqual([qwen,dense,gpt,deep]),"QEngine lists the wizard's main and alternate checkpoints without helper repositories");
            check((await catalog.Search("https://huggingface.co/"+qwen+"/tree/main","QEngine")).Single().Id==qwen,"QEngine accepts a Hugging Face link");
            var options=await catalog.Options(qwen,"QEngine");
            check(options.Variants.Single().Bytes==(40L<<30)+100*(flash.Length-2)&&options.QEngine is {MinGpus:1,MaxGpus:3}&&options.Ngram==null,"QEngine counts all required side files and omits conversion data");
            check((await catalog.Options(dense,"QEngine")).Revision==revision&&await Refuses(()=>catalog.Options(dense,"QEngine",new string('a',40))),"QEngine honors the upstream wizard revision when provided");
            check(await Refuses(()=>catalog.Resolve(selection with{Model="bpx03/Qwen4-35B-A3B-Unlisted-QEngine"}))&&await Refuses(()=>catalog.Resolve(selection with{Variant="arbitrary"}))&&await Refuses(()=>catalog.Resolve(selection with{NgramPlacement="disk"})),"QEngine rejects unlisted checkpoints and unsupported overrides");
            foreach(var device in new[]{"CPU","AMD","Intel"})
                check(await Refuses(()=>catalog.Resolve(selection with{Device=device})),"QEngine rejects "+device+" execution");

            var recipe=await catalog.Resolve(selection);
            check(recipe.GpuCount==1&&recipe.Vendor=="NVIDIA"&&recipe.Hub?.Revision==revision&&recipe.Image=="ghcr.io/bpx03/qengine:latest"&&recipe.HealthPath=="/health"&&recipe.Port==8080,"QEngine chooses NVIDIA on mixed hardware and permits a checkpoint larger than VRAM");
            var pair=RecipeGpuSelection.Select(recipe,[hardware[1].Pci,hardware[0].Pci],hardware);
            selected.Verify(pair);
            check(Reject(()=>selected.Verify(pair with{Command=["--model","elsewhere"]}))&&Reject(()=>selected.Verify(pair with{Image="mirror.gcr.io/library/alpine:latest"})),"Changing the QEngine allocation preserves trusted image and arguments");
            check(Reject(()=>RecipeGpuSelection.Apply(recipe,"NVIDIA",4))&&Reject(()=>RecipeGpuSelection.Apply(recipe,"CPU",0))&&Reject(()=>ProfilePolicy.ValidateRecipe(recipe with{Hub=null})),"QEngine enforces the model's GPU range and checkpoint requirement");
            var workload=new Workload("fixture","Test",pair,[hardware[1].Pci,hardware[0].Pci],"fixture",ContextTokens:8192);
            var stale=recipe with{Id="old-selection",Hub=new("bpx03/Qwen4-35B-A3B-INT6-DenseINT8-QEngine",revision,"fixture")};
            File.WriteAllText(root+"/catalog-selected/old.json",JsonSerializer.Serialize(stale));
            selected.Verify(pair);
            var oldWorkload=workload with{Recipe=stale,Gpus=[hardware[0].Pci]};
            check(Reject(()=>ProfilePolicy.Validate(new("fixture","Test",1,[oldWorkload]),new("test",hardware,[]))),"A stale QEngine allocation fails at profile validation without blocking other saved selections");
            ProfilePolicy.Validate(new("fixture","Test",1,[workload]),new("test",hardware,[]));
            check(T3Models.IsTextModel(workload)&&ModelContext.Command(workload).SequenceEqual(["--served-name","model","--max-ctx","8192"])&&ModelContext.Command(workload with{ContextTokens=null}).SequenceEqual(["--served-name","model"]),"QEngine text endpoints support automatic and explicit serving contexts");
            var gpu=ModelGpuArguments.For(workload,hardware);
            check(gpu.Contains("CUDA_VISIBLE_DEVICES=GPU-2,GPU-1")&&gpu.Contains("QE_DEVICES=GPU-2,GPU-1")&&gpu.Contains("nvidia.com/gpu=GPU-2")&&!gpu.Contains("nvidia.com/gpu=GPU-3"),"QEngine sees only assigned NVIDIA devices in profile order");

            var denseRecipe=await catalog.Resolve(selection with{Model=dense});
            check(denseRecipe.GpuCount==2&&RecipeGpuSelection.Apply(denseRecipe,"NVIDIA",1).MemoryMiB>hardware[0].MemoryMiB,"QEngine adjusts the per-card minimum when removing a GPU");
            devices=hardware.Take(3).Select(g=>g with{MemoryMiB=8192}).ToArray();
            check((await catalog.Resolve(selection with{Model=dense})).GpuCount==3,"QEngine can use three small cards when two do not fit");
            devices=[hardware[4],hardware[0] with{Problems=["Driver unavailable"]},hardware[1] with{MemoryMiB=4096}];
            check(await Refuses(()=>catalog.Resolve(selection)),"QEngine ignores unhealthy, undersized and non-NVIDIA cards");
            devices=hardware.Select(g=>g with{MemoryMiB=24576}).ToArray();
            Metadata(qwen,flash.Where(f=>f!="layer-31.safetensors").ToArray());
            check(await Refuses(()=>catalog.Resolve(selection)),"QEngine detects a missing intermediate layer before download");
            Metadata(qwen,flash,sha:new string('a',40));
            check(await Refuses(()=>catalog.Resolve(selection)),"QEngine rejects a revision mismatch");
            Metadata(qwen,flash,gated:true);
            check(await Refuses(()=>catalog.Resolve(selection)),"QEngine checks gated access during resolution");
            Metadata(gpt,["config.json","tokenizer.json","model.safetensors.index.json","model-00000-of-00001.safetensors","model-00001-of-00001.safetensors","original/model.bin","metal/model.bin"],true);
            check((await catalog.Options(gpt,"QEngine")).Variants.Single().Bytes==500,"QEngine includes the zero-numbered gpt-oss shard and skips duplicate formats");
            const string shard="UD-IQ2_XXS/deep-00001-of-00002.gguf";
            Metadata(deep,["dspark/dspark.bin","dspark/dspark.json",shard]);
            check(await Refuses(()=>catalog.Resolve(selection with{Model=deep})),"QEngine rejects an incomplete GGUF shard set");
            Metadata(deep,["dspark/dspark.bin","dspark/dspark.json",shard,"UD-IQ2_XXS/deep-00002-of-00002.gguf"]);
            var deepRecipe=await catalog.Resolve(selection with{Model=deep});

            var storage=new DataStorage(root);var credentials=new HuggingFaceCredentials(root);
            string Repository(Recipe r)=>storage.ItemPath(StorageItem.References(r).Single());
            const string future="new-publisher/next-checkpoint",alternate="other-author/alternate-weights";
            var catalogPath=root+"/catalog-cache/"+Canonical.Hash(QEngineCheckpoint.Catalog+"\n")+".cache";
            source.Listing=new{schema=1,models=new object[]{
                new{hfRepo=future,name="Future Family",engine="new-engine",revision,sub="weights/packed",
                    include=new[]{"weights/packed/*","tokenizer.json"},exclude=new[]{"weights/packed/optional/*"},
                    setups=new object[]{new{cards=1,minVramGB=24},new{cards=2,minVramGB=8,enabled=false},new{cards=3,minVramGB=14},new{cards=3,minVramGB=7.5}},
                    command="untrusted",images=new{script="anything"},@with=new[]{new{hfRepo="other/companion"}}},
                new{hfRepo="owner/disabled",enabled=false},new{hfRepo="owner/unsafe",sub="../other"},
                new{hfRepo="owner/flag",include=new[]{"--help"}},new{hfRepo="--help/foo"},new{hfRepo="bad/path/name"},
                new{hfRepo="owner/unpinned",revision="bad!"}},more=new[]{new{hfRepo=alternate}}};
            File.SetLastWriteTimeUtc(catalogPath,DateTime.UtcNow.AddMinutes(-59));
            check((await catalog.Search("future","QEngine")).Length==0&&source.Requests==0,"QEngine reuses a recent listing without a network request");
            File.SetLastWriteTimeUtc(catalogPath,DateTime.UtcNow.AddMinutes(-61));
            check((await catalog.Search("","QEngine")).Select(m=>m.Id).SequenceEqual([future,alternate])&&source.Requests==1,"The next search refreshes the expired listing and accepts new families and variants while excluding unsafe entries");
            check((await catalog.Search("future family","QEngine")).Single().Id==future&&source.Requests==1,"New QEngine models are searchable by the upstream display name");
            Metadata(future,["tokenizer.json","weights/packed/model-00002-of-00002.safetensors"]);
            check(await Refuses(()=>catalog.Options(future,"QEngine")),"A new QEngine family cannot load a partial sharded checkpoint");
            Metadata(future,["tokenizer.json","weights/packed/model-00001-of-00002.safetensors","weights/packed/model-00002-of-00002.safetensors",
                "weights/packed/optional/unused.bin","other/weights.bin"]);
            var futureOptions=await catalog.Options(future,"QEngine");
            check(futureOptions.Variants.Single().Bytes==300&&futureOptions.QEngine?.MemoryByCount is [24576,0,7680],"QEngine uses upstream file filters and per-card memory for each enabled GPU count");
            devices=hardware;
            var discovered=await catalog.Resolve(selection with{Model=future});
            check(discovered.GpuCount==3&&discovered.Hub?.Revision==revision&&discovered.Command.SequenceEqual(["--served-name","model"])&&
                Reject(()=>RecipeGpuSelection.Apply(discovered,"NVIDIA",2)),"QEngine chooses a compatible setup for an unknown engine and ignores upstream commands");
            Metadata(alternate,["config.json","weights.safetensors"],true);
            var alternative=await catalog.Resolve(selection with{Model=alternate});
            check(alternative.GpuCount==1&&alternative.Vendor=="NVIDIA","QEngine accepts a new alternate model with no setup or layout hints");
            source.Listing=null;
            File.SetLastWriteTimeUtc(catalogPath,DateTime.UtcNow.AddHours(-2));
            check((await catalog.Search("future","QEngine")).Single().Id==future&&source.Requests==2,"A failed QEngine refresh keeps the last downloaded listing usable");
            source.Listing=new{schema=1,models=Enumerable.Range(1,105).Select(i=>new{hfRepo="publisher/model-"+i})};
            var expanded=await catalog.Search("","QEngine");
            check(expanded.Length==105&&expanded[^1].Id=="publisher/model-105","New QEngine entries beyond the first hundred appear in the unfiltered picker");
            check(await Refuses(()=>catalog.Resolve(selection with{Model=future})),"A removed QEngine model can no longer be selected as new");

            var repo=Repository(denseRecipe);var snapshot=repo+"/snapshots/"+revision;
            Directory.CreateDirectory(snapshot);Directory.CreateDirectory(repo+"/blobs");
            var downloads=0;
            Task Download()
            {
                downloads++;
                foreach(var name in new[]{"config.json","tokenizer.json","model_mtp.safetensors"})File.WriteAllBytes(snapshot+"/"+name,new byte[100]);
                File.WriteAllBytes(repo+"/blobs/weights",new byte[100]);
                File.CreateSymbolicLink(snapshot+"/model.safetensors","../../blobs/weights");
                return Task.CompletedTask;
            }
            await QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,Download);
            var local=await QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,Download);
            check(downloads==1&&local.Length==0,"QEngine reuses a complete shared Hub snapshot offline, including relative links to blobs");
            File.WriteAllBytes(repo+"/blobs/weights",new byte[50]);
            check(await Refuses(()=>QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,()=>Task.CompletedTask)),"QEngine checks for partial downloads even when the downloader exited successfully");
            File.Delete(snapshot+"/model.safetensors");
            File.CreateSymbolicLink(snapshot+"/model.safetensors","../../snapshots/"+revision+"/config.json");
            check(await Refuses(()=>QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,()=>Task.CompletedTask)),"QEngine does not accept a snapshot link outside the repository's blob store");

            // The Hub's Xet cache uses a repository link and then a second,
            // relative link into a two-character shard of the shared store.
            var hash="ab"+new string('1',62);
            var store=storage.HuggingFacePath+"/hub/blobs";
            var shared=store+"/ab/"+hash;
            var blob=repo+"/blobs/"+new string('e',64);
            var link="../../blobs/ab/"+hash;
            Directory.CreateDirectory(store+"/ab");
            foreach(var name in new[]{"model.safetensors","model_mtp.safetensors"})
            {
                File.Delete(snapshot+"/"+name);
                File.CreateSymbolicLink(snapshot+"/"+name,"../../blobs/"+Path.GetFileName(blob));
            }
            File.CreateSymbolicLink(blob,link);
            Task<string[]> Cached()=>QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,()=>Task.CompletedTask);
            check(await Refuses(Cached),"QEngine rejects a missing shared Xet file");
            File.WriteAllBytes(shared,new byte[50]);
            check(await Refuses(Cached),"QEngine validates the size of the shared file behind both links");
            File.WriteAllBytes(shared,new byte[100]);
            var other=store+"/ab/ab"+new string('2',62);
            File.WriteAllBytes(other,new byte[100]);
            var sharedVolumes=await QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,root,Download);
            var sharedServer=QEngineRuntime.ServerArguments(workload with{Recipe=denseRecipe},storage,sharedVolumes);
            var volume=shared+":/app/blobs/ab/"+hash+":ro";
            check(downloads==1&&sharedVolumes.SequenceEqual([volume])&&sharedServer.Contains(volume)&&
                sharedServer.Contains(repo+":/app/models:ro")&&sharedServer.Count(a=>a.StartsWith(store,StringComparison.Ordinal))==1,
                "QEngine reuses a two-link Xet download offline and exposes only the selected shared file once and read-only");
            Directory.CreateDirectory(snapshot+"/extra");
            File.CreateSymbolicLink(snapshot+"/extra/other.bin","../../../blobs/extra");
            File.CreateSymbolicLink(repo+"/blobs/extra","../../blobs/ab/"+Path.GetFileName(other));
            var noMetadata=root+"/no-metadata";
            var mounted=await QEngineRuntime.EnsureCheckpoint(denseRecipe,storage,noMetadata,()=>Task.CompletedTask);
            check(mounted.Length==2&&mounted.Contains(volume),"QEngine discovers nested shared files after the metadata cache is cleared");
            var filtered=denseRecipe with{Hub=denseRecipe.Hub! with{QEngine=denseRecipe.Hub!.QEngine! with{Exclude=["extra/*"]}}};
            var selectedVolumes=await QEngineRuntime.EnsureCheckpoint(filtered,storage,noMetadata,()=>Task.CompletedTask);
            check(selectedVolumes.SequenceEqual([volume]),"QEngine excludes unselected shared files even without cached metadata");
            foreach(var (reason,bad) in new[]{("absolute path",shared),("wrong prefix","../../blobs/ef/"+hash),
                ("traversal","../../blobs/ab/../ab/"+hash),("unrelated folder","../../other/ab/"+hash)})
            {
                File.Delete(blob);File.CreateSymbolicLink(blob,bad);
                check(await Refuses(Cached),"QEngine rejects a shared blob link with an invalid target ("+reason+")");
            }
            File.Delete(blob);File.CreateSymbolicLink(blob,link);
            File.Delete(shared);File.CreateSymbolicLink(shared,Path.GetFileName(other));
            check(await Refuses(Cached),"QEngine rejects a third symlink even when it leads to a file of the expected size");
            File.Delete(shared);File.WriteAllBytes(shared,new byte[100]);
            Directory.Move(store+"/ab",store+"/redirected");
            Directory.CreateSymbolicLink(store+"/ab","redirected");
            check(await Refuses(Cached),"A symlink cannot redirect the shared blob directory");

            const string token="hf_exampleOnly123";credentials.Save(token);
            var download=QEngineRuntime.DownloadArguments(recipe,"image-id",storage,credentials);
            check(download.TakeLast(8).SequenceEqual(["hf","image-id","download",qwen,"--revision",revision,"--exclude","qengine-assets/*"])&&download.Contains("HF_TOKEN_PATH=/run/secrets/huggingface-token")&&!string.Join(' ',download).Contains(token),"QEngine downloads the selected revision using a mounted credential and the resolved image");
            check(Reject(()=>QEngineRuntime.ServerArguments(workload,storage)),"QEngine refuses to launch with a missing snapshot");
            Directory.CreateDirectory(Repository(recipe)+"/snapshots/"+revision);
            var server=QEngineRuntime.ServerArguments(workload,storage);
            check(server.Contains(Repository(recipe)+":/app/models:ro")&&server.Contains("QE_MODEL=/app/models/snapshots/"+revision)&&server.Contains("xur-cache-fixture:/root/.cache/qengine:Z")&&!server.Any(a=>a.Contains("HF_TOKEN")||a.Contains("secrets")),"QEngine serves the read-only repository with a persistent tuning cache and no Hub credential");
            Directory.CreateDirectory(Repository(deepRecipe)+"/snapshots/"+revision+"/UD-IQ2_XXS");
            var deepServer=QEngineRuntime.ServerArguments(workload with{Recipe=RecipeGpuSelection.Apply(deepRecipe,"NVIDIA",2)},storage);
            check(deepServer.Contains("DSV4_NC=2")&&deepServer.Contains("QE_MODEL=/app/models/snapshots/"+revision+"/UD-IQ2_XXS"),"QEngine maps DeepSeek's nested GGUF directory and explicit card count");
            Directory.Delete(root+"/catalog-cache",true);
            selected.Verify(JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(pair))!);
            check(selected.Recipes.Any(r=>r.Id==recipe.Id),"Saved QEngine recipes reopen without the remote catalog");
            var restored=selected.Recipes.Single(r=>r.Id==discovered.Id);
            var changed=restored with{Hub=restored.Hub! with{QEngine=restored.Hub.QEngine! with{Subdirectory="different"}}};
            check(Reject(()=>selected.Verify(changed))&&(workload with{Recipe=restored}).Fingerprint!=(workload with{Recipe=changed}).Fingerprint,"Saved QEngine download settings are verified and participate in workload identity");
            var single=RecipeGpuSelection.Apply(restored,"NVIDIA",1);
            selected.Verify(single);
            var restoredWorkload=workload with{Recipe=single,Gpus=[hardware[0].Pci]};
            ProfilePolicy.Validate(new("fixture","Test",1,[restoredWorkload]),new("test",[hardware[0] with{MemoryMiB=24576}],[]));
            Directory.CreateDirectory(Repository(single)+"/snapshots/"+revision+"/weights/packed");
            var futureArgs=QEngineRuntime.DownloadArguments(single,"image-id",storage,credentials);
            check(futureArgs.TakeLast(10).SequenceEqual(["download",future,"--revision",revision,"--include","weights/packed/*","--include","tokenizer.json","--exclude","weights/packed/optional/*"])&&
                QEngineRuntime.ServerArguments(restoredWorkload,storage).Contains("QE_MODEL=/app/models/snapshots/"+revision+"/weights/packed"),"New QEngine models retain their GPU options, file filters and launch directory after catalog eviction");
        }
        finally{Directory.Delete(root,true);}
    }
}
