using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Verdict.Native;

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
/// flags nor the owner's uid; the C library and kernel32 calls are in Verdict.Native (docs/native.md).</summary>
internal static class NativeFile
{
    /// <summary>How often <see cref="Describe(SafeFileHandle, NativePlatform)"/> makes its check in all, when the mode
    /// changes while it runs.</summary>
    internal const int DescribeTries = UnixFile.StatTries;

    private const uint ShareAll = 0x1 | 0x2 | 0x4;
    private const int WindowsSharingViolation = 32;
    private const int WindowsFileNotFound = 2;
    private const int WindowsPathNotFound = 3;

    /// <summary>The effective uid of this process (macOS and Linux); null on Windows.</summary>
    public static uint? EffectiveUser()
    {
        return OperatingSystem.IsWindows() ? null : UnixFile.EffectiveUser();
    }

    /// <summary>Opens <paramref name="path"/> for reading; null when nothing is there. Throws
    /// <see cref="LinkException"/> when its last part is a link (macOS and Linux; on Windows the link opens as
    /// itself and <see cref="Describe"/> names it), <see cref="PlatformNotSupportedException"/> on a Unix flavour
    /// it has no flags for (before any native call) and <see cref="IOException"/> for any other failure.</summary>
    public static SafeFileHandle? TryOpen(string path, NativePlatform platform)
    {
        if (OperatingSystem.IsWindows())
        {
            SafeFileHandle windows = WindowsFile.CreateFile(
                path, WindowsFile.GenericRead, ShareAll, IntPtr.Zero, WindowsFile.OpenExisting,
                WindowsFile.OpenReparsePoint | WindowsFile.BackupSemantics, IntPtr.Zero);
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

        SafeFileHandle? handle = UnixFile.TryOpen(path, platform, noFollow: true, out UnixOpenError error);
        if (handle is not null || error == UnixOpenError.NoSuchFile)
        {
            return handle;
        }

        if (error == UnixOpenError.LinkLoop)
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
        return UnixFile.TryLock(handle, platform);
    }

    /// <summary>Lets go of the lock <see cref="TryLock"/> took (macOS and Linux: <c>flock</c> with <c>LOCK_UN</c>);
    /// does nothing on another system. Closing the handle alone is not enough: a child process this program starts
    /// at that moment holds a copy of the open file between its fork and its exec, and the lock would last until
    /// then. A failure is ignored, because the close that follows ends the lock as well.</summary>
    public static void Unlock(SafeFileHandle handle)
    {
        UnixFile.Unlock(handle);
    }

    /// <summary>Windows: opens <paramref name="path"/> with no sharing, creating an empty file when nothing is there;
    /// a link opens as itself (<see cref="Describe"/> names it). While the handle is open no one else can open the
    /// file: <paramref name="held"/> is true (and the result null) when another handle has it open. Throws
    /// <see cref="IOException"/> for any other failure.</summary>
    public static SafeFileHandle? TryOpenUnshared(string path, out bool held)
    {
        held = false;
        SafeFileHandle windows = WindowsFile.CreateFile(
            path, WindowsFile.GenericRead | WindowsFile.GenericWrite, 0, IntPtr.Zero, WindowsFile.OpenAlways,
            WindowsFile.OpenReparsePoint | WindowsFile.BackupSemantics, IntPtr.Zero);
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
            if (!WindowsFile.GetFileInformationByHandle(handle, out WindowsFileInformation information))
            {
                throw new IOException("stat failed");
            }

            NativeFileKind windowsKind = (information.Attributes & WindowsFile.AttributeReparsePoint) != 0
                ? NativeFileKind.Link
                : (information.Attributes & WindowsFile.AttributeFolder) != 0
                    ? NativeFileKind.Folder
                    : WindowsFile.GetFileType(handle) == WindowsFile.FileTypeDisk
                        ? NativeFileKind.Regular
                        : NativeFileKind.Other;
            long windowsSize = ((long)information.SizeHigh << 32) | information.SizeLow;
            return new NativeFileFacts(windowsKind, null, windowsSize);
        }

        UnixStat stat = UnixFile.Stat(handle, platform, readMode);
        NativeFileKind kind = stat.Type switch
        {
            UnixFileType.Regular => NativeFileKind.Regular,
            UnixFileType.Folder => NativeFileKind.Folder,
            UnixFileType.Link => NativeFileKind.Link,
            _ => NativeFileKind.Other,
        };
        return new NativeFileFacts(kind, stat.Owner, stat.Size);
    }
}

/// <summary>The last part of the path is a link (<see cref="NativeFile.TryOpen"/>).</summary>
internal sealed class LinkException : IOException
{
}
