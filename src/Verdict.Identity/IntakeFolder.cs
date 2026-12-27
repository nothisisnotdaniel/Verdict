using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Native;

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
/// refused as a whole (<see cref="NotOwnerOnly"/>) and no file in it is read. The listing stops after
/// <see cref="MaxEntriesPerScan"/> entries of any kind; a folder with more is counted once
/// (<see cref="TooManyEntries"/>) until a scan lists it whole again, and only the entries listed are looked at.
/// Then the listed names that pass <see cref="PushedQuestions.IsFileName"/> are read in ordinal order, at most
/// <see cref="MaxFilesPerScan"/> per scan, each with the handle-based <see cref="OwnerOnlyFile.Read"/> checks. A
/// file whose content <see cref="PushedQuestions.Read"/> refuses is deleted; a file those checks refuse (a link, not
/// a regular file, another owner, group or other access, too large) is left in place and remembered in memory by
/// name, length and write time: it is skipped without opening, is not counted again and takes no part in the limit
/// until it changes or is gone (a name missing from a capped listing is gone only once nothing is at that name); so is
/// a file that could not be deleted (<see cref="Delete"/>). A refused folder is counted once until a scan finds it
/// owner-only again. Thread-safe.
/// </summary>
public sealed class IntakeFolder
{
    public const string NotOwnerOnly = "The intake folder is not owner-only.";

    public const string TooLarge = "The pushed file is too large.";

    public const string NotDeleted = "The pushed file could not be deleted.";

    public const string TooManyEntries = "The intake folder holds too many entries.";

    public const int MaxFilesPerScan = 100;

    public const int MaxEntriesPerScan = 1000;

    private const string What = "The pushed file";

    private readonly string path;
    private readonly uint? owner;
    private readonly NativePlatform platform;
    private readonly int maxEntries;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Stamp> kept = new(StringComparer.Ordinal);
    private bool folderRefused;
    private bool tooManyCounted;

    public IntakeFolder(string dataFolder)
        : this(dataFolder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and files (tests pass another one); null on
    /// Windows.</param>
    internal IntakeFolder(string dataFolder, uint? owner, NativePlatform platform)
        : this(dataFolder, owner, platform, MaxEntriesPerScan)
    {
    }

    /// <param name="maxEntries">The listing cap (tests pass a small one); see <see cref="MaxEntriesPerScan"/>.</param>
    internal IntakeFolder(string dataFolder, uint? owner, NativePlatform platform, int maxEntries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        path = Path.Combine(dataFolder, PushedQuestions.FolderName);
        this.owner = owner;
        this.platform = platform;
        this.maxEntries = maxEntries;
    }

    /// <summary>The intake folder's path.</summary>
    public string FolderPath => path;

    /// <summary>How many kept refusals are remembered (tests).</summary>
    internal int KeptCount
    {
        get
        {
            lock (gate)
            {
                return kept.Count;
            }
        }
    }

    /// <summary>Test-only (job 753): called with the file name before <see cref="Scan"/> reads a file, so a test
    /// can hold a scan there. Null in production; it never gets a path or any file content. Production code cannot
    /// set it: this assembly grants <c>InternalsVisibleTo</c> to the two test assemblies only
    /// (<c>Verdict.Identity.csproj</c>), not to <c>Verdict.Desktop</c>. Granting it to a production assembly would
    /// widen the reach of both hooks.</summary>
    internal Action<string>? BeforeRead { get; set; }

    /// <summary>Test-only (job 753): called with the file name before <see cref="Delete"/> deletes a file (also
    /// the delete of a file whose content a scan refuses). Null in production, and out of production code's reach
    /// as <see cref="BeforeRead"/> is; it never gets a path or any file content.</summary>
    internal Action<string>? BeforeDelete { get; set; }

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
            List<(string Name, Stamp Stamp)> entries = List(out bool capped);
            Dictionary<string, Stamp> present = entries.ToDictionary(
                entry => entry.Name, entry => entry.Stamp, StringComparer.Ordinal);
            foreach (string name in kept.Keys.ToList())
            {
                // A capped listing is partial: a name missing from it stays remembered while something is still at
                // that name, and is forgotten once it is gone, so the memory stays bounded by the folder.
                bool listed = present.TryGetValue(name, out Stamp now);
                bool gone = !listed && (!capped || !OwnerOnlyFile.Exists(Path.Combine(path, name)));
                if (gone || (listed && now != kept[name]))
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
                BeforeRead?.Invoke(name);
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

            if (!capped)
            {
                tooManyCounted = false;
            }
            else if (!tooManyCounted)
            {
                tooManyCounted = true;
                refusals.Add(TooManyEntries);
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
        BeforeDelete?.Invoke(name);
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

    /// <summary>The names <see cref="PushedQuestions.IsFileName"/> accepts, in ordinal order, with their stamps,
    /// among the first <c>maxEntries</c> entries of any kind the file system lists. The enumeration is lazy and stops
    /// there: <paramref name="capped"/> is true when it yields one more entry.</summary>
    private List<(string Name, Stamp Stamp)> List(out bool capped)
    {
        List<(string Name, Stamp Stamp)> entries = [];
        capped = false;
        int listed = 0;
        try
        {
            foreach (FileSystemInfo info in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if (listed == maxEntries)
                {
                    capped = true;
                    break;
                }

                listed++;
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
