using System.Globalization;
using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>
/// Writes each decision record as a MADR-style ADR (<c>NNNN-slug.md</c>) in the configured folder of a local git work
/// tree and commits only that file. Publishing the same request again finds its file by the front-matter
/// <c>verdict-request</c> id: it commits it when it is not committed yet, and otherwise does nothing. Every failure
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
    public const string FileNotWritten = "The ADR file could not be written.";

    /// <summary>The leading lines of an ADR read to find its <c>verdict-request</c> id.</summary>
    private const int FrontMatterLines = 40;

    private readonly AdrGitChannelConfig config;
    private readonly TimeProvider time;
    private readonly GitRunner git;

    /// <param name="environment">Environment variables set for every git command after Verdict's own (tests use
    /// it to keep the machine's git config out).</param>
    public GitAdrChannel(
        AdrGitChannelConfig config,
        TimeProvider time,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        this.config = config;
        this.time = time;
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

        string? file;
        try
        {
            Directory.CreateDirectory(folder);
            file = FindExisting(folder, record.Id);
            if (file is null)
            {
                int number = AdrDocument.NextNumber(
                    Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path)));
                file = Path.Combine(folder, AdrDocument.FileName(number, record.Question));
                if (!string.Equals(Path.GetDirectoryName(file), folder, StringComparison.Ordinal))
                {
                    return PublishResult.RetryLater(FolderOutside);
                }

                await WriteNewAsync(file, AdrDocument.Render(record, number), cancel);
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

        return await CommitAsync(repository, file, record, cancel);
    }

    private static bool IsUnder(string path, string root)
    {
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return string.Equals(path, root, StringComparison.Ordinal)
            || path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string? FindExisting(string folder, string requestId)
    {
        IEnumerable<string> files = Directory.EnumerateFiles(folder, "*.md")
            .Order(StringComparer.Ordinal);
        foreach (string path in files)
        {
            string? id = AdrDocument.RequestIdOf(File.ReadLines(path).Take(FrontMatterLines));
            if (string.Equals(id, requestId, StringComparison.Ordinal))
            {
                return path;
            }
        }

        return null;
    }

    private static async Task WriteNewAsync(string file, string text, CancellationToken cancel)
    {
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        await using FileStream stream = new(file, options);
        await using StreamWriter writer = new(stream, new System.Text.UTF8Encoding(false));
        await writer.WriteAsync(text.AsMemory(), cancel);
    }

    private async Task<PublishResult> CommitAsync(
        string repository,
        string file,
        DecisionRecord record,
        CancellationToken cancel)
    {
        string relative = Path.GetRelativePath(repository, file).Replace('\\', '/');
        GitResult committed = await git.RunAsync(["cat-file", "-e", "HEAD:" + relative], null, cancel);
        if (committed.Error is not null)
        {
            return PublishResult.RetryLater(committed.Error);
        }

        if (committed.ExitCode == 0)
        {
            return PublishResult.Published;
        }

        GitResult add = await git.RunAsync(["add", "--", relative], null, cancel);
        if (add.Error is not null || add.ExitCode != 0)
        {
            return PublishResult.RetryLater(add.Error ?? GitRunner.CommandFailed);
        }

        int number = AdrDocument.NumberOf(Path.GetFileName(file)) ?? 0;
        string message = "ADR " + number.ToString("D4", CultureInfo.InvariantCulture) + ": "
            + AdrDocument.SingleLine(record.Question).Trim() + "\n";
        DateTimeOffset now = time.GetUtcNow();
        GitResult commit = await git.RunAsync(
            ["commit", "--quiet", "--only", "--file=-", "--", relative],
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
