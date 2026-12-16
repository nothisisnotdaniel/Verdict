using System.Net.Sockets;
using System.Runtime.Versioning;
using Verdict.Core.Outputs;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 727 AC-3 to AC-7: a FIFO or a socket in the ADR folder (or as the folder) never blocks a publish, is
/// never read and never committed. Every publish runs within <see cref="Waits.BackgroundWorkLimit"/>, so one that
/// blocks fails the test with the case's name instead of hanging the run. Each test has its own repository.</summary>
public sealed class GitAdrSpecialFileTests
{
    // AC-3, AC-7
    [UnixFact]
    public async Task FifoAndSocketWithAdrNamesAreSkippedAndNotCommitted()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await Publish(channel, Records.Decided(), "round 1 before the special files");
        string fifo = repo.Adr("0002-pipe.md");
        string sock = repo.Adr("0003-sock.md");
        SpecialFiles.MakeFifo(fifo);
        using Socket socket = SpecialFiles.MakeSocket(sock);

        PublishResult result = await Publish(channel, Records.With(round: 2), "round 2 next to a FIFO and a socket");

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Contains("verdict-round: 2", File.ReadAllLines(repo.Adr("0004-which-database.md")));
        Assert.Equal(
            ["0001-which-database.md", "0002-pipe.md", "0003-sock.md", "0004-which-database.md"],
            repo.AdrFiles());
        Assert.Equal(["docs/adr/0004-which-database.md"], repo.FilesOfLastCommit());
        Assert.True(File.Exists(fifo));
        Assert.True(new FileInfo(sock).Exists);
    }

    // AC-4, AC-7
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task RerunBeforeTheCommitSkipsAFifo()
    {
        using GitRepo repo = new();
        string hook = Path.Combine(repo.Path, ".git", "hooks", "pre-commit");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        GitAdrChannel channel = repo.Channel();

        PublishResult failed = await Publish(channel, Records.Decided(), "the publish the hook stops");

        Assert.Equal(PublishOutcome.RetryLater, failed.Outcome);
        Assert.Equal(GitRunner.CommandFailed, failed.Error);
        Assert.Equal(["0001-which-database.md"], repo.AdrFiles());
        Assert.Empty(repo.Subjects());

        string fifo = repo.Adr("0002-pipe.md");
        SpecialFiles.MakeFifo(fifo);
        File.Delete(hook);

        PublishResult result = await Publish(channel, Records.Decided(), "the rerun next to a FIFO");

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["ADR 0001: Which database?"], repo.Subjects());
        Assert.Equal(["docs/adr/0001-which-database.md"], repo.FilesOfLastCommit());
        Assert.True(File.Exists(fifo));
    }

    // AC-5, AC-7
    [UnixFact]
    public async Task SupersededAdrReplacedByAFifoIsNotLinked()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await Publish(channel, Records.Decided(), "round 1 before the FIFO");
        string old = repo.Adr("0001-which-database.md");
        File.Delete(old);
        SpecialFiles.MakeFifo(old);
        DecisionRecord next = Records.With(
            question: "Which database now?", round: 2, supersedes: new DecisionRef("request-1", 1));

        PublishResult result = await Publish(channel, next, "a supersede whose old ADR is a FIFO");

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0001-which-database.md", "0002-which-database-now.md"], repo.AdrFiles());
        string[] created = File.ReadAllLines(repo.Adr("0002-which-database-now.md"));
        Assert.Contains("verdict-round: 2", created);
        Assert.DoesNotContain(created, line => line.StartsWith("supersedes:", StringComparison.Ordinal));
        Assert.DoesNotContain(created, line => line.Contains("Supersedes", StringComparison.Ordinal));
        Assert.Equal(["docs/adr/0002-which-database-now.md"], repo.FilesOfLastCommit());
        Assert.True(File.Exists(old));
        Assert.Equal(0, new FileInfo(old).Length);
    }

    // AC-6, AC-7
    [UnixFact]
    public async Task AdrFolderThatIsAFifoIsRefused()
    {
        using GitRepo repo = new();
        string docs = Path.Combine(repo.Path, "docs");
        Directory.CreateDirectory(docs);
        string folder = Path.Combine(docs, "adr");
        SpecialFiles.MakeFifo(folder);
        GitAdrChannel channel = repo.Channel();

        PublishResult result = await Publish(channel, Records.Decided(), "a publish into a FIFO folder");

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(GitAdrChannel.FileNotWritten, result.Error);
        Assert.Equal([folder], Directory.GetFileSystemEntries(docs));
        Assert.True(File.Exists(folder));
        Assert.Empty(repo.Subjects());
    }

    /// <summary>Publishes within <see cref="Waits.BackgroundWorkLimit"/>; a publish that blocks fails the test with
    /// <paramref name="what"/> in the message.</summary>
    internal static Task<PublishResult> Publish(GitAdrChannel channel, DecisionRecord record, string what)
    {
        return Waits.Within(() => channel.PublishAsync(record, CancellationToken.None), what);
    }
}
