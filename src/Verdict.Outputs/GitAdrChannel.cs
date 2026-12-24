using System.Globalization;
using Microsoft.Win32.SafeHandles;
using Verdict.Core;
using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>
/// Writes each decision record as a MADR-style ADR (<c>NNNN-slug.md</c>) in the configured folder of a local git work
/// tree and commits only that file. Publishing the same request again finds its file by the front-matter
/// <c>verdict-request</c> id and <c>verdict-round</c> (none: round 1): it commits it when it is not committed yet,
/// and otherwise does nothing. A record that supersedes a decision whose ADR is in the folder links both ways: the new
/// ADR names the old one, the old one's status becomes "superseded by" the new one, and one commit holds both files.
/// Every failure
/// returns a fixed text (never peer text or a path). Git runs without a shell; peer text reaches it only as file
/// content and the commit message on stdin. Behaviour: docs/outputs.md.
/// </summary>
public sealed class GitAdrChannel : IOutputChannel
{
    public const string BadRequestId = "The request id cannot be used in an ADR.";
    public const string RepositoryMissing = "The ADR repository folder does not exist.";
    public const string NotAWorkTree = "The ADR repository folder is not a git work tree.";
    public const string WrongBranch = "The ADR repository is not on the configured branch.";
    public const string FolderOutside = "The ADR folder is outside the repository.";
    public const string FolderLinked = "The ADR folder or a folder above it in the repository is a symbolic link.";
    public const string FileNotWritten = "The ADR file could not be written.";

    /// <summary>The leading bytes of an ADR read to find its <c>verdict-request</c> id.</summary>
    private const int FrontMatterBytes = 8192;

    /// <summary>A larger file in the ADR folder is not read (and so never taken as a request's ADR).</summary>
    private const long MaxAdrBytes = 1024 * 1024;

    /// <summary>The read, write and execute bits (0777) a superseded ADR keeps: never set-user-ID, set-group-ID or
    /// sticky.</summary>
    private const UnixFileMode PermissionBits =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly AdrGitChannelConfig config;
    private readonly TimeProvider time;
    private readonly GitRunner git;
    private readonly Func<ParticipantId, string?>? names;

    /// <param name="environment">Environment variables set for every git command after Verdict's own (tests use
    /// it to keep the machine's git config out).</param>
    /// <param name="names">A participant's display name for the ADR's <c>deciders</c> and <c>consulted</c> lines
    /// (<see cref="ParticipantNames"/>), asked at publish time; without it they hold short ids only.</param>
    public GitAdrChannel(
        AdrGitChannelConfig config,
        TimeProvider time,
        IReadOnlyDictionary<string, string>? environment = null,
        Func<ParticipantId, string?>? names = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        this.config = config;
        this.time = time;
        this.names = names;
        git = new GitRunner(Path.GetFullPath(config.Repository), time, environment);
    }

    public string Name => config.Name;

    public async Task<PublishResult> PublishAsync(DecisionRecord record, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!AdrDocument.IsUsableRequestId(record.Id))
        {
            return PublishResult.Failed(BadRequestId);
        }

        string repository = Path.GetFullPath(config.Repository);
        if (!Directory.Exists(repository))
        {
            return PublishResult.RetryLater(RepositoryMissing);
        }

        GitResult inside = await git.RunAsync(["rev-parse", "--is-inside-work-tree"], null, cancel);
        if (inside.Error is not null)
        {
            return PublishResult.RetryLater(inside.Error);
        }

        if (inside.ExitCode != 0 || inside.Output.Trim() != "true")
        {
            return PublishResult.RetryLater(NotAWorkTree);
        }

        if (config.Branch is not null)
        {
            GitResult head = await git.RunAsync(["symbolic-ref", "--short", "-q", "HEAD"], null, cancel);
            if (head.Error is not null)
            {
                return PublishResult.RetryLater(head.Error);
            }

            if (head.ExitCode != 0 || !string.Equals(head.Output.Trim(), config.Branch, StringComparison.Ordinal))
            {
                return PublishResult.RetryLater(WrongBranch);
            }
        }

        string folder = Path.GetFullPath(Path.Combine(repository, config.Folder));
        if (!IsUnder(folder, repository))
        {
            return PublishResult.RetryLater(FolderOutside);
        }

        if (HasLinkBelow(repository, folder))
        {
            return PublishResult.RetryLater(FolderLinked);
        }

        string? file;
        string? superseded = null;
        try
        {
            Directory.CreateDirectory(folder);
            file = FindExisting(folder, record.Id, record.Round);
            if (file is null)
            {
                int number = AdrDocument.NextNumber(
                    Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path)));
                file = Path.Combine(folder, AdrDocument.FileName(number, record.Question));
                if (!string.Equals(Path.GetDirectoryName(file), folder, StringComparison.Ordinal))
                {
                    return PublishResult.RetryLater(FolderOutside);
                }

                superseded = FindSuperseded(folder, record, Path.GetFileName(file));
                string? oldName = superseded is null ? null : Path.GetFileName(superseded);
                await WriteNewAsync(file, AdrDocument.Render(record, number, oldName, names), cancel);
            }
            else
            {
                GitResult done = await IsCommittedAsync(repository, file, cancel);
                if (done.Error is not null)
                {
                    return PublishResult.RetryLater(done.Error);
                }

                if (done.ExitCode == 0)
                {
                    return PublishResult.Published;
                }

                // Not committed yet: the superseded ADR is the one the new ADR names (an earlier run wrote it).
                string? named = ReadHead(file) is { } head ? AdrDocument.SupersedesOf(head) : null;
                superseded = named is null ? null : FindSuperseded(folder, record, Path.GetFileName(file));
                if (superseded is not null
                    && !string.Equals(Path.GetFileName(superseded), named, StringComparison.Ordinal))
                {
                    superseded = null;
                }
            }

            if (superseded is not null)
            {
                await MarkSupersededAsync(superseded, Path.GetFileName(file), cancel);
            }
        }
        catch (IOException)
        {
            return PublishResult.RetryLater(FileNotWritten);
        }
        catch (UnauthorizedAccessException)
        {
            return PublishResult.RetryLater(FileNotWritten);
        }

        return await CommitAsync(repository, file, superseded, record, cancel);
    }

    /// <summary>The ADR of the decision <paramref name="record"/> supersedes, when it is in the folder (found as
    /// <see cref="FindExisting"/> finds one), is not the new file and can be marked superseded; otherwise
    /// null.</summary>
    private static string? FindSuperseded(string folder, DecisionRecord record, string newName)
    {
        if (record.Supersedes is not { } reference || !AdrDocument.IsUsableRequestId(reference.RequestId))
        {
            return null;
        }

        string? old = FindExisting(folder, reference.RequestId, reference.Round);
        if (old is null || string.Equals(Path.GetFileName(old), newName, StringComparison.Ordinal))
        {
            return null;
        }

        return AdrDocument.MarkSuperseded(ReadAdr(old).Text, newName) is null ? null : old;
    }

    /// <summary>Changes the superseded ADR's status and adds the link to the new one (only when it is not marked
    /// yet): written to a new temp file next to it, which gets the old file's permission bits (read, write and
    /// execute, without set-user-ID, set-group-ID and sticky) on its open handle (macOS and Linux), then moved over
    /// it.</summary>
    /// <param name="beforeMode">A test seam, null in production: called with the temp file's path after the text is
    /// written and before the mode is set.</param>
    internal static async Task MarkSupersededAsync(
        string oldFile,
        string newName,
        CancellationToken cancel,
        Action<string>? beforeMode = null)
    {
        (string text, UnixFileMode? mode) = ReadAdr(oldFile);
        string? marked = AdrDocument.MarkSuperseded(text, newName);
        if (marked is null || string.Equals(marked, text, StringComparison.Ordinal))
        {
            return;
        }

        string temp = oldFile + "." + Path.GetRandomFileName() + ".tmp";
        try
        {
            await WriteNewAsync(temp, marked, cancel, stream =>
            {
                beforeMode?.Invoke(temp);
                if (mode is { } kept && !OperatingSystem.IsWindows())
                {
                    // The replaced ADR keeps the permission bits it had (the temp file is created with the default
                    // mode), without the set-user-ID, set-group-ID and sticky bits, which are dropped silently.
                    // Set on the handle the temp file was created with, never by path: an entry swapped in at the
                    // temp path in between cannot get it.
                    File.SetUnixFileMode(stream.SafeFileHandle, kept & PermissionBits);
                }
            });
            File.Move(temp, oldFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static bool IsUnder(string path, string root)
    {
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return string.Equals(path, root, StringComparison.Ordinal)
            || path.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the folder, or a folder between it and the repository, is a symbolic link (or junction): the files
    /// of the folder come from the repository, which others commit to, and a link could lead the ADR outside it.
    /// </summary>
    private static bool HasLinkBelow(string repository, string folder)
    {
        string relative = Path.GetRelativePath(repository, folder);
        if (relative == ".")
        {
            return false;
        }

        string current = repository;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (entry.LinkTarget is not null)
            {
                return true;
            }

            if (!entry.Exists)
            {
                return false;
            }

            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The ADR of the request's round: a regular <c>NNNN-*.md</c> file (no link, at most 1 MB) whose front matter, in
    /// its first 8 KB, names the request and the round (no <c>verdict-round</c>: round 1). Every other entry is
    /// skipped unread.
    /// </summary>
    private static string? FindExisting(string folder, string requestId, int round)
    {
        IEnumerable<string> files = Directory.EnumerateFiles(folder, "*.md")
            .Where(path => AdrDocument.NumberOf(Path.GetFileName(path)) is not null)
            .Order(StringComparer.Ordinal);
        foreach (string path in files)
        {
            FileInfo info = new(path);
            if (info.LinkTarget is not null
                || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || info.Length > MaxAdrBytes)
            {
                continue;
            }

            string[]? head = ReadHead(path);
            if (head is not null
                && string.Equals(AdrDocument.RequestIdOf(head), requestId, StringComparison.Ordinal)
                && AdrDocument.RoundOf(head) == round)
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>The whole text of an ADR found by <see cref="FindExisting"/>, and its file mode (null on Windows),
    /// opened once without following a link at its name and checked on that handle (a regular file, at most
    /// <see cref="MaxAdrBytes"/>), so a link or a large file swapped in after the search is never read. Throws
    /// <see cref="IOException"/> otherwise.</summary>
    private static (string Text, UnixFileMode? Mode) ReadAdr(string path)
    {
        using SafeFileHandle handle = OpenAdr(path);
        byte[] bytes = ReadFrom(handle, (int)RandomAccess.GetLength(handle));
        UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(handle);

        // As File.ReadAllText: a leading byte order mark is not part of the text.
        string text = new System.Text.UTF8Encoding(false).GetString(bytes);
        return (text.StartsWith('\uFEFF') ? text[1..] : text, mode);
    }

    /// <summary>The lines of the first <see cref="FrontMatterBytes"/> bytes of the file, read as
    /// <see cref="ReadAdr"/> reads (no link, a regular file, at most <see cref="MaxAdrBytes"/>); null when the file
    /// is not one, so a link, FIFO or device swapped in after the search is skipped and never blocks.</summary>
    private static string[]? ReadHead(string path)
    {
        byte[] bytes;
        try
        {
            using SafeFileHandle handle = OpenAdr(path);
            bytes = ReadFrom(handle, FrontMatterBytes);
        }
        catch (IOException)
        {
            return null;
        }

        return System.Text.Encoding.UTF8.GetString(bytes)
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
    }

    /// <summary>Opens an ADR without following a link at its name: a regular file of at most
    /// <see cref="MaxAdrBytes"/>, else <see cref="IOException"/>.</summary>
    private static SafeFileHandle OpenAdr(string path)
    {
        SafeFileHandle handle = RegularFile.OpenRead(path, noFollow: true);
        if (RandomAccess.GetLength(handle) > MaxAdrBytes)
        {
            handle.Dispose();
            throw new IOException("too large");
        }

        return handle;
    }

    /// <summary>Up to <paramref name="limit"/> bytes from the start of the open file.</summary>
    private static byte[] ReadFrom(SafeFileHandle handle, int limit)
    {
        byte[] buffer = new byte[limit];
        int read = 0;
        while (read < buffer.Length)
        {
            int count = RandomAccess.Read(handle, buffer.AsSpan(read), read);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        return buffer[..read];
    }

    /// <summary>Writes the text (UTF-8, no byte order mark) to a file that must not exist yet.</summary>
    /// <param name="written">Called with the stream after the text is flushed and before the file closes (the
    /// superseded ADR's mode is set there, on the open handle).</param>
    private static async Task WriteNewAsync(
        string file,
        string text,
        CancellationToken cancel,
        Action<FileStream>? written = null)
    {
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        await using FileStream stream = new(file, options);
        await using (StreamWriter writer = new(stream, new System.Text.UTF8Encoding(false), leaveOpen: true))
        {
            await writer.WriteAsync(text.AsMemory(), cancel);
        }

        if (written is not null)
        {
            await stream.FlushAsync(cancel);
            written(stream);
        }
    }

    private static string Relative(string repository, string file)
    {
        return Path.GetRelativePath(repository, file).Replace('\\', '/');
    }

    private Task<GitResult> IsCommittedAsync(string repository, string file, CancellationToken cancel)
    {
        return git.RunAsync(["cat-file", "-e", "HEAD:" + Relative(repository, file)], null, cancel);
    }

    /// <summary>Commits the new ADR, together with the superseded ADR when there is one; nothing when the new ADR is
    /// committed already.</summary>
    private async Task<PublishResult> CommitAsync(
        string repository,
        string file,
        string? superseded,
        DecisionRecord record,
        CancellationToken cancel)
    {
        string relative = Relative(repository, file);
        GitResult committed = await IsCommittedAsync(repository, file, cancel);
        if (committed.Error is not null)
        {
            return PublishResult.RetryLater(committed.Error);
        }

        if (committed.ExitCode == 0)
        {
            return PublishResult.Published;
        }

        List<string> paths = [relative];
        if (superseded is not null)
        {
            paths.Add(Relative(repository, superseded));
        }

        GitResult add = await git.RunAsync(["add", "--", .. paths], null, cancel);
        if (add.Error is not null || add.ExitCode != 0)
        {
            return PublishResult.RetryLater(add.Error ?? GitRunner.CommandFailed);
        }

        int number = AdrDocument.NumberOf(Path.GetFileName(file)) ?? 0;
        string message = "ADR " + number.ToString("D4", CultureInfo.InvariantCulture) + ": "
            + AdrDocument.SingleLine(record.Question).Trim() + "\n";
        DateTimeOffset now = time.GetUtcNow();
        GitResult commit = await git.RunAsync(
            ["commit", "--quiet", "--only", "--file=-", "--", .. paths],
            message,
            cancel,
            now);
        if (commit.Error is not null || commit.ExitCode != 0)
        {
            return PublishResult.RetryLater(commit.Error ?? GitRunner.CommandFailed);
        }

        return PublishResult.Published;
    }
}
