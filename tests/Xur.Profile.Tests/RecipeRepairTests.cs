using Xur.Control;
using Xur.Domain;
static class RecipeRepairTests
{
    public static async Task Run(string root,ChildRuntime runtime,IWorkloadGateway gateway,Recipe basis,Action<bool,string> check)
    {
        var old=basis with {Id="old-qwen",Engine="vLLM",Hub=new(ModelLaunchSettings.QwenMtp,new string('a',40),"test"),Command=["serve",ModelLaunchSettings.QwenMtp,"--max-model-len","4096"]};
        var fixedRecipe=ModelLaunchSettings.RepairSaved(old);
        check(fixedRecipe.Command.Contains("--speculative-config") && fixedRecipe.Command.Contains("--max-num-seqs") && fixedRecipe.Command.Contains("auto"),"Old Qwen launch settings and context are automatically repaired");
        check(ModelLaunchSettings.RepairSaved(fixedRecipe)==fixedRecipe && fixedRecipe.Image==old.Image && fixedRecipe.Hub==old.Hub,"Recipe repair is idempotent and retains pinned artifacts");
        var directory=root+"/repair-catalog";Directory.CreateDirectory(directory);
        File.WriteAllText(directory+"/qwen.json",System.Text.Json.JsonSerializer.Serialize(old));
        var catalog=new RecipeCatalog(directory);catalog.Verify(old);catalog.Verify(fixedRecipe);
        var rejected=false;try{catalog.Verify(fixedRecipe with {Image=basis.Image.Replace('a','b')});}catch(InvalidOperationException){rejected=true;}
        check(rejected && catalog.Recipes.Single().Command.SequenceEqual(fixedRecipe.Command),"Catalog exposes repaired defaults without accepting untrusted image changes");
        var workload=new Workload("repair-qwen","Qwen",old,[],"repairqwen");
        using var store=new ProfileStore(root+"/repair-store");
        store.Save(new("repair","Repair",1,[workload]));
        var manager=new ProfileManager(store,runtime,gateway,catalog);
        var preview=await manager.Preview("repair");
        check(preview.Target.Revision==2 && preview.Target.Workloads.Single().Recipe.Command.SequenceEqual(fixedRecipe.Command),"Loading an old saved profile persists its repaired revision before planning");
        check(store.Get<Profile>("revision","repair/1")!.Workloads.Single().Recipe.Command.SequenceEqual(old.Command),"Recipe migration preserves the historical saved revision");
        await manager.Apply(new(preview.Id,preview.Digest));await manager.Wait();
        var unload=await manager.PreviewUnload();await manager.Apply(new(unload.Id,unload.Digest));await manager.Wait();

        // A previous update left a failed Start journal and its real old child.
        var legacy=new Profile("failed-repair","Failed repair",1,[workload]);store.Save(legacy);
        var observed=await runtime.Observe();
        var plan=new ProfilePlan("legacy-plan","",observed.Generation,"empty",legacy,ProfilePolicy.Steps(legacy,observed),DateTimeOffset.UtcNow.AddMinutes(1));
        var before=await runtime.Start(workload);
        store.Put("journal","current",new Journal(plan,observed,0,"Failed","old settings",DateTimeOffset.UtcNow));
        var resumed=new ProfileManager(store,runtime,gateway,catalog);await resumed.Resume();await resumed.Wait();
        var state=await resumed.State();
        check(state.Operation?.Stage=="Complete" && state.Runtime.Instances.Single().Fingerprint!=before.Fingerprint && state.Runtime.Instances.Single().Pid!=before.Pid,"Resume replans and replaces a failed legacy engine with corrected settings");
        check(state.Active?.Workloads.Single().Id==workload.Id && state.Active.Workloads.Single().Recipe.Hub==old.Hub,"Automatic resume repair keeps workload/cache identity and checkpoint revision");
        unload=await resumed.PreviewUnload();await resumed.Apply(new(unload.Id,unload.Digest));await resumed.Wait();

        var previousQwen=fixedRecipe with{Command=fixedRecipe.Command.Select(a=>a=="auto"?"4096":a).ToArray()};
        var text=old with{Id="short",Hub=new("owner/text",new string('a',40),"test"),Command=["serve","owner/text","--max-model-len=2048","--max-num-seqs","16"]};
        File.WriteAllText(directory+"/text.json",System.Text.Json.JsonSerializer.Serialize(text));
        store.Save(new("text","Text",1,[workload with{Recipe=previousQwen,ContextTokens=32768},new Workload("short","Short",text,[],"short")]));
        var migrated=(await resumed.Preview("text")).Target;
        var manual=migrated.Workloads[0];
        check(manual.ContextTokens==32768&&ModelContext.Command(manual).SequenceEqual(ModelContext.Command(workload with{Recipe=previousQwen,ContextTokens=32768})),
            "An earlier Qwen repair upgrades without replacing the user's explicit serving context");
        check(ModelContext.Command(manual with{ContextTokens=null}).SequenceEqual(fixedRecipe.Command)&&
            ModelContext.Command(migrated.Workloads[1]).SequenceEqual(["serve","owner/text","--max-model-len","auto","--max-num-seqs","16"])&&
            (await resumed.Preview("text")).Target.Revision==2,"Clearing an override and loading smaller legacy vLLM limits enable automatic sizing exactly once");

        foreach(var size in new[]{"2.0","2.0-nano"})
        {
            var repository="CohereLabs/cohere-transcribe-"+size+"-vllm";
            var id=size=="2.0"?"transcribe":"nano";
            string[] limit=size=="2.0"?["--max-model-len","4096"]:["--max-model-len=4096"];
            var speech=basis with {Id=id,Engine="vLLM",Hub=new(repository,new string('b',40),"test"),
                Command=["serve",repository,..limit,"--served-model-name","model"]};
            File.WriteAllText(directory+"/"+id+".json",System.Text.Json.JsonSerializer.Serialize(speech));
            var saved=new Workload(id,"Speech",speech,[],id,ContextTokens:1024);
            store.Save(new(id,"Transcribe",1,[saved]));
            var target=(await resumed.Preview(id)).Target;
            var repaired=target.Workloads.Single();
            catalog.Verify(repaired.Recipe);
            check(repaired.Recipe.IsTranscription&&repaired.ContextTokens==null&&ModelContext.Command(repaired).SequenceEqual(["serve",repository,"--served-model-name","model"])&&
                repaired.Recipe.Hub==speech.Hub&&repaired.Recipe.Image==speech.Image&&repaired.Fingerprint!=saved.Fingerprint,
                "Loading Cohere Transcribe "+size+" removes the obsolete recipe limit and saved text override while retaining the checkpoint");
            check(target.Revision==2&&(await resumed.Preview(id)).Target.Revision==2&&store.Get<Profile>("revision",id+"/1")!.Workloads.Single().Fingerprint==saved.Fingerprint,
                "Automatic transcription context repair preserves profile history and runs only once for "+size);
        }
    }
}
