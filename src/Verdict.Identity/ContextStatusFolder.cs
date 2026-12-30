using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>
/// The folder <c>&lt;data&gt;/context-status/</c> that Context reads (docs/context-status.md): one
/// <c>&lt;request id&gt;.json</c> per request or draft that came from Context. The first write creates a missing folder
/// 0700. An existing one is checked with <see cref="OwnerOnlyFile.CheckFolder"/>, which never changes its mode: a
/// folder that is a link, not a folder, owned by another user or open to group or others is refused, and nothing in it
/// is read or written. A file is written 0600 as <c>&lt;id&gt;.tmp</c> and renamed, which replaces a link and never
/// writes to its target. Nothing here throws for a file problem: the caller tries again later. Not thread-safe.
/// </summary>
public sealed class ContextStatusFolder
{
    private const string What = "The status file";

    private readonly string path;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    public ContextStatusFolder(string dataFolder)
        : this(dataFolder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and files (tests pass another one); null on
    /// Windows.</param>
    internal ContextStatusFolder(string dataFolder, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        path = Path.Combine(dataFolder, QuestionStatuses.FolderName);
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>The status folder's path.</summary>
    public string FolderPath => path;

    /// <summary>Every valid status in the folder (none when it is missing), or null when the folder is refused or
    /// cannot be listed. A file that is refused, broken or named after another request is left out, so the caller
    /// writes it anew.</summary>
    public IReadOnlyList<QuestionStatus>? ReadAll()
    {
        try
        {
            if (!OwnerOnlyFile.Exists(path))
            {
                return [];
            }

            OwnerOnlyFile.CheckFolder(path, owner, platform);
            List<QuestionStatus> statuses = [];
            foreach (string file in Directory.EnumerateFileSystemEntries(path))
            {
                if (QuestionStatuses.IsFileName(Path.GetFileName(file)) && ReadFile(file) is { } status)
                {
                    statuses.Add(status);
                }
            }

            return statuses;
        }
        catch (Exception error) when (IsFileError(error))
        {
            return null;
        }
    }

    /// <summary>Writes the status over the file of its request; false when the folder is refused or the file could
    /// not be written (the old file stays).</summary>
    public bool Write(QuestionStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        string file = Path.Combine(path, QuestionStatuses.FileName(status.Request));
        string temporary = Path.Combine(path, status.Request + ".tmp");
        try
        {
            if (!OwnerOnlyFile.Exists(path))
            {
                OwnerOnlyFile.CreateOwnerOnlyFolder(path);
            }

            OwnerOnlyFile.CheckFolder(path, owner, platform);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return false;
        }

        try
        {
            File.Delete(temporary);
            KeyStore.CreateOwnerOnly(temporary, QuestionStatuses.Write(status));
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (IsFileError(error))
        {
            DeleteQuietly(temporary);
            return false;
        }
    }

    private static bool IsFileError(Exception error)
    {
        return error is IdentityException or IOException or UnauthorizedAccessException;
    }

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (IsFileError(error))
        {
            // The next write deletes it first.
        }
    }

    private QuestionStatus? ReadFile(string file)
    {
        try
        {
            QuestionStatus status = QuestionStatuses.Read(OwnerOnlyFile.Read(
                file, What, 1, QuestionStatuses.MaxFileBytes, QuestionStatuses.Error, owner, platform));
            return string.Equals(
                status.Request, Path.GetFileNameWithoutExtension(file), StringComparison.Ordinal)
                ? status
                : null;
        }
        catch (Exception error) when (IsFileError(error))
        {
            return null;
        }
    }
}
