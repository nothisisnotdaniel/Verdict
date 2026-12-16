using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Verdict.Identity;

/// <summary>What <see cref="NativeFile.Describe"/> read from an open handle.</summary>
internal enum NativeFileKind
{
    Regular,
    Folder,
    Link,
    Other,
}

/// <summary>The facts of an open handle: its kind, its owner's uid (null on Windows) and its size in bytes.</summary>
internal readonly record struct NativeFileFacts(NativeFileKind Kind, uint? Owner, long Size);

/// <summary>Opens a path without following a link at its last part and without blocking (macOS and Linux:
/// <c>open</c> with <c>O_NOFOLLOW | O_NONBLOCK | O_NOCTTY | O_CLOEXEC</c>; Windows: <c>CreateFileW</c> with
/// <c>FILE_FLAG_OPEN_REPARSE_POINT</c>, so a link opens as itself), and reads the kind, owner and size of the open
/// handle (<c>fstat</c>; <c>GetFileInformationByHandle</c> and <c>GetFileType</c>). .NET has neither the open
/// flags nor the owner's uid, so this calls the C library and kernel32 directly.</summary>
internal static partial class NativeFile
{
    private const string LibC = "libc";
    private const string Kernel32 = "kernel32.dll";

    private const int LinuxNoFollowX64 = 0x20000;
    private const int LinuxNoFollowArm64 = 0x8000;
    private const int LinuxOtherFlags = 0x800 | 0x100 | 0x80000;
    private const int MacFlags = 0x100 | 0x4 | 0x20000 | 0x1000000;
    private const int MacLinkLoop = 62;
    private const int LinuxLinkLoop = 40;
    private const int NoSuchFile = 2;

    private const int StatTypeMask = 0xF000;
    private const int StatRegular = 0x8000;
    private const int StatFolder = 0x4000;
    private const int StatLink = 0xA000;
    private const int StatBufferBytes = 256;

    private const uint GenericRead = 0x80000000;
    private const uint ShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint AttributeFolder = 0x10;
    private const uint AttributeReparsePoint = 0x400;
    private const uint FileTypeDisk = 1;
    private const int WindowsFileNotFound = 2;
    private const int WindowsPathNotFound = 3;

    static NativeFile()
    {
        // glibc's "libc.so" is a linker script that dlopen cannot load; its C library is libc.so.6.
        NativeLibrary.SetDllImportResolver(typeof(NativeFile).Assembly, Resolve);
    }

    /// <summary>The effective uid of this process (macOS and Linux); null on Windows.</summary>
    public static uint? EffectiveUser()
    {
        return OperatingSystem.IsWindows() ? null : GetEffectiveUserId();
    }

    /// <summary>Opens <paramref name="path"/> for reading; null when nothing is there. Throws
    /// <see cref="LinkException"/> when its last part is a link (macOS and Linux; on Windows the link opens as
    /// itself and <see cref="Describe"/> names it) and <see cref="IOException"/> for any other failure.</summary>
    public static SafeFileHandle? TryOpen(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            SafeFileHandle windows = CreateFile(
                path, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics,
                IntPtr.Zero);
            if (!windows.IsInvalid)
            {
                return windows;
            }

            int windowsError = Marshal.GetLastPInvokeError();
            windows.Dispose();
            if (windowsError == WindowsFileNotFound || windowsError == WindowsPathNotFound)
            {
                return null;
            }

            throw new IOException("open failed");
        }

        int descriptor = Open(path, OpenFlags());
        if (descriptor >= 0)
        {
            return new SafeFileHandle(descriptor, ownsHandle: true);
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchFile)
        {
            return null;
        }

        if (error == (OperatingSystem.IsMacOS() ? MacLinkLoop : LinuxLinkLoop))
        {
            throw new LinkException();
        }

        throw new IOException("open failed");
    }

    /// <summary>The kind, owner and size of the open <paramref name="handle"/>.</summary>
    public static NativeFileFacts Describe(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(handle, out WindowsFileInformation information))
            {
                throw new IOException("stat failed");
            }

            NativeFileKind windowsKind = (information.Attributes & AttributeReparsePoint) != 0
                ? NativeFileKind.Link
                : (information.Attributes & AttributeFolder) != 0
                    ? NativeFileKind.Folder
                    : GetFileType(handle) == FileTypeDisk ? NativeFileKind.Regular : NativeFileKind.Other;
            long windowsSize = ((long)information.SizeHigh << 32) | information.SizeLow;
            return new NativeFileFacts(windowsKind, null, windowsSize);
        }

        Span<byte> stat = stackalloc byte[StatBufferBytes];
        stat.Clear();
        (int modeAt, int ownerAt, int sizeAt, bool shortMode) = StatLayout();
        FileStat(handle, stat);
        int mode = shortMode
            ? BitConverter.ToUInt16(stat.Slice(modeAt, 2))
            : (int)BitConverter.ToUInt32(stat.Slice(modeAt, 4));
        uint owner = BitConverter.ToUInt32(stat.Slice(ownerAt, 4));
        long size = BitConverter.ToInt64(stat.Slice(sizeAt, 8));
        NativeFileKind kind = (mode & StatTypeMask) switch
        {
            StatRegular => NativeFileKind.Regular,
            StatFolder => NativeFileKind.Folder,
            StatLink => NativeFileKind.Link,
            _ => NativeFileKind.Other,
        };

        // A guard against a wrong struct layout: .NET reads the same permission bits from the same handle.
        if ((mode & 0xFFF) != (int)File.GetUnixFileMode(handle))
        {
            throw new IOException("stat layout mismatch");
        }

        return new NativeFileFacts(kind, owner, size);
    }

    private static int OpenFlags()
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacFlags;
        }

        if (OperatingSystem.IsLinux())
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => LinuxNoFollowX64 | LinuxOtherFlags,
                Architecture.Arm64 => LinuxNoFollowArm64 | LinuxOtherFlags,
                _ => throw new PlatformNotSupportedException(),
            };
        }

        throw new PlatformNotSupportedException();
    }

    /// <summary>Offsets of st_mode, st_uid and st_size in <c>struct stat</c>, and whether st_mode is 16 bits.</summary>
    private static (int ModeAt, int OwnerAt, int SizeAt, bool ShortMode) StatLayout()
    {
        if (OperatingSystem.IsMacOS())
        {
            return (4, 16, 96, true);
        }

        if (OperatingSystem.IsLinux())
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => (24, 28, 48, false),
                Architecture.Arm64 => (16, 24, 48, false),
                _ => throw new PlatformNotSupportedException(),
            };
        }

        throw new PlatformNotSupportedException();
    }

    private static unsafe void FileStat(SafeFileHandle handle, Span<byte> stat)
    {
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
                        : MacFileStat(descriptor, buffer);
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

    [LibraryImport(LibC, EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();

    [LibraryImport(LibC, EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int MacFileStat(int descriptor, byte* stat);

    [LibraryImport(LibC, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static unsafe partial int MacFileStatX64(int descriptor, byte* stat);

    [LibraryImport(LibC, EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int FileStatLibC(int descriptor, byte* stat);

    [LibraryImport(LibC, EntryPoint = "__fxstat", SetLastError = true)]
    private static unsafe partial int FileStatVersioned(int version, int descriptor, byte* stat);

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

/// <summary>The last part of the path is a link (<see cref="NativeFile.TryOpen"/>).</summary>
internal sealed class LinkException : IOException
{
}
