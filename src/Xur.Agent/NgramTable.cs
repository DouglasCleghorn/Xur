using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xur.Agent;

internal static class NgramTable
{
    public const int MaxHeaderBytes=8*1024*1024;

    public static bool Supported(JsonElement config)
    {
        if(!config.TryGetProperty("architectures",out var architectures)||architectures.ValueKind!=JsonValueKind.Array||
            !architectures.EnumerateArray().Any(a=>a.ValueKind==JsonValueKind.String && a.GetString() is
                "Qwen4MoeForConditionalGeneration" or "Qwen4ExpForConditionalGeneration" or "Qwen4ExpForCausalLM"))return false;
        var text=config.TryGetProperty("text_config",out var nested)&&nested.ValueKind==JsonValueKind.Object?nested:config;
        return text.TryGetProperty("ple_layer_ids",out var layers)&&layers.ValueKind==JsonValueKind.Array&&layers.GetArrayLength()>0;
    }

    // Safetensors starts with a little-endian uint64 followed by a UTF-8 JSON header.
    public static async Task<string> ReadHeader(Stream stream,CancellationToken token)
    {
        var prefix=new byte[8];
        try
        {
            await stream.ReadExactlyAsync(prefix,token);
            var length=BinaryPrimitives.ReadUInt64LittleEndian(prefix);
            if(length is 0 or >MaxHeaderBytes)throw new InvalidOperationException("Invalid or oversized Safetensors header for the n-gram table.");
            var header=new byte[(int)length];
            await stream.ReadExactlyAsync(header,token);
            return Encoding.UTF8.GetString(header);
        }
        catch(EndOfStreamException){throw new InvalidOperationException("The Safetensors n-gram table header is incomplete.");}
    }

    static bool TableWeight(string name)=>Regex.IsMatch(name,@"(?:^|\.)ple_embedding\.ngram_embedding\.(?:shard_[0-9]+\.(?:weight|weight_scale)|weight)\z");

    public static async Task<long> Measure(CheckpointWeights weights,Func<string,Task<string>> readHeader)
    {
        var indexed=weights.RootIndex?.GetProperty("weight_map").EnumerateObject().Where(p=>TableWeight(p.Name))
            .ToLookup(p=>p.Value.GetString()!,p=>p.Name,StringComparer.Ordinal);
        var files=weights.RootFiles.Where(f=>indexed==null||indexed.Contains(f.Key));
        async Task<long> MeasureFile(KeyValuePair<string,long> file)
        {
            var header=await readHeader(file.Key);
            using var document=JsonDocument.Parse(header);
            var root=document.RootElement;
            var names=indexed?[file.Key]??root.EnumerateObject().Select(p=>p.Name).Where(TableWeight);
            long payload=file.Value-8-Encoding.UTF8.GetByteCount(header);
            var ranges=new List<(long Start,long End)>();
            foreach(var name in names)
            {
                if(!root.TryGetProperty(name,out var tensor)||!tensor.TryGetProperty("data_offsets",out var offsets)||
                    offsets.ValueKind!=JsonValueKind.Array||offsets.GetArrayLength()!=2||!offsets[0].TryGetInt64(out var start)||
                    !offsets[1].TryGetInt64(out var end)||start<0||end<=start||end>payload)
                    throw new InvalidOperationException("Invalid n-gram tensor offsets in "+file.Key+".");
                ranges.Add((start,end));
            }
            long previous=0,bytes=0;
            foreach(var range in ranges.OrderBy(r=>r.Start))
            {
                if(range.Start<previous)throw new InvalidOperationException("Overlapping n-gram tensors in "+file.Key+".");
                bytes+=range.End-range.Start;
                previous=range.End;
            }
            return bytes;
        }
        long total=0;
        foreach(var batch in files.Chunk(4))
            total+=(await Task.WhenAll(batch.Select(MeasureFile))).Sum();
        return total;
    }
}
