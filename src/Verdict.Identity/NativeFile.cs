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

/// <summary>The Unix flavour whose open flags and <c>struct stat</c> layout <see cref="NativeFile"/> uses:
/// <see cref="Current"/> in the app; tests pass one it does not know.</summary>
internal readonly record struct NativePlatform(bool IsMacOS, bool IsLinux, Architecture Architecture)
{
    public static NativePlatform Current { get; } = new(
        OperatingSystem.IsMacOS(), OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture);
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

    private const int LockExclusiveNoWait = 2 | 4;
    private const int LockRelease = 8;
    private const int MacWouldBlock = 35;
    private const int LinuxWouldBlock = 11;
    private const int Interrupted = 4;

    /// <summary>How often <see cref="Describe(SafeFileHandle, NativePlatform)"/> makes its check in all, when the mode
    /// changes while it runs.</summary>
    internal const int DescribeTries = 3;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenAlways = 4;
    private const int WindowsSharingViolation = 32;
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
    /// itself and <see cref="Describe"/> names it), <see cref="PlatformNotSupportedException"/> on a Unix flavour
    /// it has no flags for (before any native call) and <see cref="IOException"/> for any other failure.</summary>
    public static SafeFileHandle? TryOpen(string path, NativePlatform platform)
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

        int descriptor = Open(path, OpenFlags(platform));
        if (descriptor >= 0)
        {
            return new SafeFileHandle(descriptor, ownsHandle: true);
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchFile)
        {
            return null;
        }

        if (error == (platform.IsMacOS ? MacLinkLoop : LinuxLinkLoop))
        {
            throw new LinkException();
        }

        throw new IOException("open failed");
    }

    /// <summary>Takes an exclusive lock on the open <paramref name="handle"/> without waiting (macOS and Linux:
    /// <c>flock</c> with <c>LOCK_EX | LOCK_NB</c>). The lock belongs to this open file and ends when the handle is
    /// closed or the process ends. False when another open file, in this process or another one, holds it; throws
    /// <see cref="PlatformNotSupportedException"/> on another system and <see cref="IOException"/> for any other
    /// failure.</summary>
    public static bool TryLock(SafeFileHandle handle, NativePlatform platform)
    {
        if (!platform.IsMacOS && !platform.IsLinux)
        {
            throw new PlatformNotSupportedException();
        }

        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            if (FileLock((int)handle.DangerousGetHandle(), LockExclusiveNoWait) == 0)
            {
                return true;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error == (platform.IsMacOS ? MacWouldBlock : LinuxWouldBlock) || error == Interrupted)
            {
                return false;
            }

            throw new IOException("lock failed");
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <summary>Lets go of the lock <see cref="TryLock"/> took (macOS and Linux: <c>flock</c> with <c>LOCK_UN</c>);
    /// does nothing on another system. Closing the handle alone is not enough: a child process this program starts
    /// at that moment holds a copy of the open file between its fork and its exec, and the lock would last until
    /// then. A failure is ignored, because the close that follows ends the lock as well.</summary>
    public static void Unlock(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed)
        {
            return;
        }

        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            _ = FileLock((int)handle.DangerousGetHandle(), LockRelease);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <summary>Windows: opens <paramref name="path"/> with no sharing, creating an empty file when nothing is there;
    /// a link opens as itself (<see cref="Describe"/> names it). While the handle is open no one else can open the
    /// file: <paramref name="held"/> is true (and the result null) when another handle has it open. Throws
    /// <see cref="IOException"/> for any other failure.</summary>
    public static SafeFileHandle? TryOpenUnshared(string path, out bool held)
    {
        held = false;
        SafeFileHandle windows = CreateFile(
            path, GenericRead | GenericWrite, 0, IntPtr.Zero, OpenAlways, OpenReparsePoint | BackupSemantics,
            IntPtr.Zero);
        if (!windows.IsInvalid)
        {
            return windows;
        }

        int error = Marshal.GetLastPInvokeError();
        windows.Dispose();
        if (error == WindowsSharingViolation)
        {
            held = true;
            return null;
        }

        throw new IOException("open failed");
    }

    /// <summary>The kind, owner and size of the open <paramref name="handle"/>; throws
    /// <see cref="PlatformNotSupportedException"/> on a Unix flavour whose <c>struct stat</c> it does not
    /// know, and <see cref="IOException"/> when .NET reads another mode from the handle than <c>fstat</c> although
    /// the mode did not change during the check (a mode that changes is checked again, at most
    /// <see cref="DescribeTries"/> times in all).</summary>
    public static NativeFileFacts Describe(SafeFileHandle handle, NativePlatform platform)
    {
        // On Windows the reader is never called (that branch reads no Unix mode). It is passed only because the
        // platform analyzer (CA1416) refuses File.GetUnixFileMode on a path Windows can reach.
        return OperatingSystem.IsWindows()
            ? Describe(handle, platform, static _ => UnixFileMode.None)
            : Describe(handle, platform, File.GetUnixFileMode);
    }

    /// <summary>As <see cref="Describe(SafeFileHandle, NativePlatform)"/>, with the .NET mode reader of the layout
    /// guard passed in (macOS and Linux; tests pass one that changes the mode at that point).</summary>
    internal static NativeFileFacts Describe(
        SafeFileHandle handle, NativePlatform platform, Func<SafeFileHandle, UnixFileMode> readMode)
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
        (int modeAt, int ownerAt, int sizeAt, bool shortMode) = StatLayout(platform);
        for (int tries = 1; ; tries++)
        {
            int mode = StatMode(handle, stat, modeAt, shortMode, platform);

            // A guard against a wrong struct layout: .NET reads the same permission bits from the same handle.
            if ((mode & 0xFFF) == (int)readMode(handle))
            {
                uint owner = BitConverter.ToUInt32(stat.Slice(ownerAt, 4));
                long size = BitConverter.ToInt64(stat.Slice(sizeAt, 8));
                NativeFileKind kind = (mode & StatTypeMask) switch
                {
                    StatRegular => NativeFileKind.Regular,
                    StatFolder => NativeFileKind.Folder,
                    StatLink => NativeFileKind.Link,
                    _ => NativeFileKind.Other,
                };
                return new NativeFileFacts(kind, owner, size);
            }

            // The two reads are made at two moments. When someone changed the mode between them (another store
            // narrowing the data folder), a second fstat differs from the first: that is no layout mismatch, so
            // the whole check is made again. A wrong layout gives the same wrong value twice and is refused.
            if (tries >= DescribeTries || StatMode(handle, stat, modeAt, shortMode, platform) == mode)
            {
                throw new IOException("stat layout mismatch");
            }
        }
    }

    /// <summary>Fills <paramref name="stat"/> with <c>fstat</c> of the handle and returns its st_mode.</summary>
    private static int StatMode(
        SafeFileHandle handle, Span<byte> stat, int modeAt, bool shortMode, NativePlatform platform)
    {
        stat.Clear();
        FileStat(handle, stat, platform);
        return shortMode
            ? BitConverter.ToUInt16(stat.Slice(modeAt, 2))
            : (int)BitConverter.ToUInt32(stat.Slice(modeAt, 4));
    }

    private static int OpenFlags(NativePlatform platform)
    {
        if (platform.IsMacOS)
        {
            return MacFlags;
        }

        if (platform.IsLinux)
        {
            return platform.Architecture switch
            {
                Architecture.X64 => LinuxNoFollowX64 | LinuxOtherFlags,
                Architecture.Arm64 => LinuxNoFollowArm64 | LinuxOtherFlags,
                _ => throw new PlatformNotSupportedException(),
            };
        }

        throw new PlatformNotSupportedException();
    }

    /// <summary>Offsets of st_mode, st_uid and st_size in <c>struct stat</c>, and whether st_mode is 16 bits.</summary>
    private static (int ModeAt, int OwnerAt, int SizeAt, bool ShortMode) StatLayout(NativePlatform platform)
    {
        if (platform.IsMacOS)
        {
            return (4, 16, 96, true);
        }

        if (platform.IsLinux)
        {
            return platform.Architecture switch
            {
                Architecture.X64 => (24, 28, 48, false),
                Architecture.Arm64 => (16, 24, 48, false),
                _ => throw new PlatformNotSupportedException(),
            };
        }

        throw new PlatformNotSupportedException();
    }

    private static unsafe void FileStat(SafeFileHandle handle, Span<byte> stat, NativePlatform platform)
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
                        : MacFileStat(descriptor, buffer);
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
        if (name == LibC && OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", out IntPtr handle))
        {
            return handle;
        }

        return IntPtr.Zero;
    }

    [LibraryImport(LibC, EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport(LibC, EntryPoint = "flock", SetLastError = true)]
    private static partial int FileLock(int descriptor, int operation);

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
