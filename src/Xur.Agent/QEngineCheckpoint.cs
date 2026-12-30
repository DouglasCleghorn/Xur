using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;

namespace Xur.Agent;

internal static class QEngineCheckpoint
{
    public const string Catalog="https://raw.githubusercontent.com/bpx03/QEngine/main/tools/setup/models.json";

    public record Entry(string Repository,string Name,string? Revision,QEngineModel Model);
    static string? Field(JsonElement item,string key)=>item.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;

    // Only the top-level models and alternate versions are runnable entries.
    // Ignore companion downloads, scripts, commands and other setup fields.
    public static IEnumerable<Entry> Read(JsonElement catalog)
    {
        if(!catalog.TryGetProperty("schema",out var schema)||schema.ValueKind!=JsonValueKind.Number||!schema.TryGetInt32(out var version)||version!=1||
            !catalog.TryGetProperty("models",out var models)||models.ValueKind!=JsonValueKind.Array)
            throw new InvalidOperationException("The upstream QEngine catalog format is unsupported.");
        var entries=models.EnumerateArray().AsEnumerable();
        if(catalog.TryGetProperty("more",out var more)&&more.ValueKind==JsonValueKind.Array)entries=entries.Concat(more.EnumerateArray());
        foreach(var item in entries)
        {
            if(item.ValueKind!=JsonValueKind.Object||item.TryGetProperty("enabled",out var enabled)&&enabled.ValueKind==JsonValueKind.False)continue;
            var repo=Field(item,"hfRepo");
            if(repo==null||!Regex.IsMatch(repo,@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,95}/[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,95}\z"))continue;
            var revision=Field(item,"revision");
            if(item.TryGetProperty("revision",out var rev)&&rev.ValueKind!=JsonValueKind.Null&&
                (revision==null||!Regex.IsMatch(revision,@"\A[0-9a-f]{40}\z")))continue;
            var model=QEngineModel.LinuxProfile(repo)??FromSetups(item);
            if(model==null)continue;
            var sub=model.Subdirectory;
            if(item.TryGetProperty("sub",out var folder)&&folder.ValueKind!=JsonValueKind.Null)
            {
                sub=Field(item,"sub");
                if(sub==null||!QEngineModel.SafePath(sub))continue;
            }
            var include=Patterns(item,"include",model.Include);
            var exclude=Patterns(item,"exclude",model.Exclude);
            if(include==null||exclude==null||include.Length+exclude.Length>128)continue;
            var name=Field(item,"name");
            var label=string.IsNullOrWhiteSpace(name)||name.Length>120||name.Any(char.IsControl)||repo.Contains(name,StringComparison.OrdinalIgnoreCase)
                ?repo:name+" · "+repo;
            yield return new(repo,label,revision,model with{Subdirectory=sub,Include=include,Exclude=exclude});
        }
    }

    static QEngineModel? FromSetups(JsonElement item)
    {
        // Some variants have no suggested configurations. Let QEngine fit
        // their weights to the assigned NVIDIA cards, host memory and storage.
        if(!item.TryGetProperty("setups",out var setups)||setups.ValueKind==JsonValueKind.Null||
            setups.ValueKind==JsonValueKind.Array&&setups.GetArrayLength()==0)
            return new("auto",1,Enumerable.Repeat(1L,16).ToArray());
        if(setups.ValueKind!=JsonValueKind.Array)return null;
        var memory=new long[16];int preferred=0,max=0;
        foreach(var setup in setups.EnumerateArray())
        {
            if(setup.ValueKind!=JsonValueKind.Object||setup.TryGetProperty("enabled",out var enabled)&&enabled.ValueKind==JsonValueKind.False||
                !setup.TryGetProperty("cards",out var cards)||cards.ValueKind!=JsonValueKind.Number||!cards.TryGetInt32(out var count)||count is <1 or >16)continue;
            double gb=0;
            if(setup.TryGetProperty("minVramGB",out var minimum)&&(minimum.ValueKind!=JsonValueKind.Number||
                !minimum.TryGetDouble(out gb)||gb is <0 or >1048576))continue;
            var mib=Math.Max(1,(long)Math.Ceiling(gb*1024));
            if(preferred==0)preferred=count;
            max=Math.Max(max,count);
            if(memory[count-1]==0||memory[count-1]>mib)memory[count-1]=mib;
        }
        return preferred==0?null:new("auto",preferred,memory[..max]);
    }

    static string[]? Patterns(JsonElement item,string key,string[] defaults)
    {
        if(!item.TryGetProperty(key,out var list)||list.ValueKind==JsonValueKind.Null)return defaults;
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>128)return null;
        var result=new List<string>();
        foreach(var pattern in list.EnumerateArray())
        {
            if(pattern.ValueKind!=JsonValueKind.String)return null;
            var value=pattern.GetString()!;
            if(value.EndsWith('/'))value+="*";
            if(!QEngineModel.SafePath(value,true))return null;
            result.Add(value);
        }
        return result.ToArray();
    }

    public static bool Selected(QEngineModel model,string file)
    {
        bool Matches(string pattern)=>FileSystemName.MatchesSimpleExpression(pattern,file,ignoreCase:false);
        return (model.Include.Length==0||model.Include.Any(Matches))&&!model.Exclude.Any(Matches);
    }

    public static Dictionary<string,long> Files(QEngineModel model,string repository,string revision,JsonElement metadata)
    {
        if(Field(metadata,"id")!=repository||Field(metadata,"sha")!=revision||!metadata.TryGetProperty("siblings",out var siblings))
            throw new InvalidOperationException("The QEngine checkpoint does not match the selected repository revision.");
        var files=new Dictionary<string,long>(StringComparer.Ordinal);
        var prefix=model.Subdirectory==null?"":model.Subdirectory+"/";
        bool hasWeights=false;
        long bytes=0;
        foreach(var item in siblings.EnumerateArray())
        {
            var file=Field(item,"rfilename")??throw new InvalidOperationException("Missing QEngine checkpoint file name.");
            if(!Selected(model,file))continue;
            if(file.Split('/').Any(part=>part is "" or "." or "..")||file.Contains('\\')||file.Any(char.IsControl)||files.ContainsKey(file))
                throw new InvalidOperationException("Invalid QEngine checkpoint file path.");
            if(!item.TryGetProperty("size",out var size)||size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out var n)||n<=0||n>long.MaxValue-bytes)
                throw new InvalidOperationException("Invalid QEngine checkpoint file size for "+file+".");
            if(file.StartsWith(prefix,StringComparison.Ordinal)&&(Path.GetExtension(file) is ".safetensors" or ".gguf" or ".bin" or ".pt" or ".pth"||
                item.TryGetProperty("lfs",out var lfs)&&lfs.ValueKind==JsonValueKind.Object))hasWeights=true;
            files.Add(file,n);bytes+=n;
        }
        if(!hasWeights)throw new InvalidOperationException("The selected QEngine checkpoint has no model weights in its model directory.");
        void Require(params string[] names)
        {
            foreach(var name in names)if(!files.ContainsKey(name))throw new InvalidOperationException("The QEngine checkpoint is missing "+name+".");
        }
        void Shards(string start,string extension,bool required=true)
        {
            var sets=new HashSet<(string Stem,string Suffix)>();
            foreach(var file in files.Keys)
            {
                if(!file.StartsWith(start,StringComparison.Ordinal)||!file.EndsWith(extension,StringComparison.Ordinal))continue;
                var match=Regex.Match(file,@"\A(.+)-[0-9]{5}-of-([0-9]{5})(\.[^/]+)\z");
                if(!match.Success)continue;
                var stem=match.Groups[1].Value+"-";
                var suffix="-of-"+match.Groups[2].Value+match.Groups[3].Value;
                if(!sets.Add((stem,suffix)))continue;
                var count=int.Parse(match.Groups[2].Value);
                if(count<1||count>files.Count)throw new InvalidOperationException("Invalid QEngine shard count.");
                // A few formats number from zero. The gpt-oss checkpoint also
                // includes its final shard at the advertised count.
                var first=model.Layout=="gpt-oss"||files.ContainsKey(stem+"00000"+suffix)?0:1;
                var last=first==0&&model.Layout!="gpt-oss"?count-1:count;
                for(int i=first;i<=last;i++)Require($"{stem}{i:00000}{suffix}");
            }
            if(required&&sets.Count==0)throw new InvalidOperationException("Incomplete QEngine checkpoint shards.");
        }
        if(model.Layout is not ("auto" or "mistral" or "deepseek"))Require("config.json","tokenizer.json");
        switch(model.Layout)
        {
            case "auto":
                // The image identifies new architectures. Check the integrity
                // of standard shard sets without assuming a family or tokenizer.
                Shards(prefix,"",required:false);
                break;
            case "qwen4" or "flash":
                Require("base.safetensors","mtp.safetensors","mtp-int4.safetensors","ngram_int8.safetensors");
                for(int i=0;i<(model.Layout=="qwen4"?40:48);i++)
                {
                    Require($"layer-{i:00}.safetensors");
                    if(model.Layout=="qwen4")Require($"experts-{i:00}.safetensors");
                }
                break;
            case "27b":Require("model.safetensors","model_mtp.safetensors");break;
            case "glm":
                Require("model.safetensors.index.json","model-dense-01-of-02.safetensors","model-dense-02-of-02.safetensors","model_extra_conv.safetensors","model_extra_tensors.safetensors");
                for(int i=3;i<=44;i++)Require($"q_g4_experts-{i:00}.safetensors");
                break;
            case "deepseek":
                Require("dspark/dspark.bin","dspark/dspark.json");
                Shards(prefix,".gguf");
                break;
            case "mistral":
                Require("params.json","tekken.json","consolidated.safetensors.index.json");
                Shards("consolidated-",".safetensors");
                break;
            default:
                Require("model.safetensors.index.json");
                Shards("model-",".safetensors");
                break;
        }
        return files;
    }
}
