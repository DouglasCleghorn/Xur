using System.Runtime.InteropServices;

namespace Xur.Agent;

internal static class SysfsPaths
{
    // Resolve every path component in filesystem order. A relative device link
    // beneath /sys/class/drm/cardN must be evaluated after cardN's own symlink.
    public static string Resolve(string path)
    {
        var resolved=RealPath(path,IntPtr.Zero);
        if(resolved==IntPtr.Zero)return "";
        try{return Marshal.PtrToStringUTF8(resolved)??"";}
        finally{Free(resolved);}
    }
    [DllImport("libc",EntryPoint="realpath",SetLastError=true)]
    private static extern IntPtr InteropRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path,IntPtr buffer);
    static IntPtr RealPath(string path,IntPtr buffer)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.realpath"); return InteropRealPath(path, buffer); }
    [DllImport("libc",EntryPoint="free")]
    private static extern void InteropFree(IntPtr buffer);
    static void Free(IntPtr buffer)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.free"); InteropFree(buffer); }
}
