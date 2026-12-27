using Microsoft.Win32.SafeHandles;
using Verdict.Native;

namespace Verdict.Outputs;

/// <summary>
/// Opens a path for reading only when it is a regular file. macOS and Linux: <c>open</c> with
/// <c>O_NONBLOCK | O_NOCTTY | O_CLOEXEC</c>, so a FIFO or a device at the path cannot block the open, then
/// <c>fstat</c> on that handle, which must name a regular file. A symbolic link is followed (no <c>O_NOFOLLOW</c>):
/// the checks apply to the file it leads to; with <c>noFollow</c> a link at the path is refused instead. .NET has
/// neither the open flag nor the file type; the C library and kernel32 calls are in Verdict.Native
/// (docs/native.md). Windows:
/// <see cref="File.OpenHandle"/> (it has no FIFOs in folders); with <c>noFollow</c> one <c>CreateFileW</c> with
/// <c>FILE_FLAG_OPEN_REPARSE_POINT</c>, so a symbolic link or junction opens as itself, then
/// <c>GetFileInformationByHandle</c> and <c>GetFileType</c> on that handle, which must name a disk file that is
/// neither a reparse point nor a folder; a device path (<c>\\.\</c>, <c>\\?\GLOBALROOT\…</c>) is refused before
/// that open. Nothing about links is decided by the path, so swapping the entry between a check
/// and the open cannot make it follow a link.
/// </summary>
internal static class RegularFile
{
    private const uint ShareRead = 0x1;

    // SECURITY_SQOS_PRESENT with SECURITY_ANONYMOUS (0), as File.OpenHandle passes: should the path lead to a named
    // pipe, its server cannot impersonate this process.
    private const uint AnonymousPipeClient = 0x00100000;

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
        // On Windows the reader is never called (that branch reads no Unix mode). It is passed only because the
        // platform analyzer (CA1416) refuses File.GetUnixFileMode on a path Windows can reach.
        return OperatingSystem.IsWindows()
            ? OpenRead(path, noFollow, static _ => UnixFileMode.None)
            : OpenRead(path, noFollow, File.GetUnixFileMode);
    }

    /// <summary>As <see cref="OpenRead(string, bool)"/>, with the .NET mode reader of the layout guard passed in
    /// (macOS and Linux; tests pass one that changes the mode at that point). A mode that changes between the
    /// <c>fstat</c> and this reader is checked again, at most <see cref="UnixFile.StatTries"/> times in all; a
    /// steady mismatch throws <see cref="IOException"/> "stat layout mismatch".</summary>
    internal static SafeFileHandle OpenRead(string path, bool noFollow, Func<SafeFileHandle, UnixFileMode> readMode)
    {
        if (OperatingSystem.IsWindows())
        {
            return noFollow
                ? OpenWindowsNoFollow(path)
                : File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        NativePlatform platform = NativePlatform.Current;
        SafeFileHandle handle = UnixFile.TryOpen(path, platform, noFollow, out _)
            ?? throw new IOException("open failed");
        try
        {
            UnixStat stat = UnixFile.Stat(handle, platform, readMode);
            if (stat.Type != UnixFileType.Regular)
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
        return (attributes & (WindowsFile.AttributeReparsePoint | WindowsFile.AttributeFolder)) == 0
            && fileType == WindowsFile.FileTypeDisk;
    }

    /// <summary>Whether the full Windows path <paramref name="fullPath"/> is in a device form that
    /// <c>OpenRead</c> with <c>noFollow</c> refuses before <c>CreateFileW</c>: any path that starts with
    /// <c>\\.\</c>, and any <c>\\?\</c> path that is neither <c>\\?\&lt;letter&gt;:\</c> nor
    /// <c>\\?\UNC\</c> (the UNC prefix in any case), such as <c>\\?\GLOBALROOT\…</c> or
    /// <c>\\?\Volume{…}\…</c>. A pure string check, so it runs on every OS.</summary>
    internal static bool IsWindowsDevicePath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return true;
        }

        if (!fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> rest = fullPath.AsSpan(4);
        bool drive = rest.Length >= 3 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && rest[2] == '\\';
        bool unc = rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase);
        return !drive && !unc;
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
            full = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            throw new IOException("open failed");
        }

        // A device path is refused by its form before the open, so no device is ever opened (job 892); the handle
        // check below stays as the second line of defence.
        if (IsWindowsDevicePath(full))
        {
            throw new IOException("open failed");
        }

        full = WindowsFile.WindowsLongPath(full);

        SafeFileHandle handle = WindowsFile.CreateFile(
            full, WindowsFile.GenericRead, ShareRead, IntPtr.Zero, WindowsFile.OpenExisting,
            WindowsFile.OpenReparsePoint | AnonymousPipeClient, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new IOException("open failed");
        }

        try
        {
            if (!WindowsFile.GetFileInformationByHandle(handle, out WindowsFileInformation information))
            {
                throw new IOException("stat failed");
            }

            if (!IsWindowsRegularFile(information.Attributes, WindowsFile.GetFileType(handle)))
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
}
