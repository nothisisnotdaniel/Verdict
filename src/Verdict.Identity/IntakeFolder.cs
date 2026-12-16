using Verdict.Core.Identity;
using Verdict.Core.Intake;

namespace Verdict.Identity;

/// <summary>One file a scan of the intake folder took: its name and the question it holds. The caller stores the
/// question, then deletes the file (<see cref="IntakeFolder.Delete"/>).</summary>
public sealed class IntakeFile
{
    public IntakeFile(string name, PushedQuestion question)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(question);
        Name = name;
        Question = question;
    }

    public string Name { get; }

    public PushedQuestion Question { get; }
}

/// <summary>What one <see cref="IntakeFolder.Scan"/> found: the files taken and the fixed reasons of the refusals
/// counted in this scan (each kept refusal once, not again while it is unchanged).</summary>
public sealed class IntakeScan
{
    public IntakeScan(IReadOnlyList<IntakeFile> taken, IReadOnlyList<string> refusals)
    {
        Taken = taken;
        Refusals = refusals;
    }

    public IReadOnlyList<IntakeFile> Taken { get; }

    public IReadOnlyList<string> Refusals { get; }
}

/// <summary>
/// The drop folder <c>&lt;data&gt;/intake/</c> that Context pushes questions into (docs/intake.md). A missing folder
/// is created 0700. An existing one is checked first with <see cref="OwnerOnlyFile.CheckFolder"/>, which never
/// narrows its mode: a folder that is a link, not a folder, owned by another user or open to group or others is
/// refused as a whole (<see cref="NotOwnerOnly"/>) and no file in it is read. Then the names that pass
/// <see cref="PushedQuestions.IsFileName"/> are read in ordinal order, at most <see cref="MaxFilesPerScan"/> per scan,
/// each with the handle-based <see cref="OwnerOnlyFile.Read"/> checks. A file whose content
/// <see cref="PushedQuestions.Read"/> refuses is deleted; a file those checks refuse (a link, not a regular file,
/// another owner, group or other access, too large) is left in place and remembered in memory by name, length and
/// write time: it is skipped without opening, is not counted again and takes no part in the limit until it changes
/// or is gone; so is a file that could not be deleted (<see cref="Delete"/>). A refused folder is counted once until
/// a scan finds it owner-only again. Thread-safe.
/// </summary>
public sealed class IntakeFolder
{
    public const string NotOwnerOnly = "The intake folder is not owner-only.";

    public const string TooLarge = "The pushed file is too large.";

    public const string NotDeleted = "The pushed file could not be deleted.";

    public const int MaxFilesPerScan = 100;

    private const string What = "The pushed file";

    private readonly string path;
    private readonly uint? owner;
    private readonly NativePlatform platform;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Stamp> kept = new(StringComparer.Ordinal);
    private bool folderRefused;

    public IntakeFolder(string dataFolder)
        : this(dataFolder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and files (tests pass another one); null on
    /// Windows.</param>
    internal IntakeFolder(string dataFolder, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        path = Path.Combine(dataFolder, PushedQuestions.FolderName);
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>The intake folder's path.</summary>
    public string FolderPath => path;

    /// <summary>One scan; see the class summary.</summary>
    public IntakeScan Scan()
    {
        lock (gate)
        {
            List<IntakeFile> taken = [];
            List<string> refusals = [];
            if (!CheckFolder())
            {
                if (!folderRefused)
                {
                    folderRefused = true;
                    refusals.Add(NotOwnerOnly);
                }

                return new IntakeScan(taken, refusals);
            }

            folderRefused = false;
            List<(string Name, Stamp Stamp)> entries = List();
            Dictionary<string, Stamp> present = entries.ToDictionary(
                entry => entry.Name, entry => entry.Stamp, StringComparer.Ordinal);
            foreach (string name in kept.Keys.ToList())
            {
                if (!present.TryGetValue(name, out Stamp now) || now != kept[name])
                {
                    kept.Remove(name);
                }
            }

            int looked = 0;
            foreach ((string name, Stamp stamp) in entries)
            {
                if (kept.TryGetValue(name, out Stamp known) && known == stamp)
                {
                    continue;
                }

                if (looked == MaxFilesPerScan)
                {
                    break;
                }

                looked++;
                string file = Path.Combine(path, name);
                byte[] bytes;
                try
                {
                    bytes = OwnerOnlyFile.Read(
                        file, What, 0, PushedQuestions.MaxFileBytes, TooLarge, owner, platform);
                }
                catch (IdentityException error)
                {
                    if (!OwnerOnlyFile.Exists(file))
                    {
                        // Gone since the listing: nothing to count.
                        continue;
                    }

                    kept[name] = stamp;
                    refusals.Add(error.Message);
                    continue;
                }

                try
                {
                    taken.Add(new IntakeFile(name, PushedQuestions.Read(bytes)));
                }
                catch (IdentityException)
                {
                    Delete(name);
                    refusals.Add(PushedQuestions.Error);
                }
            }

            return new IntakeScan(taken, refusals);
        }
    }

    /// <summary>Deletes the file <paramref name="name"/> (a name <see cref="PushedQuestions.IsFileName"/> accepts);
    /// false when it could not be deleted. A file that could not be deleted is remembered like a kept refusal, so it
    /// is not taken or counted again while it is unchanged.</summary>
    public bool Delete(string name)
    {
        if (!PushedQuestions.IsFileName(name))
        {
            return false;
        }

        string file = Path.Combine(path, name);
        lock (gate)
        {
            try
            {
                File.Delete(file);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                kept[name] = StampOf(new FileInfo(file));
                return false;
            }
        }
    }

    /// <summary>Creates a missing folder 0700, then checks it; false when it is refused or cannot be made.</summary>
    private bool CheckFolder()
    {
        try
        {
            if (!OwnerOnlyFile.Exists(path))
            {
                OwnerOnlyFile.CreateOwnerOnlyFolder(path);
            }

            OwnerOnlyFile.CheckFolder(path, owner, platform);
            return true;
        }
        catch (Exception error) when (error is IdentityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The names <see cref="PushedQuestions.IsFileName"/> accepts, in ordinal order, with their stamps.
    /// </summary>
    private List<(string Name, Stamp Stamp)> List()
    {
        List<(string Name, Stamp Stamp)> entries = [];
        try
        {
            foreach (FileSystemInfo info in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if (PushedQuestions.IsFileName(info.Name))
                {
                    entries.Add((info.Name, StampOf(info)));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        entries.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        return entries;
    }

    private static Stamp StampOf(FileSystemInfo info)
    {
        try
        {
            long length = info is FileInfo file ? file.Length : -1;
            return new Stamp(length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new Stamp(-1, -1);
        }
    }

    /// <summary>A file's length and last write time: a kept refusal is looked at anew once either changes.</summary>
    private readonly record struct Stamp
    {
        public Stamp(long length, long writeTicks)
        {
            Length = length;
            WriteTicks = writeTicks;
        }

        public long Length { get; }

        public long WriteTicks { get; }
    }
}
