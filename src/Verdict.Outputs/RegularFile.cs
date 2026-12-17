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
/// <see cref="File.OpenHandle"/> (it has no FIFOs in folders); with <c>noFollow</c> one <c>CreateFileW</c> with
/// <c>FILE_FLAG_OPEN_REPARSE_POINT</c>, so a symbolic link or junction opens as itself, then
/// <c>GetFileInformationByHandle</c> and <c>GetFileType</c> on that handle, which must name a disk file that is
/// neither a reparse point nor a folder. Nothing is decided by the path, so swapping the entry between a check
/// and the open cannot make it follow a link.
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

    private const string Kernel32 = "kernel32.dll";
    private const uint GenericRead = 0x80000000;
    private const uint ShareRead = 0x1;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;

    // SECURITY_SQOS_PRESENT with SECURITY_ANONYMOUS (0), as File.OpenHandle passes: should the path lead to a named
    // pipe, its server cannot impersonate this process.
    private const uint AnonymousPipeClient = 0x00100000;
    private const uint AttributeFolder = 0x10;
    private const uint AttributeReparsePoint = 0x400;
    private const uint FileTypeDisk = 1;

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
    /// Windows a check of the handle that was opened without following it (there every failure with
    /// <paramref name="noFollow"/> is an <see cref="IOException"/> with a fixed text, also a path that cannot be
    /// made a full path and a file this user may not read).</summary>
    public static SafeFileHandle OpenRead(string path, bool noFollow = false)
    {
        if (OperatingSystem.IsWindows())
        {
            return noFollow
                ? OpenWindowsNoFollow(path)
                : File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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

    /// <summary>Whether what <c>GetFileInformationByHandle</c> (<paramref name="attributes"/>) and
    /// <c>GetFileType</c> (<paramref name="fileType"/>) say about an open Windows handle names a regular file: a
    /// disk file that is no reparse point (symbolic link, junction, cloud placeholder) and no folder.</summary>
    internal static bool IsWindowsRegularFile(uint attributes, uint fileType)
    {
        return (attributes & (AttributeReparsePoint | AttributeFolder)) == 0 && fileType == FileTypeDisk;
    }

    /// <summary>A full Windows path in the form that <c>CreateFileW</c> takes at any length: <c>\\?\C:\…</c>, and
    /// <c>\\?\UNC\server\share\…</c> for a share. A path that already starts with <c>\\?\</c> or
    /// <c>\\.\</c> stays as it is.</summary>
    internal static string WindowsLongPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? string.Concat(@"\\?\UNC\", fullPath.AsSpan(2))
            : @"\\?\" + fullPath;
    }

    /// <summary>Windows: opens the entry at <paramref name="path"/> itself (a link is not followed) and returns the
    /// handle only when the handle names a regular file. No <c>FILE_FLAG_BACKUP_SEMANTICS</c>, so a folder, a link
    /// to a folder or a junction fails the open; a link to a file opens as the link and fails the check. Every
    /// failure closes the handle first and throws <see cref="IOException"/> with a fixed text. The open also passes
    /// <c>SECURITY_SQOS_PRESENT | SECURITY_ANONYMOUS</c>, so a named pipe at the path cannot impersonate the
    /// caller.</summary>
    private static SafeFileHandle OpenWindowsNoFollow(string path)
    {
        string full;
        try
        {
            // The \\?\ form takes the path as given, so it must be full and normalised first.
            full = WindowsLongPath(Path.GetFullPath(path));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            throw new IOException("open failed");
        }

        SafeFileHandle handle = CreateFile(
            full, GenericRead, ShareRead, IntPtr.Zero, OpenExisting, OpenReparsePoint | AnonymousPipeClient,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new IOException("open failed");
        }

        try
        {
            if (!GetFileInformationByHandle(handle, out WindowsFileInformation information))
            {
                throw new IOException("stat failed");
            }

            if (!IsWindowsRegularFile(information.Attributes, GetFileType(handle)))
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

    // The kernel32 imports are a copy of those in Verdict.Identity's NativeFile (Outputs references Core only).
    [LibraryImport(
        Kernel32, EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [LibraryImport(Kernel32, EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(
        SafeFileHandle handle, out WindowsFileInformation information);

    [LibraryImport(Kernel32, EntryPoint = "GetFileType")]
    private static partial uint GetFileType(SafeFileHandle handle);

    /// <summary>BY_HANDLE_FILE_INFORMATION (each FILETIME is two 32-bit halves, so nothing is padded).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        public uint Attributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint SizeHigh;
        public uint SizeLow;
        public uint NumberOfLinks;
        public uint IndexHigh;
        public uint IndexLow;
    }
}
