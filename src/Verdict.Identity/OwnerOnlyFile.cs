using Microsoft.Win32.SafeHandles;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Reads a file that must be a regular, owner-only file (the key files and peers.json), and checks the data
/// folder that holds them. Each path is opened once with <see cref="NativeFile.TryOpen"/>, which neither follows a
/// link at its last part nor blocks on a FIFO, and every check is made on that open handle, never again by path:
/// the kind (a link, a folder, a FIFO or device are refused), the owner (macOS and Linux), the mode (macOS and
/// Linux: no group or other access) and the size. Each refusal is a fixed <see cref="IdentityException"/>.</summary>
internal static class OwnerOnlyFile
{
    public const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode OwnerFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const string DataFolder = "The data folder";

    private const string AnyFolder = "The folder";

    /// <param name="what">"A key file" or "The peer file": the start of each fixed message.</param>
    /// <param name="sizeMessage">The message for a size outside <paramref name="minBytes"/> to
    /// <paramref name="maxBytes"/>.</param>
    /// <param name="owner">The uid that must own the file; null on Windows (no owner check).</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    public static byte[] Read(
        string path, string what, long minBytes, long maxBytes, string sizeMessage, uint? owner,
        NativePlatform platform)
    {
        return ReadOrNull(path, what, minBytes, maxBytes, sizeMessage, owner, platform)
            ?? throw new IdentityException(what + " is missing.");
    }

    /// <summary>As <see cref="Read"/>, but null when nothing is at <paramref name="path"/>. Whether something is there
    /// is asked of the open itself, so a file that may not be opened is refused and never taken for a missing
    /// one.</summary>
    public static byte[]? ReadOrNull(
        string path, string what, long minBytes, long maxBytes, string sizeMessage, uint? owner,
        NativePlatform platform)
    {
        using SafeFileHandle? handle = OpenChecked(path, what, platform);
        if (handle is null)
        {
            return null;
        }

        NativeFileFacts facts = Describe(handle, what, platform);
        if (facts.Kind == NativeFileKind.Link)
        {
            throw new IdentityException(what + " is a link.");
        }

        if (facts.Kind != NativeFileKind.Regular)
        {
            throw new IdentityException(what + " is not a regular file.");
        }

        if (owner is not null && facts.Owner != owner)
        {
            throw new IdentityException(what + " is owned by another user.");
        }

        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(handle) & GroupOrOther) != 0)
        {
            throw new IdentityException(what + " grants access to group or others.");
        }

        if (facts.Size < minBytes || facts.Size > maxBytes)
        {
            throw new IdentityException(sizeMessage);
        }

        byte[] bytes = new byte[facts.Size];
        int read = 0;
        while (read < bytes.Length)
        {
            int count = RandomAccess.Read(handle, bytes.AsSpan(read), read);
            if (count == 0)
            {
                throw new IdentityException(sizeMessage);
            }

            read += count;
        }

        return bytes;
    }

    /// <summary>Creates <paramref name="folder"/> (0700 on macOS and Linux) when nothing is there, then opens it and
    /// refuses a link, anything but a folder and (macOS and Linux) a folder owned by another uid than
    /// <paramref name="owner"/>. A folder that grants group or others access is narrowed to 0700 on its handle (it
    /// holds no key yet that others were not meant to read). Only the folder's own last part is checked; the
    /// folders above it are the user's (macOS's <c>/var</c>, for one, is a link).</summary>
    public static void PrepareFolder(string folder, uint? owner, NativePlatform platform)
    {
        SafeFileHandle? opened = OpenChecked(folder, DataFolder, platform);
        if (opened is null)
        {
            CreateOwnerOnlyFolder(folder);
            opened = OpenChecked(folder, DataFolder, platform)
                ?? throw new IdentityException("The data folder could not be opened.");
        }

        using SafeFileHandle handle = opened;
        CheckDataFolder(handle, owner, platform);
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(handle) & GroupOrOther) != 0)
        {
            File.SetUnixFileMode(handle, OwnerFolder);
        }
    }

    /// <summary>False when nothing is at <paramref name="folder"/>; otherwise refuses what
    /// <see cref="PrepareFolder"/> refuses, with the same texts. It never creates the folder and never changes its
    /// mode, and a mode that grants others access is no reason to refuse (the folder is narrowed when it is
    /// opened).</summary>
    public static bool IsDataFolder(string folder, uint? owner, NativePlatform platform)
    {
        using SafeFileHandle? handle = OpenChecked(folder, DataFolder, platform);
        if (handle is null)
        {
            return false;
        }

        CheckDataFolder(handle, owner, platform);
        return true;
    }

    /// <summary>Opens <paramref name="folder"/> and refuses (with a fixed <see cref="IdentityException"/>, "The folder
    /// is a link.", ...) a missing folder, a link, anything but a folder, (macOS and Linux) a folder owned
    /// by another uid than <paramref name="owner"/> and one that grants group or others access. Unlike
    /// <see cref="PrepareFolder"/> it never creates the folder or changes its mode.</summary>
    public static void CheckFolder(string folder, uint? owner, NativePlatform platform)
    {
        using SafeFileHandle handle = OpenChecked(folder, AnyFolder, platform)
            ?? throw new IdentityException(AnyFolder + " is missing.");
        NativeFileFacts facts = Describe(handle, AnyFolder, platform);
        if (facts.Kind == NativeFileKind.Link)
        {
            throw new IdentityException(AnyFolder + " is a link.");
        }

        if (facts.Kind != NativeFileKind.Folder)
        {
            throw new IdentityException(AnyFolder + " is not a folder.");
        }

        if (owner is not null && facts.Owner != owner)
        {
            throw new IdentityException(AnyFolder + " is owned by another user.");
        }

        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(handle) & GroupOrOther) != 0)
        {
            throw new IdentityException(AnyFolder + " grants access to group or others.");
        }
    }

    /// <summary>Creates <paramref name="folder"/> owner-only (0700 on macOS and Linux) when nothing is there; the
    /// folder above it must exist.</summary>
    public static void CreateOwnerOnlyFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, OwnerFolder);
        }
    }

    /// <summary>True when anything (a file, a folder, a link, even a dangling one) is at <paramref name="path"/>.
    /// </summary>
    public static bool Exists(string path)
    {
        return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
    }

    private static void CheckDataFolder(SafeFileHandle handle, uint? owner, NativePlatform platform)
    {
        NativeFileFacts facts = Describe(handle, DataFolder, platform);
        if (facts.Kind == NativeFileKind.Link)
        {
            throw new IdentityException("The data folder is a link.");
        }

        if (facts.Kind != NativeFileKind.Folder)
        {
            throw new IdentityException("The data folder is not a folder.");
        }

        if (owner is not null && facts.Owner != owner)
        {
            throw new IdentityException("The data folder is owned by another user.");
        }
    }

    private static SafeFileHandle? OpenChecked(string path, string what, NativePlatform platform)
    {
        try
        {
            return NativeFile.TryOpen(path, platform);
        }
        catch (PlatformNotSupportedException)
        {
            // A Unix flavour NativeFile has no flags or stat layout for: fail closed with the fixed text, so a
            // caller that catches only IdentityException does not crash.
            throw new IdentityException(what + " could not be checked.");
        }
        catch (LinkException)
        {
            throw new IdentityException(what + " is a link.");
        }
        catch (IOException)
        {
            throw new IdentityException(what + " could not be opened.");
        }
    }

    private static NativeFileFacts Describe(SafeFileHandle handle, string what, NativePlatform platform)
    {
        try
        {
            return NativeFile.Describe(handle, platform);
        }
        catch (PlatformNotSupportedException)
        {
            throw new IdentityException(what + " could not be checked.");
        }
        catch (IOException)
        {
            throw new IdentityException(what + " could not be checked.");
        }
    }
}
