using System.Text;
using Xur.Domain;

namespace Xur.Agent;

internal static partial class CudaProbe
{
    const int Threads = 512, Blocks = 8, Loops = 128, Unroll = 32, Chains = 4;
    const int FloatsPerThread = 4 * Chains;
    const int ClockWords = Blocks * 2;
    const int TensorWords = ClockWords + Blocks * Threads * FloatsPerThread;
    const double BlockOperations = (Threads / 32) * 2d * 16 * 8 * 16 * Loops * Unroll;
    const float Expected = 16 * Loops * Unroll / Chains;

    static GpuUnlockCheck CheckUnlock(Card card)
    {
        var name = new StringBuilder(256);
        Require(cuDeviceGetName(name, name.Capacity, card.Device));
        Require(cuDeviceGetAttribute(out var major, 75, card.Device));
        Require(cuDeviceGetAttribute(out var minor, 76, card.Device));
        if (!Supported(name.ToString(), major, minor))
            return new(card.Pci, GpuCheckState.Unsupported, "No BF16 reference for this model. This test covers GeForce RTX 30 and 40 series.");

        var kernel = Load(TensorPtx(), "tensor_rate");
        var words = new uint[TensorWords];
        var rates = new List<double>();
        // Each operand register holds two BF16 ones. Every accumulator in
        // every lane has an exact result, independent of boost clocks.
        const ulong ones = 0x3f803f803f803f80;
        for (int trial = 0; trial < 5; trial++)
        {
            Require(cuMemsetD32_v2(card.Buffer, 0, TensorWords));
            Launch(kernel, Blocks, Threads, card.Buffer, ones, ones, ones);
            Require(cuMemcpyDtoH_v2(words, card.Buffer, TensorWords * sizeof(uint)));
            if (words.AsSpan(ClockWords).ContainsAnyExcept(BitConverter.SingleToUInt32Bits(Expected)))
                return new(card.Pci, GpuCheckState.Failed, "The tensor calculation returned incorrect values.");
            for (int block = 0; block < Blocks; block++)
            {
                var cycles = words[2 * block] | (ulong)words[2 * block + 1] << 32;
                if (cycles == 0) return new(card.Pci, GpuCheckState.Inconclusive, "No valid GPU clock measurement.");
                rates.Add(BlockOperations / cycles);
            }
        }
        return Classify(card.Pci, rates);
    }

    internal static bool Supported(string model, int major, int minor) =>
        (major, minor) switch
        {
            (8, 6) => model.StartsWith("NVIDIA GeForce RTX 30", StringComparison.Ordinal),
            (8, 9) => model.StartsWith("NVIDIA GeForce RTX 40", StringComparison.Ordinal),
            _ => false
        };

    // Dense BF16 with FP32 accumulation on consumer GA10x / AD10x has a
    // stock ceiling of 512 operations per SM cycle. Require a margin above
    // it and reject impossible timings above the full 1024 rate. Contention
    // can lower the result, so a slow measurement never proves a lock.
    internal static GpuUnlockCheck Classify(string pci, List<double> rates)
    {
        if (rates.Count != Blocks * 5 || rates.Any(r => !double.IsFinite(r) || r <= 0 || r > 1024 * 1.02))
            return new(pci, GpuCheckState.Inconclusive, "Invalid GPU clock measurement. Retry when idle.");
        rates.Sort();
        int middle = rates.Count / 2;
        var median = (rates[middle - 1] + rates[middle]) / 2;
        return median > 512 * 1.1
            ? new(pci, GpuCheckState.Passed, "BF16 math verified above the stock limit.", Math.Round(median, 1))
            : new(pci, GpuCheckState.Inconclusive, "Unlock not confirmed. Retry with less GPU activity.", Math.Round(median, 1));
    }

    // One CTA stays on one SM. Barriers bracket all 16 warps so the clock
    // includes the whole block's work. Independent accumulators hide MMA
    // latency. Store all lanes to prevent the JIT discarding any operations.
    static string TensorPtx()
    {
        var math = new StringBuilder();
        for (int i = 0; i < Unroll; i++)
        {
            int n = (i % Chains) * 4;
            string vector = $"{{d{n}, d{n+1}, d{n+2}, d{n+3}}}";
            math.AppendLine($"mma.sync.aligned.m16n8k16.row.col.f32.bf16.bf16.f32 {vector}, {{a0,a1,a2,a3}}, {{b0,b1}}, {vector};");
        }
        var initialize = new StringBuilder();
        var store = new StringBuilder();
        for (int i = 0; i < FloatsPerThread; i++)
        {
            initialize.AppendLine($"mov.f32 d{i}, 0f00000000;");
            store.AppendLine($"st.global.f32 [dst+{ClockWords * 4 + i * 4}], d{i};");
        }
        return $$"""
            .version 7.0
            .target sm_80
            .address_size 64
            .visible .entry tensor_rate(.param .u64 output, .param .u64 x, .param .u64 y, .param .u64 z)
            {
                .reg .pred more, first;
                .reg .b32 a<4>, b<2>, tid, block, index, count;
                .reg .b64 buf, tmp, dst, start, stop;
                .reg .f32 d<{{FloatsPerThread}}>;
                ld.param.u64 buf, [output];
                ld.param.u64 tmp, [x];
                mov.b64 {a0,a1}, tmp;
                ld.param.u64 tmp, [y];
                mov.b64 {a2,a3}, tmp;
                ld.param.u64 tmp, [z];
                mov.b64 {b0,b1}, tmp;
                mov.u32 count, {{Loops}};
                mov.u32 tid, %tid.x;
                mov.u32 block, %ctaid.x;
                {{initialize}}
                bar.sync 0;
                mov.u64 start, %clock64;
                bar.sync 0;
            repeat_mma:
                {{math}}
                sub.u32 count, count, 1;
                setp.ne.u32 more, count, 0;
                @more bra.uni repeat_mma;
                bar.sync 0;
                mov.u64 stop, %clock64;
                sub.u64 tmp, stop, start;
                mul.wide.u32 dst, block, 8;
                add.u64 dst, buf, dst;
                setp.eq.u32 first, tid, 0;
                @first st.global.u64 [dst], tmp;
                mad.lo.u32 index, block, {{Threads}}, tid;
                mul.wide.u32 tmp, index, {{FloatsPerThread * 4}};
                add.u64 dst, buf, tmp;
                {{store}}
                ret;
            }
            """;
    }
}
