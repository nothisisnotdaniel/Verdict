using System.Runtime.Versioning;
using Verdict.Core.Outputs;
using Verdict.Core.Tests.Identity;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 709 AC-8 to AC-10: an ADR per decision round, and the two-way links between a superseding ADR and
/// the one it supersedes, in one commit. Each test has its own repository.</summary>
public sealed class GitAdrRoundTests
{
    private static readonly DecisionRecord RoundTwo =
        Records.With(question: "Which database now?", round: 2, supersedes: new DecisionRef("request-1", 1));

    // AC-8
    [UnixFact]
    public async Task RoundTwoGetsItsOwnAdrWithVerdictRound()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);

        PublishResult result = await channel.PublishAsync(Records.With(round: 2), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0001-which-database.md", "0002-which-database.md"], repo.AdrFiles());
        string[] head = File.ReadAllLines(repo.Adr("0002-which-database.md"));
        Assert.Contains("verdict-request: request-1", head);
        Assert.Contains("verdict-round: 2", head);
        Assert.DoesNotContain(File.ReadAllLines(repo.Adr("0001-which-database.md")), line => line.StartsWith(
            "verdict-round:", StringComparison.Ordinal));
        Assert.Equal(2, AdrDocument.RoundOf(head));
        Assert.Equal(1, AdrDocument.RoundOf(File.ReadAllLines(repo.Adr("0001-which-database.md"))));
    }

    // AC-9
    [UnixFact]
    public async Task SupersedingAdrLinksBothWaysInOneCommit()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        string oldText = File.ReadAllText(repo.Adr("0001-which-database.md"));

        PublishResult result = await channel.PublishAsync(RoundTwo, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["0001-which-database.md", "0002-which-database-now.md"], repo.AdrFiles());
        Assert.Equal(["ADR 0002: Which database now?", "ADR 0001: Which database?"], repo.Subjects());
        Assert.Equal(
            ["docs/adr/0001-which-database.md", "docs/adr/0002-which-database-now.md"],
            repo.FilesOfLastCommit().Order(StringComparer.Ordinal));
        Assert.Equal(
            AdrDocument.Render(RoundTwo, 2, "0001-which-database.md"),
            File.ReadAllText(repo.Adr("0002-which-database-now.md")));
        string[] created = File.ReadAllLines(repo.Adr("0002-which-database-now.md"));
        Assert.Contains("supersedes: 0001-which-database.md", created);
        Assert.Contains("Supersedes [ADR 0001](0001-which-database.md).", created);

        string marked = File.ReadAllText(repo.Adr("0001-which-database.md"));
        string expected = oldText
            .Replace(
                "status: accepted\n", "status: superseded by 0002-which-database-now.md\n", StringComparison.Ordinal)
            .Replace(
                "# Which database?\n",
                "# Which database?\n\nSuperseded by [ADR 0002](0002-which-database-now.md).\n",
                StringComparison.Ordinal);
        Assert.NotEqual(oldText, expected);
        Assert.Equal(expected, marked);
        Assert.Equal("", repo.Git("status", "--porcelain"));
    }

    // AC-9 (PR #14 nit 3): the marked ADR keeps the file mode it had.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task SupersededAdrKeepsItsFileMode()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(repo.Adr("0001-which-database.md"), mode);

        PublishResult result = await channel.PublishAsync(RoundTwo, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Contains(
            "status: superseded by 0002-which-database-now.md",
            File.ReadAllLines(repo.Adr("0001-which-database.md")));
        Assert.Equal(mode, File.GetUnixFileMode(repo.Adr("0001-which-database.md")));
    }

    // AC-8 (PR #14 nit 1): a FIFO with an ADR name is skipped without being read, so it never blocks the publish.
    [UnixFact]
    public async Task FifoWithAnAdrNameIsSkipped()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await GitAdrSpecialFileTests.Publish(channel, Records.Decided(), "round 1 before the FIFO");
        SpecialFiles.MakeFifo(repo.Adr("0002-pipe.md"));

        // Job 727 AC-7: a publish that blocks fails the test instead of hanging the run.
        PublishResult result = await GitAdrSpecialFileTests.Publish(
            channel, Records.With(round: 2), "round 2 next to a FIFO");

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Contains("verdict-round: 2", File.ReadAllLines(repo.Adr("0003-which-database.md")));
    }

    // AC-9: a rerun after the commit changes nothing.
    [UnixFact]
    public async Task RerunAfterTheCommitChangesNothing()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        await channel.PublishAsync(RoundTwo, CancellationToken.None);
        string oldText = File.ReadAllText(repo.Adr("0001-which-database.md"));
        string newText = File.ReadAllText(repo.Adr("0002-which-database-now.md"));

        PublishResult again = await channel.PublishAsync(RoundTwo, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, again.Outcome);
        Assert.Equal(2, repo.Subjects().Length);
        Assert.Equal(oldText, File.ReadAllText(repo.Adr("0001-which-database.md")));
        Assert.Equal(newText, File.ReadAllText(repo.Adr("0002-which-database-now.md")));
        Assert.Equal(["0001-which-database.md", "0002-which-database-now.md"], repo.AdrFiles());
    }

    // AC-9: another request that supersedes a decision links to that decision's ADR the same way.
    [UnixFact]
    public async Task AnotherRequestSupersedesADecision()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        DecisionRecord other = Records.With(
            id: "request-7", question: "Which store?", supersedes: new DecisionRef("request-1", 1));

        PublishResult result = await channel.PublishAsync(other, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Contains(
            "status: superseded by 0002-which-store.md", File.ReadAllLines(repo.Adr("0001-which-database.md")));
        Assert.Contains(
            "Supersedes [ADR 0001](0001-which-database.md).", File.ReadAllLines(repo.Adr("0002-which-store.md")));
        Assert.Equal(2, repo.FilesOfLastCommit().Length);
    }

    // AC-10
    [UnixFact]
    public async Task SupersededAdrNotInTheFolder_WritesWithoutLinksAndTouchesNothingElse()
    {
        using GitRepo repo = new();
        Directory.CreateDirectory(System.IO.Path.Combine(repo.Path, "docs", "adr"));
        File.WriteAllText(repo.Adr("0003-other.md"), AdrDocument.Render(Records.With(id: "request-3"), 3));
        repo.Git("add", ".");
        repo.Git("commit", "-q", "-m", "start");

        PublishResult result = await repo.Channel().PublishAsync(RoundTwo, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(["docs/adr/0004-which-database-now.md"], repo.FilesOfLastCommit());
        string text = File.ReadAllText(repo.Adr("0004-which-database-now.md"));
        Assert.Equal(AdrDocument.Render(RoundTwo, 4), text);
        Assert.DoesNotContain("upersede", text, StringComparison.Ordinal);
        Assert.Equal(
            AdrDocument.Render(Records.With(id: "request-3"), 3), File.ReadAllText(repo.Adr("0003-other.md")));
        Assert.Equal("", repo.Git("status", "--porcelain"));
    }

    // AC-8: an ADR with a verdict-round that is not a number is never taken as a round's ADR.
    [Fact]
    public void RoundOfReadsTheFrontMatter()
    {
        Assert.Equal(1, AdrDocument.RoundOf(["---", "verdict-request: r", "---"]));
        Assert.Equal(3, AdrDocument.RoundOf(["---", "verdict-round: 3", "---"]));
        Assert.Equal(0, AdrDocument.RoundOf(["---", "verdict-round: two", "---"]));
        Assert.Equal(0, AdrDocument.RoundOf(["---", "verdict-round: 0", "---"]));
    }

    // AC-9: marking keeps Windows line ends and is the same text when marked already; no status line: null.
    [Fact]
    public void MarkSupersededKeepsLineEndsAndIsIdempotent()
    {
        string text = "---\r\nstatus: accepted\r\nverdict-request: r\r\n---\r\n\r\n# Q?\r\n\r\nBody\r\n";

        string? marked = AdrDocument.MarkSuperseded(text, "0002-q.md");

        Assert.Equal(
            "---\r\nstatus: superseded by 0002-q.md\r\nverdict-request: r\r\n---\r\n\r\n# Q?\r\n\r\n"
            + "Superseded by [ADR 0002](0002-q.md).\r\n\r\nBody\r\n",
            marked);
        Assert.Equal(marked, AdrDocument.MarkSuperseded(marked!, "0002-q.md"));
        Assert.Null(AdrDocument.MarkSuperseded("# Q?\n", "0002-q.md"));
        Assert.Throws<ArgumentException>(() => AdrDocument.MarkSuperseded(text, "../0002-q.md"));
    }
}
