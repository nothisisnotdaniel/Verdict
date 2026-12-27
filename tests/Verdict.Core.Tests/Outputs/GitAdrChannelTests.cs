using Verdict.Core.Outputs;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-4 to AC-7: the ADR file in the repository, one commit with only that file, idempotency, and the
/// refusals. Each test has its own repository (git is not on the Windows runners' path here).</summary>
public sealed class GitAdrChannelTests
{
    [UnixFact]
    public async Task WritesTheAdrAndCommitsOnlyThatFile()
    {
        using GitRepo repo = new();
        File.WriteAllText(Path.Combine(repo.Path, "staged.txt"), "staged");
        repo.Git("add", "staged.txt");
        File.WriteAllText(Path.Combine(repo.Path, "untracked.txt"), "untracked");

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0001-which-database.md"], repo.AdrFiles());
        Assert.Equal(["ADR 0001: Which database?"], repo.Subjects());
        Assert.Equal(["docs/adr/0001-which-database.md"], repo.FilesOfLastCommit());
        Assert.Equal(
            AdrDocument.Render(Records.Decided(), 1),
            repo.Git("show", "HEAD:docs/adr/0001-which-database.md"));
        Assert.Equal("A  staged.txt\n?? untracked.txt\n", repo.Git("status", "--porcelain"));
    }

    [UnixFact]
    public async Task CommitMessageAndDatesComeFromTheRecordAndTheClock()
    {
        using GitRepo repo = new();

        await repo.Channel().PublishAsync(Records.With(question: "Use $(rm -rf /) `x`?"), CancellationToken.None);

        string expected = Requests.Start.ToUnixTimeSeconds() + " " + Requests.Start.ToUnixTimeSeconds();
        Assert.Equal(expected + "\n", repo.Git("log", "-1", "--format=%at %ct"));
        Assert.Equal("ADR 0001: Use $(rm -rf /) `x`?\n\n", repo.Git("log", "-1", "--format=%B"));
    }

    [UnixFact]
    public async Task NumbersFollowTheHighestPrefixInTheFolder()
    {
        using GitRepo repo = new();
        Directory.CreateDirectory(Path.Combine(repo.Path, "docs", "adr"));
        File.WriteAllText(repo.Adr("0007-older.md"), "# older\n");
        File.WriteAllText(repo.Adr("README.md"), "# ADRs\n");
        repo.Git("add", ".");
        repo.Git("commit", "-q", "-m", "start");
        GitAdrChannel channel = repo.Channel();

        await channel.PublishAsync(Records.With(id: "r1", question: "First?"), CancellationToken.None);
        await channel.PublishAsync(Records.With(id: "r2", question: "../../etc/x"), CancellationToken.None);

        Assert.Equal(["0007-older.md", "0008-first.md", "0009-etc-x.md", "README.md"], repo.AdrFiles());
        Assert.Equal(["ADR 0009: ../../etc/x", "ADR 0008: First?", "start"], repo.Subjects());
        Assert.False(File.Exists(Path.Combine(repo.Root, "etc", "x")));
    }

    [UnixFact]
    public async Task UsesTheConfiguredFolder()
    {
        using GitRepo repo = new();

        await repo.Channel(folder: "decisions/team").PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(["decisions/team/0001-which-database.md"], repo.FilesOfLastCommit());
    }

    [UnixFact]
    public async Task PublishingTheSameRequestAgainMakesNoSecondFileOrCommit()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        File.AppendAllText(repo.Adr("0001-which-database.md"), "\nEdited by hand.\n");

        PublishResult again = await channel.PublishAsync(Records.With(question: "Renamed?"), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, again.Outcome);
        Assert.Equal(["0001-which-database.md"], repo.AdrFiles());
        Assert.Single(repo.Subjects());
    }

    [UnixFact]
    public async Task AnUncommittedFileOfTheRequestIsCommittedWithItsOldNumber()
    {
        using GitRepo repo = new();
        repo.Git("commit", "-q", "--allow-empty", "-m", "start");
        Directory.CreateDirectory(Path.Combine(repo.Path, "docs", "adr"));
        File.WriteAllText(repo.Adr("0004-left-over.md"), AdrDocument.Render(Records.Decided(), 4));
        File.WriteAllText(repo.Adr("0009-other.md"), "# other\n");

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0004-left-over.md", "0009-other.md"], repo.AdrFiles());
        Assert.Equal(["ADR 0004: Which database?", "start"], repo.Subjects());
        Assert.Equal(["docs/adr/0004-left-over.md"], repo.FilesOfLastCommit());
    }

    [UnixFact]
    public async Task FailingGitCommandRetriesLaterAndTheRetryCommitsOnceWithTheSameNumber()
    {
        using GitRepo repo = new();
        string lockFile = Path.Combine(repo.Path, ".git", "index.lock");
        File.WriteAllText(lockFile, "");
        GitAdrChannel channel = repo.Channel();

        PublishResult failed = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, failed.Outcome);
        Assert.Equal("A git command failed.", failed.Error);
        Assert.Empty(repo.Subjects());

        File.Delete(lockFile);
        PublishResult retried = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, retried.Outcome);
        Assert.Equal(["ADR 0001: Which database?"], repo.Subjects());
        Assert.Equal(["0001-which-database.md"], repo.AdrFiles());
    }

    [UnixFact]
    public async Task MissingRepositoryFolderRetriesLater()
    {
        using GitRepo repo = new(init: false);
        GitAdrChannel channel = repo.Channel(repository: Path.Combine(repo.Root, "missing"));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.RepositoryMissing, result.Error);
        Assert.False(Directory.Exists(Path.Combine(repo.Root, "missing")));
    }

    [UnixFact]
    public async Task FolderThatIsNotAWorkTreeRetriesLaterAndWritesNothing()
    {
        using GitRepo repo = new(init: false);

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.NotAWorkTree, result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(repo.Path));
    }

    [UnixFact]
    public async Task HeadOnAnotherBranchRetriesLater()
    {
        using GitRepo repo = new();
        repo.Git("commit", "-q", "--allow-empty", "-m", "start");
        repo.Git("switch", "-q", "-c", "feature");

        GitAdrChannel channel = repo.Channel(branch: "main");

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.WrongBranch, result.Error);
        Assert.Equal(["start"], repo.Subjects());
        Assert.Empty(repo.AdrFiles());
    }

    [UnixFact]
    public async Task ConfiguredBranchThatHeadIsOnPublishes()
    {
        using GitRepo repo = new();

        GitAdrChannel channel = repo.Channel(branch: "main");

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Single(repo.Subjects());
    }

    [UnixFact]
    public async Task FolderOutsideTheRepositoryRetriesLaterAndWritesNothing()
    {
        using GitRepo repo = new();

        PublishResult result = await repo.Channel(folder: "../outside").PublishAsync(
            Records.Decided(),
            CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.FolderOutside, result.Error);
        Assert.False(Directory.Exists(Path.Combine(repo.Root, "outside")));
    }

    [UnixTheory]
    [InlineData("docs/adr")]
    [InlineData("docs")]
    public async Task SymlinkedAdrFolderRetriesLaterAndWritesNothingOutside(string linked)
    {
        using GitRepo repo = new();
        string outside = Path.Combine(repo.Root, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "adr"));
        string link = Path.Combine(repo.Path, linked);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateSymbolicLink(link, linked == "docs" ? outside : Path.Combine(outside, "adr"));

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.FolderLinked, result.Error);
        Assert.Empty(Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        Assert.Empty(repo.Subjects());
    }

    [UnixFact]
    public async Task SymlinkedAdrFileIsNotRead()
    {
        using GitRepo repo = new();
        Directory.CreateDirectory(Path.Combine(repo.Path, "docs", "adr"));
        File.CreateSymbolicLink(repo.Adr("0001-zero.md"), "/dev/zero");

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0001-zero.md", "0002-which-database.md"], repo.AdrFiles());
        Assert.Equal(["docs/adr/0002-which-database.md"], repo.FilesOfLastCommit());
    }

    [UnixFact]
    public async Task OversizedOrUnnumberedFilesAreNotTakenAsTheRequestsAdr()
    {
        using GitRepo repo = new();
        Directory.CreateDirectory(Path.Combine(repo.Path, "docs", "adr"));
        string frontMatter = AdrDocument.Render(Records.Decided(), 1);
        File.WriteAllText(repo.Adr("0001-huge.md"), frontMatter + new string('x', 2 * 1024 * 1024));
        File.WriteAllText(repo.Adr("planted.md"), frontMatter);

        PublishResult result = await repo.Channel().PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["docs/adr/0002-which-database.md"], repo.FilesOfLastCommit());
    }

    [Fact]
    public void ErrorTextsAreDistinct()
    {
        string[] texts =
        [
            GitAdrChannel.RepositoryMissing, GitAdrChannel.NotAWorkTree, GitAdrChannel.WrongBranch,
            GitAdrChannel.BadRequestId, GitAdrChannel.FolderOutside, GitAdrChannel.FileNotWritten,
            GitAdrChannel.FolderLinked,
            "A git command failed.",
        ];

        Assert.Equal(texts.Length, texts.Distinct(StringComparer.Ordinal).Count());
    }

    [UnixTheory]
    [InlineData("has space")]
    [InlineData("../escape")]
    [InlineData("new\nline")]
    public async Task UnusableRequestIdFailsAndWritesNothing(string id)
    {
        using GitRepo repo = new();

        PublishResult result = await repo.Channel().PublishAsync(Records.With(id: id), CancellationToken.None);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal("The request id cannot be used in an ADR.", result.Error);
        Assert.Empty(repo.AdrFiles());
        Assert.Empty(repo.Subjects());
    }

    // Job 811 AC-8: a channel with a name lookup writes and commits the looked-up names.
    [UnixFact]
    public async Task ChannelWithALookupWritesTheNamesIntoTheCommittedAdr()
    {
        using GitRepo repo = new();
        Dictionary<string, string> known = new(StringComparer.Ordinal) { ["ann"] = "Ann Example", ["eve"] = "Eve" };
        GitAdrChannel channel = repo.Channel(names: id => known.GetValueOrDefault(id.Value));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        string[] committed = repo.Git("show", "HEAD:docs/adr/0001-which-database.md").Split('\n');
        Assert.Contains("deciders: [\"Ann Example (ann)\"]", committed);
        Assert.Contains("consulted: [\"Eve (eve)\"]", committed);
    }

    // Job 811 AC-10: an old ADR with unquoted participants gets only its status line and the link when superseded.
    [UnixFact]
    public async Task OldUnquotedAdrKeepsItsDecidersLineWhenSuperseded()
    {
        using GitRepo repo = new();
        Directory.CreateDirectory(Path.Combine(repo.Path, "docs", "adr"));
        string old = "---\nstatus: accepted\ndate: 2026-12-01\ndeciders: ann, bob\nconsulted: eve\n"
            + "verdict-request: request-1\n---\n\n# Which database?\n\n## Context and Problem Statement\n\nOld.\n";
        File.WriteAllText(repo.Adr("0001-which-database.md"), old);
        repo.Git("add", ".");
        repo.Git("commit", "-q", "-m", "start");
        DecisionRecord next = Records.With(question: "Which database now?", round: 2,
            supersedes: new DecisionRef("request-1", 1));

        PublishResult result = await repo.Channel(names: _ => "Ann").PublishAsync(next, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        string expected = old
            .Replace(
                "status: accepted\n", "status: superseded by 0002-which-database-now.md\n", StringComparison.Ordinal)
            .Replace(
                "# Which database?\n",
                "# Which database?\n\nSuperseded by [ADR 0002](0002-which-database-now.md).\n",
                StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(repo.Adr("0001-which-database.md")));
        Assert.Contains("deciders: ann, bob", File.ReadAllLines(repo.Adr("0001-which-database.md")));
    }
}
