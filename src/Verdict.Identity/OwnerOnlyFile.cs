using Microsoft.Win32.SafeHandles;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Reads a file that must be a regular, owner-only file (the key files and peers.json). Refuses, with a
/// fixed <see cref="IdentityException"/>, a link, a folder, a FIFO or device (they show 0 bytes before opening, so
/// the size check refuses them before an open could block, and a handle that cannot seek is refused after it), a
/// file whose mode grants group or others any access (macOS and Linux) and a size outside the allowed range. The
/// mode and size are checked again on the open handle.</summary>
internal static class OwnerOnlyFile
{
    public const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <param name="what">"A key file" or "The peer file": the start of each fixed message.</param>
    /// <param name="sizeMessage">The message for a size outside <paramref name="minBytes"/> to
    /// <paramref name="maxBytes"/>.</param>
    public static byte[] Read(string path, string what, long minBytes, long maxBytes, string sizeMessage)
    {
        FileInfo file = new(path);
        if (file.LinkTarget is not null)
        {
            throw new IdentityException(what + " is a link.");
        }

        if (Directory.Exists(path))
        {
            throw new IdentityException(what + " is not a regular file.");
        }

        if (file.Length < minBytes || file.Length > maxBytes)
        {
            throw new IdentityException(sizeMessage);
        }

        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(handle) & GroupOrOther) != 0)
        {
            throw new IdentityException(what + " grants access to group or others.");
        }

        try
        {
            long length = RandomAccess.GetLength(handle);
            if (length < minBytes || length > maxBytes)
            {
                throw new IdentityException(sizeMessage);
            }

            byte[] bytes = new byte[length];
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
        catch (NotSupportedException)
        {
            throw new IdentityException(what + " is not a regular file.");
        }
    }
}
