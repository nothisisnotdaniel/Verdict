using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Verdict.Outputs;

/// <summary>
/// Opens a path for reading only when it is a regular file. macOS and Linux: <c>open</c> with
/// <c>O_NONBLOCK | O_NOCTTY | O_CLOEXEC</c>, so a FIFO or a device at the path cannot block the open, then
/// <c>fstat</c> on that handle, which must name a regular file. A symbolic link is followed (no <c>O_NOFOLLOW</c>):
/// the checks apply to the file it leads to; with <c>noFollow</c> a link at the path is refused instead. .NET has
/// neither the open flag nor the file type, so this calls the C library directly. Windows:
/// <see cref="File.OpenHandle"/> (it has no FIFOs in folders).
/// </summary>
internal static partial class RegularFile
{
    private const string LibC = "libc";

    private const int LinuxFlags = 0x800 | 0x100 | 0x80000;
    private const int MacFlags = 0x4 | 0x20000 | 0x1000000;

    private const int MacNoFollow = 0x100;
    private const int LinuxX64NoFollow = 0x20000;
    private const int LinuxArm64NoFollow = 0x8000;

    private const int StatTypeMask = 0xF000;
    private const int StatRegular = 0x8000;
    private const int StatBufferBytes = 256;

    static RegularFile()
    {
        // glibc's "libc.so" is a linker script that dlopen cannot load; its C library is libc.so.6.
        NativeLibrary.SetDllImportResolver(typeof(RegularFile).Assembly, Resolve);
    }

    /// <summary>The open handle of the regular file at <paramref name="path"/>. Throws
    /// <see cref="IOException"/> when nothing is there, it cannot be opened or it is not a regular file, and
    /// <see cref="PlatformNotSupportedException"/> on a Unix flavour whose flags and <c>struct stat</c> it does not
    /// know (before any native call). With <paramref name="noFollow"/> a symbolic link at the path itself (not in
    /// a folder above it) is refused with <see cref="IOException"/>: <c>O_NOFOLLOW</c> on macOS and Linux, and on
    /// Windows a check of the path just before and after the open.</summary>
    public static SafeFileHandle OpenRead(string path, bool noFollow = false)
    {
        if (OperatingSystem.IsWindows())
        {
            if (noFollow && IsLink(path))
            {
                throw new IOException("link");
            }

            SafeFileHandle opened = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (noFollow && IsLink(path))
            {
                opened.Dispose();
                throw new IOException("link");
            }

            return opened;
        }

        (int flags, int modeAt, bool shortMode, int noFollowFlag) = Layout();
        int descriptor = Open(path, noFollow ? flags | noFollowFlag : flags);
        if (descriptor < 0)
        {
            throw new IOException("open failed");
        }

        SafeFileHandle handle = new(descriptor, ownsHandle: true);
        try
        {
            int mode = Mode(handle, modeAt, shortMode);

            // A guard against a wrong struct layout: .NET reads the same permission bits from the same handle.
            if ((mode & 0xFFF) != (int)File.GetUnixFileMode(handle))
            {
                throw new IOException("stat layout mismatch");
            }

            if ((mode & StatTypeMask) != StatRegular)
            {
                throw new IOException("not a regular file");
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool IsLink(string path)
    {
        FileInfo info = new(path);
        return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    /// <summary>The open flags, the offset of st_mode in <c>struct stat</c>, whether st_mode is 16 bits, and the
    /// <c>O_NOFOLLOW</c> flag.</summary>
    private static (int Flags, int ModeAt, bool ShortMode, int NoFollow) Layout()
    {
        if (OperatingSystem.IsMacOS())
        {
            return (MacFlags, 4, true, MacNoFollow);
        }

        if (OperatingSystem.IsLinux())
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => (LinuxFlags, 24, false, LinuxX64NoFollow),
                Architecture.Arm64 => (LinuxFlags, 16, false, LinuxArm64NoFollow),
                _ => throw new PlatformNotSupportedException(),
            };
        }

        throw new PlatformNotSupportedException();
    }

    private static unsafe int Mode(SafeFileHandle handle, int modeAt, bool shortMode)
    {
        Span<byte> stat = stackalloc byte[StatBufferBytes];
        stat.Clear();
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int descriptor = (int)handle.DangerousGetHandle();
            int result;
            fixed (byte* buffer = stat)
            {
                if (OperatingSystem.IsMacOS())
                {
                    result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                        ? MacFileStatX64(descriptor, buffer)
                        : FileStatLibC(descriptor, buffer);
                }
                else
                {
                    result = LinuxFileStat(descriptor, buffer);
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

        return shortMode
            ? BitConverter.ToUInt16(stat.Slice(modeAt, 2))
            : (int)BitConverter.ToUInt32(stat.Slice(modeAt, 4));
    }

    private static unsafe int LinuxFileStat(int descriptor, byte* buffer)
    {
        try
        {
            return FileStatLibC(descriptor, buffer);
        }
        catch (EntryPointNotFoundException)
        {
            // glibc before 2.33 exports fstat only as __fxstat (version 1 on x64, 0 on arm64).
            int version = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 1 : 0;
            return FileStatVersioned(version, descriptor, buffer);
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name == LibC && OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", out IntPtr handle))
        {
            return handle;
        }

        return IntPtr.Zero;
    }

    [LibraryImport(LibC, EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport(LibC, EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int FileStatLibC(int descriptor, byte* stat);

    [LibraryImport(LibC, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static unsafe partial int MacFileStatX64(int descriptor, byte* stat);

    [LibraryImport(LibC, EntryPoint = "__fxstat", SetLastError = true)]
    private static unsafe partial int FileStatVersioned(int version, int descriptor, byte* stat);
}
