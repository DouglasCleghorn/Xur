using System.Runtime.InteropServices;
using System.Text;
using Xur.Domain;

namespace Xur.Agent;

internal static partial class CudaProbe
{
    const int Words = 1024 * 1024 / sizeof(uint);
    sealed class Card(string pci) : IDisposable
    {
        public readonly string Pci = pci;
        public int Device;
        public nint Context, Copy;
        public ulong Buffer;
        public string? Error;

        public void Open()
        {
            Require(cuDeviceGetByPCIBusId(out Device, Pci));
            Require(cuCtxCreate_v2(out Context, 0, Device));
            Require(cuMemAlloc_v2(out Buffer, Words * sizeof(uint)));
        }

        public void Select() => Require(cuCtxSetCurrent(Context));

        public void Dispose()
        {
            // Context destruction also releases all its allocations and modules.
            if (Context != 0) cuCtxDestroy_v2(Context);
        }
    }

    public static GpuMeasurements Measure(string[] addresses)
    {
        var cards = addresses.Select(a => new Card(a)).ToArray();
        var unlock = new List<GpuUnlockCheck>();
        var peers = new List<GpuPeerCheck>();
        try
        {
            string? error = null;
            try { Require(cuInit(0)); }
            catch (CudaError ex) { error = ex.Message; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                error = "The CUDA driver is unavailable. Check the installed NVIDIA driver.";
            }
            foreach (var card in cards)
            {
                card.Error = error;
                if (card.Error == null)
                    try { card.Open(); }
                    catch (CudaError ex) { card.Error = ex.Message; }

                if (card.Error != null)
                    unlock.Add(new(card.Pci, GpuCheckState.Inconclusive, card.Error));
                else
                    try { unlock.Add(CheckUnlock(card)); }
                    catch (CudaError ex) { unlock.Add(new(card.Pci, GpuCheckState.Inconclusive, ex.Message)); }
            }

            foreach (var from in cards)
                foreach (var to in cards)
                    if (from != to) peers.Add(CheckPeer(from, to));
            return new(DateTimeOffset.UtcNow, [.. peers], [.. unlock]);
        }
        finally
        {
            foreach (var card in cards) card.Dispose();
        }
    }

    // The kernel always executes on "from". A host-staged copy or a successful
    // capability query cannot demonstrate direct access to a peer's pointer.
    static GpuPeerCheck CheckPeer(Card from, Card to)
    {
        GpuPeerCheck Result(GpuCheckState state, string detail) => new(from.Pci, to.Pci, state, detail);
        if ((from.Error ?? to.Error) is {} error) return Result(GpuCheckState.Inconclusive, error);
        try
        {
            Require(cuDeviceCanAccessPeer(out var access, from.Device, to.Device));
            if (access == 0) return Result(GpuCheckState.Unsupported, "CUDA does not allow direct access in this direction.");
            from.Select();
            if (from.Copy == 0) from.Copy = Load(CopyPtx, "peer_copy");
            Require(cuCtxEnablePeerAccess(to.Context, 0));
            try
            {
                var pattern = new uint[Words];
                var readback = new uint[Words];
                var random = new Random(42);
                foreach (bool read in new[] { true, false })
                {
                    var source = read ? to : from;
                    var destination = read ? from : to;
                    for (int pass = 0; pass < 4; pass++)
                    {
                        random.NextBytes(MemoryMarshal.AsBytes(pattern.AsSpan()));
                        source.Select();
                        Require(cuMemcpyHtoD_v2(source.Buffer, pattern, Words * sizeof(uint)));
                        Require(cuCtxSynchronize());
                        destination.Select();
                        Require(cuMemsetD32_v2(destination.Buffer, 0, Words));
                        Require(cuCtxSynchronize());
                        from.Select();
                        Launch(from.Copy, Words / 256, 256, destination.Buffer, source.Buffer);
                        destination.Select();
                        Require(cuMemcpyDtoH_v2(readback, destination.Buffer, Words * sizeof(uint)));
                        if (!pattern.AsSpan().SequenceEqual(readback))
                            return Result(GpuCheckState.Failed, read ? "Direct read returned incorrect data." : "Direct write returned incorrect data.");
                    }
                }
                return Result(GpuCheckState.Passed, "Direct reads and writes matched all four 1 MiB patterns.");
            }
            finally
            {
                from.Select();
                Require(cuCtxDisablePeerAccess(to.Context));
            }
        }
        catch (CudaError ex) { return Result(GpuCheckState.Inconclusive, ex.Message); }
    }

    const string CopyPtx = """
        .version 7.0
        .target sm_52
        .address_size 64
        .visible .entry peer_copy(.param .u64 dst, .param .u64 src)
        {
            .reg .b32 r<4>;
            .reg .b64 ptr<3>;
            ld.param.u64 ptr0, [dst];
            ld.param.u64 ptr1, [src];
            mov.u32 r0, %ctaid.x;
            mov.u32 r1, %tid.x;
            mad.lo.u32 r2, r0, 256, r1;
            mul.wide.u32 ptr2, r2, 4;
            add.u64 ptr0, ptr0, ptr2;
            add.u64 ptr1, ptr1, ptr2;
            ld.global.u32 r3, [ptr1];
            st.global.u32 [ptr0], r3;
            ret;
        }
        """;
}
