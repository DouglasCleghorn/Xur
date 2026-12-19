using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Xur.IO;

/// <summary>Descriptor-relative Linux access with kernel-enforced symlink and mount boundaries.</summary>
[SupportedOSPlatform("linux")]
public sealed partial class DirectoryTree : IDisposable
{
    const int DirectoryFlag = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlock = 0x800;
    const int AtNoFollow = 0x100, AtEmptyPath = 0x1000, AtStatxForceSync = 0x2000;
    // CIFS can omit STATX_ATIME. Nothing in Metadata consumes access time.
    // Keep every other basic field and the mount identity mandatory.
    const uint RequiredStats = (0x7ff & ~0x20u) | 0x1000;
    public SafeFileHandle Root { get; }
    public Metadata Identity { get; }
    public DirectoryTree(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Root must be an absolute folder path.");
        using var slash = OpenAbsolute("/", DirectoryFlag);
        Root = root == "/" ? Duplicate(slash) : Beneath(slash, string.Join('/', root.Split('/', StringSplitOptions.RemoveEmptyEntries)), true, crossMounts: true);
        try { Identity = Inspect(Root); }
        catch { Root.Dispose(); throw; }
    }
    public static string[] Parts(string path)
    {
        if (path.Length > 4096 || path.StartsWith('/') || path.Contains('\0')) throw new ArgumentException("Invalid path.");
        var parts = path.Length == 0 ? [] : path.Split('/');
        if (parts.Any(p => p is "" or "." or "..")) throw new ArgumentException("Invalid path.");
        // Do not replace unpaired surrogates with another filename during UTF-8 marshaling.
        _ = new UTF8Encoding(false, true).GetBytes(path);
        return parts;
    }
    public SafeFileHandle Open(string path, bool directory = false, int access = 0)
    {
        Parts(path);
        return path.Length == 0 ? Duplicate(Root) : Beneath(Root, path, directory, access: access);
    }
    public static SafeFileHandle Child(SafeFileHandle parent, string name, bool directory = false, int access = 0)
    {
        var parts = Parts(name);
        if (parts.Length != 1) throw new ArgumentException("Invalid child name.");
        return Beneath(parent, name, directory, access: access);
    }
    public (SafeFileHandle Folder, string Name) Parent(string path) => Parent(Root, path);
    public static (SafeFileHandle Folder, string Name) Parent(SafeFileHandle root, string path)
    {
        var parts = Parts(path);
        if (parts.Length == 0) throw new ArgumentException("The root folder cannot be changed.");
        return (parts.Length == 1 ? Duplicate(root) : Beneath(root, string.Join('/', parts[..^1]), true), parts[^1]);
    }
    public bool Within(Metadata metadata) => metadata.DeviceMajor == Identity.DeviceMajor && metadata.DeviceMinor == Identity.DeviceMinor && metadata.Mount == Identity.Mount;
    // With a POSIX access ACL the group mode bits describe the mask. Even
    // a root:root folder can grant write access to a named user or group.
    public bool HasNamedWriter()
    {
        if ((Identity.Mode & (ushort)UnixFileMode.GroupWrite) == 0) return false;
        const string name = "system.posix_acl_access";
        const int noData = 61, notSupported = 95;
        var size = Fgetxattr(Root, name, [], 0);
        if (size < 0 && Marshal.GetLastPInvokeError() is noData or notSupported) return false;
        Check(size, "Could not inspect folder permissions");

        // Linux posix_acl_xattr.h defines a little-endian version followed
        // by eight-byte entries containing a tag, permissions and ID.
        const int header = 4, stride = 8, user = 2, group = 8, write = 2;
        if (size < header + 3 * stride || size > 65536 || (size - header) % stride != 0)
            throw new IOException("Invalid folder access list.");
        var bytes = new byte[(int)size];
        if (Fgetxattr(Root, name, bytes, (nuint)size) != size || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 2)
            throw new IOException("The folder access list changed or could not be read.");
        for (int offset = header; offset < bytes.Length; offset += stride)
        {
            var entry = bytes.AsSpan(offset, stride);
            if ((BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]) & write) == 0) continue;
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            var id = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            if ((tag == user && id != Identity.Uid) || (tag == group && id != Identity.Gid)) return true;
        }
        return false;
    }
    public static Metadata Inspect(SafeFileHandle parent, string name = "", bool forceSync = false)
    {
        if (name.Length != 0) SingleName(name);
        int flags = name.Length == 0 ? AtEmptyPath : AtNoFollow;
        if (forceSync) flags |= AtStatxForceSync;
        Check(Statx(parent, name, flags, RequiredStats, out var metadata), "Item unavailable or changed");
        if ((metadata.Mask & RequiredStats) != RequiredStats) throw new IOException("Required Linux file metadata is unavailable.");
        return metadata;
    }
    public static IEnumerable<string> Names(SafeFileHandle folder)
    {
        // Open a fresh directory description, so simultaneous/repeated scans
        // never share a directory cursor. procfs refers to our held descriptor.
        using var cursor = OpenAbsolute("/proc/self/fd/" + folder.DangerousGetHandle().ToInt32(), DirectoryFlag);
        var native = Fdopendir(cursor.DangerousGetHandle().ToInt32());
        if (native == IntPtr.Zero) { Check(-1, "Could not enumerate folder"); }
        cursor.SetHandleAsInvalid(); // closedir owns the descriptor after fdopendir succeeds.
        try
        {
            while (true)
            {
                Marshal.SetLastPInvokeError(0);
                var entry = Readdir(native);
                if (entry == IntPtr.Zero) { if (Marshal.GetLastPInvokeError() != 0) Check(-1, "Folder enumeration failed"); yield break; }
                var length = (ushort)Marshal.ReadInt16(entry, 16) - 19;
                if (length < 1 || length > 261) throw new IOException("Invalid Linux directory entry.");
                var bytes = new byte[length]; Marshal.Copy(entry + 19, bytes, 0, length);
                var end = Array.IndexOf(bytes, (byte)0);
                if (end < 0 || end > 255) throw new IOException("Invalid Linux directory entry name.");
                string name;
                try { name = new UTF8Encoding(false, true).GetString(bytes, 0, end); }
                catch (DecoderFallbackException) { throw new IOException("A filename is not valid UTF-8."); }
                if (name is not ("." or "..")) yield return name;
            }
        }
        finally { Closedir(native); }
    }
    static void SingleName(string name)
    { if (Parts(name).Length != 1) throw new ArgumentException("Invalid child name."); }
    public static void CreateDirectory(SafeFileHandle parent, string name, uint mode = 0x1ed)
    { SingleName(name); Check(Mkdirat(parent, name, mode), "Could not create folder"); }
    // Operate on the link itself. Its text is data and may include ".." or
    // refer to a missing file. Never open, resolve or stat that destination.
    public static string ReadLink(SafeFileHandle parent, string name)
    {
        SingleName(name);
        var bytes = new byte[4096];
        var count = Readlinkat(parent, name, bytes, (nuint)bytes.Length);
        Check(count, "Could not read symbolic link");
        if (count == bytes.Length) throw new IOException("Symbolic link target is too long.");
        try { return new UTF8Encoding(false, true).GetString(bytes, 0, (int)count); }
        catch (DecoderFallbackException) { throw new IOException("A symbolic link target is not valid UTF-8."); }
    }
    public static void CreateLink(SafeFileHandle parent, string name, string target)
    {
        SingleName(name);
        if (string.IsNullOrEmpty(target) || target.Contains('\0')) throw new ArgumentException("Invalid symbolic link target.");
        _ = new UTF8Encoding(false, true).GetByteCount(target);
        Check(Symlinkat(target, parent, name), "Could not create symbolic link");
    }
    public static string ChildPath(SafeFileHandle parent, string name)
    {
        SingleName(name);
        return $"/proc/self/fd/{parent.DangerousGetHandle()}/{name}";
    }
    public static void Delete(SafeFileHandle folder, string name, bool directory = false)
    { SingleName(name); Check(Unlinkat(folder, name, directory ? 0x200 : 0), "Could not delete item"); }
    public static void Move(SafeFileHandle source, string name, SafeFileHandle destination, string target)
    { SingleName(name); SingleName(target); Check(Renameat2(source, name, destination, target, 1), "Could not move item without overwriting"); }
    public static void Exchange(SafeFileHandle parent, string first, string second)
    { SingleName(first); SingleName(second); Check(Renameat2(parent, first, parent, second, 2), "Could not exchange storage directories"); }
    public static void Verify(Metadata expected, SafeFileHandle actual)
    {
        if (!expected.SameFile(Inspect(actual))) throw new IOException("Item changed during operation.");
    }
    public static SafeFileHandle Duplicate(SafeFileHandle handle)
    {
        var fd = Fcntl(handle, 1030, 0); Check(fd, "Could not duplicate descriptor");
        return new(fd, true);
    }
    // openat2 must use O_NONBLOCK until we know this isn't a FIFO. On .NET 11
    // FileStream treats that flag as asynchronous even on a seekable file.
    // Only change an exclusively owned descriptor, before duplicating it.
    public static void PrepareForSeeking(SafeFileHandle file)
    {
        const int getFlags = 3, setFlags = 4;
        if (Inspect(file).Kind != "file") throw new IOException("Expected a regular file.");
        var flags = Fcntl(file, getFlags, 0);
        Check(flags, "Could not inspect file status flags");
        if ((flags & NonBlock) != 0)
            Check(Fcntl(file, setFlags, flags & ~NonBlock), "Could not enable seeking");
    }
    static SafeFileHandle OpenAbsolute(string path, int flags)
    {
        var fd = OpenNative(path, flags | CloseOnExec | NonBlock); Check(fd, "Could not open item");
        return new(fd, true);
    }
    static SafeFileHandle Beneath(SafeFileHandle parent, string path, bool directory, bool crossMounts = false, int access = 0)
    {
        Parts(path);
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) throw new PlatformNotSupportedException("Safe file operations require Linux x64 or arm64.");
        if (access is not (0 or 2)) throw new ArgumentException("Only existing read or read/write files can be opened.");
        var how = new OpenHow { Flags = (ulong)(access | CloseOnExec | NoFollow | NonBlock | (directory ? DirectoryFlag : 0)), Resolve = 0x08 | 0x04 | (crossMounts ? 0UL : 0x01UL) };
        var fd = Openat2(437, parent, path, ref how, 24);
        Check((long)fd, "Links and nested mounts are not followed; item unavailable or changed");
        return new(fd, true);
    }
    static void Check(long result, string message)
    {
        if (result < 0) throw new IOException(message + ": " + new Win32Exception(Marshal.GetLastPInvokeError()).Message);
    }
    public void Dispose() => Root.Dispose();

    [StructLayout(LayoutKind.Sequential)] struct OpenHow { public ulong Flags, Mode, Resolve; }
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public struct Metadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(4)] public uint BlockSize;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(48)] public ulong Blocks;
        [FieldOffset(96)] public long ChangedSeconds;
        [FieldOffset(104)] public uint ChangedNanoseconds;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedNanoseconds;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
        [FieldOffset(144)] public ulong Mount;
        public readonly string Kind => (Mode & 0xf000) switch { 0x4000 => "folder", 0x8000 => "file", 0xa000 => "link", _ => "special" };
        public readonly long Allocated => checked((long)Blocks * 512);
        public readonly double Modified => ModifiedSeconds + ModifiedNanoseconds / 1e9;
        public readonly bool SameFile(Metadata other) => DeviceMajor == other.DeviceMajor && DeviceMinor == other.DeviceMinor && Inode == other.Inode && Mount == other.Mount;
        public readonly bool Unchanged(Metadata other) => SameFile(other) && Size == other.Size && ModifiedSeconds == other.ModifiedSeconds && ModifiedNanoseconds == other.ModifiedNanoseconds;
    }
    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint InteropOpenat2(nint number, SafeFileHandle parent, string path, ref OpenHow how, nuint size);
    private static nint Openat2(nint number, SafeFileHandle parent, string path, ref OpenHow how, nuint size)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.openat2"); return InteropOpenat2(number, parent, path, ref how, size); }
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropOpenNative(string path, int flags);
    private static int OpenNative(string path, int flags)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.open"); return InteropOpenNative(path, flags); }
    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropStatx(SafeFileHandle fd, string path, int flags, uint mask, out Metadata metadata);
    private static int Statx(SafeFileHandle fd, string path, int flags, uint mask, out Metadata metadata)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.statx"); return InteropStatx(fd, path, flags, mask, out metadata); }
    [LibraryImport("libc", EntryPoint = "fgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint InteropFgetxattr(SafeFileHandle fd, string name, [Out] byte[] value, nuint size);
    private static nint Fgetxattr(SafeFileHandle fd, string name, byte[] value, nuint size)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.fgetxattr"); return InteropFgetxattr(fd, name, value, size); }
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int InteropFcntl(SafeFileHandle fd, int operation, int minimum);
    private static int Fcntl(SafeFileHandle fd, int operation, int minimum)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.fcntl"); return InteropFcntl(fd, operation, minimum); }
    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static partial IntPtr InteropFdopendir(int fd);
    private static IntPtr Fdopendir(int fd)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.fdopendir"); return InteropFdopendir(fd); }
    [LibraryImport("libc", EntryPoint = "readdir64", SetLastError = true)]
    private static partial IntPtr InteropReaddir(IntPtr directory);
    private static IntPtr Readdir(IntPtr directory)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.readdir64"); return InteropReaddir(directory); }
    [LibraryImport("libc", EntryPoint = "closedir")]
    private static partial int InteropClosedir(IntPtr directory);
    private static int Closedir(IntPtr directory)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.closedir"); return InteropClosedir(directory); }
    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropUnlinkat(SafeFileHandle fd, string name, int flags);
    private static int Unlinkat(SafeFileHandle fd, string name, int flags)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.unlinkat"); return InteropUnlinkat(fd, name, flags); }
    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropMkdirat(SafeFileHandle fd, string name, uint mode);
    private static int Mkdirat(SafeFileHandle fd, string name, uint mode)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.mkdirat"); return InteropMkdirat(fd, name, mode); }
    [LibraryImport("libc", EntryPoint = "readlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint InteropReadlinkat(SafeFileHandle fd, string name, [Out] byte[] bytes, nuint size);
    private static nint Readlinkat(SafeFileHandle fd, string name, byte[] bytes, nuint size)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.readlinkat"); return InteropReadlinkat(fd, name, bytes, size); }
    [LibraryImport("libc", EntryPoint = "symlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropSymlinkat(string target, SafeFileHandle fd, string name);
    private static int Symlinkat(string target, SafeFileHandle fd, string name)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.symlinkat"); return InteropSymlinkat(target, fd, name); }
    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int InteropRenameat2(SafeFileHandle source, string name, SafeFileHandle destination, string target, uint flags);
    private static int Renameat2(SafeFileHandle source, string name, SafeFileHandle destination, string target, uint flags)
    { using var trace = Xur.IO.PlatformTrace.Native("libc.renameat2"); return InteropRenameat2(source, name, destination, target, flags); }
}
