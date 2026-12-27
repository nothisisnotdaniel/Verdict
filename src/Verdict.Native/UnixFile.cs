using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Verdict.Native;

/// <summary>The file type in the <c>st_mode</c> of an open handle.</summary>
internal enum UnixFileType
{
    Regular,
    Folder,
    Link,
    Other,
}

/// <summary>Why <see cref="UnixFile.TryOpen"/> opened nothing.</summary>
internal enum UnixOpenError
{
    None,
    NoSuchFile,
    LinkLoop,
    Other,
}

/// <summary>What <see cref="UnixFile.Stat"/> read from an open handle: its type, its owner's uid and its size in
/// bytes.</summary>
internal readonly record struct UnixStat(UnixFileType Type, uint Owner, long Size);

/// <summary>The macOS and Linux file calls Verdict.Identity and Verdict.Outputs share: <c>open</c> with
/// <c>O_NONBLOCK | O_NOCTTY | O_CLOEXEC</c> (and <c>O_NOFOLLOW</c> when asked), <c>fstat</c> on the open handle
/// with a guard against a wrong <c>struct stat</c> layout, and <c>flock</c> (docs/native.md).</summary>
internal static class UnixFile
{
    /// <summary>How often <see cref="Stat"/> makes its check in all, when the mode changes while it runs.</summary>
    internal const int StatTries = 3;

    private const int LinuxNoFollowX64 = 0x20000;
    private const int LinuxNoFollowArm64 = 0x8000;
    private const int LinuxOtherFlags = 0x800 | 0x100 | 0x80000;
    private const int MacNoFollow = 0x100;
    private const int MacOtherFlags = 0x4 | 0x20000 | 0x1000000;
    private const int MacLinkLoop = 62;
    private const int LinuxLinkLoop = 40;
    private const int NoSuchFile = 2;

    private const int StatTypeMask = 0xF000;
    private const int StatRegular = 0x8000;
    private const int StatFolder = 0x4000;
    private const int StatLink = 0xA000;
    private const int StatPermissionBits = 0xFFF;
    private const int StatBufferBytes = 256;

    private const int LockExclusiveNoWait = 2 | 4;
    private const int LockRelease = 8;
    private const int MacWouldBlock = 35;
    private const int LinuxWouldBlock = 11;
    private const int Interrupted = 4;

    /// <summary>The effective uid of this process.</summary>
    public static uint EffectiveUser()
    {
        return LibC.GetEffectiveUserId();
    }

    /// <summary>The flags <see cref="TryOpen"/> passes to <c>open</c>; throws
    /// <see cref="PlatformNotSupportedException"/> on a Unix flavour it has no flags for.</summary>
    public static int OpenFlags(NativePlatform platform, bool noFollow)
    {
        if (platform.IsMacOS)
        {
            return noFollow ? MacOtherFlags | MacNoFollow : MacOtherFlags;
        }

        if (platform.IsLinux)
        {
            int linuxNoFollow = platform.Architecture switch
            {
                Architecture.X64 => LinuxNoFollowX64,
                Architecture.Arm64 => LinuxNoFollowArm64,
                _ => throw new PlatformNotSupportedException(),
            };
            return noFollow ? LinuxOtherFlags | linuxNoFollow : LinuxOtherFlags;
        }

        throw new PlatformNotSupportedException();
    }

    /// <summary>Opens <paramref name="path"/> for reading with <see cref="OpenFlags"/>; null when the open fails,
    /// with <paramref name="error"/> saying why (with <paramref name="noFollow"/>, a link at the last part of the
    /// path is <see cref="UnixOpenError.LinkLoop"/>). Throws <see cref="PlatformNotSupportedException"/> on a Unix
    /// flavour it has no flags for, before any native call.</summary>
    public static SafeFileHandle? TryOpen(string path, NativePlatform platform, bool noFollow, out UnixOpenError error)
    {
        int descriptor = LibC.Open(path, OpenFlags(platform, noFollow));
        if (descriptor >= 0)
        {
            error = UnixOpenError.None;
            return new SafeFileHandle(descriptor, ownsHandle: true);
        }

        int errno = Marshal.GetLastPInvokeError();
        if (errno == NoSuchFile)
        {
            error = UnixOpenError.NoSuchFile;
        }
        else if (errno == (platform.IsMacOS ? MacLinkLoop : LinuxLinkLoop))
        {
            error = UnixOpenError.LinkLoop;
        }
        else
        {
            error = UnixOpenError.Other;
        }

        return null;
    }

    /// <summary>The type, owner and size of the open <paramref name="handle"/> from <c>fstat</c>. As a guard against
    /// a wrong <c>struct stat</c> layout, <paramref name="readMode"/> (.NET's <see cref="File.GetUnixFileMode"/> in
    /// the app) must read the same permission bits from the same handle. A mismatch while a second <c>fstat</c> shows
    /// the same mode throws <see cref="IOException"/> "stat layout mismatch"; a mode that changed between the two
    /// reads is checked again, at most <see cref="StatTries"/> times in all. Throws
    /// <see cref="PlatformNotSupportedException"/> on a Unix flavour whose layout it does not know (before any native
    /// call) and <see cref="IOException"/> "stat failed" when <c>fstat</c> fails.</summary>
    public static UnixStat Stat(
        SafeFileHandle handle, NativePlatform platform, Func<SafeFileHandle, UnixFileMode> readMode)
    {
        Span<byte> stat = stackalloc byte[StatBufferBytes];
        (int modeAt, int ownerAt, int sizeAt, bool shortMode) = StatLayout(platform);
        for (int tries = 1; ; tries++)
        {
            int mode = StatMode(handle, stat, modeAt, shortMode, platform);
            int dotNetMode = (int)readMode(handle);
            if ((mode & StatPermissionBits) == dotNetMode)
            {
                uint owner = BitConverter.ToUInt32(stat.Slice(ownerAt, 4));
                long size = BitConverter.ToInt64(stat.Slice(sizeAt, 8));
                UnixFileType type = (mode & StatTypeMask) switch
                {
                    StatRegular => UnixFileType.Regular,
                    StatFolder => UnixFileType.Folder,
                    StatLink => UnixFileType.Link,
                    _ => UnixFileType.Other,
                };
                return new UnixStat(type, owner, size);
            }

            if (tries >= StatTries)
            {
                throw new IOException("stat layout mismatch");
            }

            // The two reads are made at two moments. When someone changed the mode between them (another store
            // narrowing the data folder), a second fstat differs from the first: that is no layout mismatch, so
            // the whole check is made again. A wrong layout gives the same wrong value twice and is refused.
            int modeAgain = StatMode(handle, stat, modeAt, shortMode, platform);
            if (modeAgain == mode)
            {
                throw new IOException("stat layout mismatch");
            }
        }
    }

    /// <summary>Takes an exclusive lock on the open <paramref name="handle"/> without waiting (<c>flock</c> with
    /// <c>LOCK_EX | LOCK_NB</c>). False when another open file holds it; throws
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
            if (LibC.FileLock((int)handle.DangerousGetHandle(), LockExclusiveNoWait) == 0)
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

    /// <summary>Lets go of the lock <see cref="TryLock"/> took (<c>flock</c> with <c>LOCK_UN</c>); does nothing on
    /// Windows or for a closed handle. A failure is ignored, because the close that follows ends the lock as
    /// well.</summary>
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
            _ = LibC.FileLock((int)handle.DangerousGetHandle(), LockRelease);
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

    /// <summary>Fills <paramref name="stat"/> with <c>fstat</c> of the handle and returns its st_mode.</summary>
    private static int StatMode(
        SafeFileHandle handle, Span<byte> stat, int modeAt, bool shortMode, NativePlatform platform)
    {
        stat.Clear();
        LibC.FileStat(handle, stat, platform);
        return shortMode
            ? BitConverter.ToUInt16(stat.Slice(modeAt, 2))
            : (int)BitConverter.ToUInt32(stat.Slice(modeAt, 4));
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
}
