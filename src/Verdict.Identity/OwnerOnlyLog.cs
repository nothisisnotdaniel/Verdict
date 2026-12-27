using System.Text;
using Microsoft.Win32.SafeHandles;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>A short text log in the data folder (the desktop's <c>update.log</c>, docs/update.md): each
/// <see cref="Append"/> adds one line and keeps only the newest lines. The file is written owner-only from creation
/// (0600 on macOS and Linux) to <c>&lt;file&gt;.new</c> and moved over the old one, so a write never goes through a
/// link. A link, a folder, a FIFO or a device in its place is left alone. A regular file that cannot be read as the
/// log (too large, not UTF-8, open to group or others) is started over.</summary>
public sealed class OwnerOnlyLog
{
    private const string What = "The log file";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly string path;
    private readonly int maxLines;
    private readonly long maxBytes;
    private readonly NativePlatform platform;

    public OwnerOnlyLog(string folder, string fileName, int maxLines, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLines, 1);
        path = Path.Combine(folder, fileName);
        this.maxLines = maxLines;
        this.maxBytes = maxBytes;
        platform = NativePlatform.Current;
    }

    /// <summary>The log file's path.</summary>
    public string FilePath => path;

    /// <summary>Appends <paramref name="line"/> (no line break in it) and drops the oldest lines beyond the limit.
    /// False, with nothing changed, when a link or anything but a regular file is at the path. A failed write
    /// throws (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>,
    /// <see cref="IdentityException"/>).</summary>
    public bool Append(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        List<string> lines = [];
        if (OwnerOnlyFile.Exists(path))
        {
            if (!IsRegular())
            {
                return false;
            }

            lines = Existing();
        }

        lines.Add(line.Replace('\r', ' ').Replace('\n', ' '));
        if (lines.Count > maxLines)
        {
            lines.RemoveRange(0, lines.Count - maxLines);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
        string temporary = path + ".new";
        File.Delete(temporary);
        KeyStore.CreateOwnerOnly(temporary, bytes);
        // Checked again just before the rename, so the window is small. A link put there in between is replaced by
        // the rename, never written through (rename does not follow links): a same-user race in the owner's folder.
        if (OwnerOnlyFile.Exists(path) && !IsRegular())
        {
            File.Delete(temporary);
            return false;
        }

        File.Move(temporary, path, overwrite: true);
        return true;
    }

    private bool IsRegular()
    {
        try
        {
            using SafeFileHandle? handle = NativeFile.TryOpen(path, platform);
            return handle is null || NativeFile.Describe(handle, platform).Kind == NativeFileKind.Regular;
        }
        catch (LinkException)
        {
            return false;
        }
    }

    private List<string> Existing()
    {
        try
        {
            byte[] bytes = OwnerOnlyFile.Read(path, What, 0, maxBytes, What + " is too large.", null, platform);
            return StrictUtf8.GetString(bytes).Split('\n').Where(text => text.Length > 0).ToList();
        }
        catch (Exception error) when (error is IdentityException or DecoderFallbackException)
        {
            return [];
        }
    }
}
