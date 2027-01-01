using System.Runtime.InteropServices;
using System.Text;

namespace Xur.Agent;

internal static partial class CudaProbe
{
    // Linux CUDA driver ABI. PTX is compiled by the installed driver. No
    // additional toolkit, framework, vendor libraries or downloaded binaries.
    const string Library = "libcuda.so.1";
    [DllImport(Library)] static extern int cuInit(uint flags);
    [DllImport(Library)] static extern int cuDeviceGetByPCIBusId(out int device, string pci);
    [DllImport(Library)] static extern int cuDeviceGetName(StringBuilder name, int length, int device);
    [DllImport(Library)] static extern int cuDeviceGetAttribute(out int value, int attribute, int device);
    [DllImport(Library)] static extern int cuDeviceCanAccessPeer(out int access, int device, int peer);
    [DllImport(Library)] static extern int cuCtxCreate_v2(out nint context, uint flags, int device);
    [DllImport(Library)] static extern int cuCtxSetCurrent(nint context);
    [DllImport(Library)] static extern int cuCtxEnablePeerAccess(nint peer, uint flags);
    [DllImport(Library)] static extern int cuCtxDisablePeerAccess(nint peer);
    [DllImport(Library)] static extern int cuCtxSynchronize();
    [DllImport(Library)] static extern int cuCtxDestroy_v2(nint context);
    [DllImport(Library)] static extern int cuMemAlloc_v2(out ulong pointer, nuint bytes);
    [DllImport(Library)] static extern int cuMemcpyHtoD_v2(ulong target, [In] uint[] source, nuint bytes);
    [DllImport(Library)] static extern int cuMemcpyDtoH_v2([Out] uint[] target, ulong source, nuint bytes);
    [DllImport(Library)] static extern int cuMemsetD32_v2(ulong target, uint value, nuint count);
    [DllImport(Library)] static extern int cuModuleLoadData(out nint module, string ptx);
    [DllImport(Library)] static extern int cuModuleGetFunction(out nint function, nint module, string name);
    [DllImport(Library)] static extern int cuLaunchKernel(nint function, uint gx, uint gy, uint gz,
        uint bx, uint by, uint bz, uint shared, nint stream, [In] nint[] arguments, nint extra);

    sealed class CudaError(int code) : Exception(code switch
    {
        2 => "Not enough free GPU memory. Free some VRAM or unload the active profile, then run the checks again.",
        46 or 54 or 216 => "The GPU is busy or unavailable. Retry when idle.",
        100 or 101 => "CUDA could not open this GPU. Check the driver and device assignment.",
        209 or 222 => "The driver cannot compile this test on this GPU.",
        217 => "The driver rejected direct peer access.",
        711 => "The GPU has no free peer connections. Retry when idle.",
        _ => $"CUDA error {code}. Check the NVIDIA driver and retry."
    });

    static void Require(int status)
    {
        if (status != 0) throw new CudaError(status);
    }

    static nint Load(string ptx, string name)
    {
        Require(cuModuleLoadData(out var module, ptx));
        Require(cuModuleGetFunction(out var function, module, name));
        return function;
    }

    static void Launch(nint function, uint blocks, uint threads, params ulong[] parameters)
    {
        // CUDA takes a pointer to each argument, not an array of its values.
        var pin = GCHandle.Alloc(parameters, GCHandleType.Pinned);
        try
        {
            var args = new nint[parameters.Length];
            for (int i = 0; i < args.Length; i++)
                args[i] = pin.AddrOfPinnedObject() + i * sizeof(ulong);
            Require(cuLaunchKernel(function, blocks, 1, 1, threads, 1, 1, 0, 0, args, 0));
        }
        finally { pin.Free(); }
        Require(cuCtxSynchronize());
    }
}
