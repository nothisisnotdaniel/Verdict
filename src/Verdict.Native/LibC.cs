using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Verdict.Native;

/// <summary>The C library calls of macOS and Linux (<c>open</c>, <c>fstat</c>, <c>flock</c>, <c>geteuid</c>) and
/// the one resolver that loads glibc's <c>libc.so.6</c> for them.</summary>
internal static partial class LibC
{
    private const string Library = "libc";

    static LibC()
    {
        // glibc's "libc.so" is a linker script that dlopen cannot load; its C library is libc.so.6.
        NativeLibrary.SetDllImportResolver(typeof(LibC).Assembly, Resolve);
    }

    /// <summary>Fills <paramref name="stat"/> with <c>fstat</c> of the open <paramref name="handle"/> (macOS x64:
    /// <c>fstat$INODE64</c>; Linux before glibc 2.33: <c>__fxstat</c>); the handle is held with
    /// <see cref="SafeHandle.DangerousAddRef"/> for the call. Throws <see cref="IOException"/> "stat failed" when the
    /// call fails.</summary>
    internal static unsafe void FileStat(SafeFileHandle handle, Span<byte> stat, NativePlatform platform)
    {
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int descriptor = (int)handle.DangerousGetHandle();
            int result;
            fixed (byte* buffer = stat)
            {
                if (platform.IsMacOS)
                {
                    result = platform.Architecture == Architecture.X64
                        ? MacFileStatX64(descriptor, buffer)
                        : FileStatLibC(descriptor, buffer);
                }
                else
                {
                    result = LinuxFileStat(descriptor, buffer, platform);
                }
            }

            if (result != 0)
            {
                throw new IOException("stat failed");
            }
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    [LibraryImport(Library, EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Open(string path, int flags);

    [LibraryImport(Library, EntryPoint = "flock", SetLastError = true)]
    internal static partial int FileLock(int descriptor, int operation);

    [LibraryImport(Library, EntryPoint = "geteuid")]
    internal static partial uint GetEffectiveUserId();

    private static unsafe int LinuxFileStat(int descriptor, byte* buffer, NativePlatform platform)
    {
        try
        {
            return FileStatLibC(descriptor, buffer);
        }
        catch (EntryPointNotFoundException)
        {
            // glibc before 2.33 exports fstat only as __fxstat (version 1 on x64, 0 on arm64).
            int version = platform.Architecture == Architecture.X64 ? 1 : 0;
            return FileStatVersioned(version, descriptor, buffer);
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name == Library && OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", out IntPtr handle))
        {
            return handle;
        }

        return IntPtr.Zero;
    }

    [LibraryImport(Library, EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int FileStatLibC(int descriptor, byte* stat);

    [LibraryImport(Library, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static unsafe partial int MacFileStatX64(int descriptor, byte* stat);

    [LibraryImport(Library, EntryPoint = "__fxstat", SetLastError = true)]
    private static unsafe partial int FileStatVersioned(int version, int descriptor, byte* stat);
}
