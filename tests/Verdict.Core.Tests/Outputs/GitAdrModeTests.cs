using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Verdict.Core.Outputs;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 755: the superseded ADR's mode is set on the open handle of the temp file Verdict wrote, never by
/// path. AC-1 is <see cref="GitAdrRoundTests.SupersededAdrKeepsItsFileMode"/>. Each test has its own temp folder
/// (or repository).</summary>
public sealed class GitAdrModeTests : IDisposable
{
    private const string OldName = "0001-which-database.md";
    private const string NewName = "0002-which-database-now.md";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerWrites = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private static readonly DateTime Written = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("verdict-adr-mode-");
    private readonly string oldFile;
    private readonly string oldText = AdrDocument.Render(Records.Decided(), 1);

    public GitAdrModeTests()
    {
        oldFile = Path.Combine(folder.FullName, OldName);
        File.WriteAllText(oldFile, oldText);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (string path in Directory.EnumerateFiles(folder.FullName))
            {
                File.SetUnixFileMode(path, OwnerOnly);
            }
        }

        folder.Delete(recursive: true);
    }

    // AC-2
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task SupersededAdrWithoutAWriteBitKeepsItsFileMode()
    {
        using GitRepo repo = new();
        GitAdrChannel channel = repo.Channel();
        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        File.SetUnixFileMode(repo.Adr(OldName), ReadOnly);
        DecisionRecord roundTwo =
            Records.With(question: "Which database now?", round: 2, supersedes: new DecisionRef("request-1", 1));

        PublishResult result = await channel.PublishAsync(roundTwo, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Contains("status: superseded by " + NewName, File.ReadAllLines(repo.Adr(OldName)));
        Assert.Equal(ReadOnly, File.GetUnixFileMode(repo.Adr(OldName)));
        File.SetUnixFileMode(repo.Adr(OldName), OwnerOnly);
    }

    // AC-3: with the mode set by path, the file swapped in at the temp path would get the old ADR's mode.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task EntrySwappedInAtTheTempPathNeverGetsTheMode()
    {
        File.SetUnixFileMode(oldFile, OwnerWrites);
        string aside = Path.Combine(folder.FullName, "aside");
        int calls = 0;

        await GitAdrChannel.MarkSupersededAsync(
            oldFile,
            NewName,
            CancellationToken.None,
            temp =>
            {
                calls++;
                File.Move(temp, aside);

                // Not the old ADR's mode yet, so the mode asserted below can only come from the channel.
                File.SetUnixFileMode(aside, OwnerOnly);
                File.WriteAllText(temp, "swapped in");
                File.SetUnixFileMode(temp, OwnerOnly);
            });

        Assert.Equal(1, calls);
        Assert.Equal(OwnerWrites, File.GetUnixFileMode(aside));
        Assert.Equal(Marked(), File.ReadAllText(aside));

        // The move by path (out of scope) put the swapped-in file at the old ADR's path: its mode is untouched.
        Assert.Equal("swapped in", File.ReadAllText(oldFile));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(oldFile));
        Assert.Equal([OldName, "aside"], Entries());
    }

    // AC-4
    [Fact]
    public async Task MarkedAdrReplacesTheOldOneAndNoTempFileStays()
    {
        await GitAdrChannel.MarkSupersededAsync(oldFile, NewName, CancellationToken.None);

        Assert.Equal([OldName], Entries());
        string marked = File.ReadAllText(oldFile);
        Assert.Equal(Marked(), marked);
        Assert.Contains("status: superseded by " + NewName + "\n", marked, StringComparison.Ordinal);
        Assert.Contains("\nSuperseded by [ADR 0002](" + NewName + ").\n", marked, StringComparison.Ordinal);
    }

    // AC-5
    [Fact]
    public async Task FailureBeforeTheModeLeavesTheOldAdrAndNoTempFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(oldFile, ReadOnly);
        }

        IOException failure = new("test");
        string? seen = null;

        IOException thrown = await Assert.ThrowsAsync<IOException>(() => GitAdrChannel.MarkSupersededAsync(
            oldFile,
            NewName,
            CancellationToken.None,
            temp =>
            {
                seen = temp;
                Assert.True(File.Exists(temp));
                throw failure;
            }));

        Assert.Same(failure, thrown);
        Assert.NotNull(seen);
        Assert.EndsWith(".tmp", seen, StringComparison.Ordinal);
        Assert.Equal([OldName], Entries());
        Assert.Equal(oldText, File.ReadAllText(oldFile));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(ReadOnly, File.GetUnixFileMode(oldFile));
        }
    }

    // AC-6
    [Fact]
    public async Task AdrThatIsMarkedAlreadyIsNotRewritten()
    {
        File.WriteAllText(oldFile, Marked());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(oldFile, ReadOnly);
        }

        File.SetLastWriteTimeUtc(oldFile, Written);
        byte[] before = File.ReadAllBytes(oldFile);
        int calls = 0;

        await GitAdrChannel.MarkSupersededAsync(oldFile, NewName, CancellationToken.None, temp => calls++);

        Assert.Equal(0, calls);
        Assert.Equal(before, File.ReadAllBytes(oldFile));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(oldFile));
        Assert.Equal([OldName], Entries());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(ReadOnly, File.GetUnixFileMode(oldFile));
        }
    }

    // AC-7
    [Fact]
    public void ChannelSetsAFileModeOnlyOnAHandle()
    {
        string source = RepoFiles.ReadText("src", "Verdict.Outputs", "GitAdrChannel.cs");

        string[] targets = Regex.Matches(source, @"SetUnixFileMode\s*\(\s*([^,)]*)")
            .Select(match => match.Groups[1].Value.Trim())
            .ToArray();

        Assert.NotEmpty(targets);
        Assert.All(targets, target => Assert.True(
            target.EndsWith(".SafeFileHandle", StringComparison.Ordinal),
            "GitAdrChannel.cs sets a file mode on '" + target + "'. Pass the stream's handle directly "
            + "(stream.SafeFileHandle), never a path: this check reads only the first argument's text."));
    }

    private string Marked()
    {
        string marked = oldText
            .Replace("status: accepted\n", "status: superseded by " + NewName + "\n", StringComparison.Ordinal)
            .Replace(
                "# Which database?\n",
                "# Which database?\n\nSuperseded by [ADR 0002](" + NewName + ").\n",
                StringComparison.Ordinal);
        Assert.NotEqual(oldText, marked);
        return marked;
    }

    private string[] Entries()
    {
        return Directory.EnumerateFileSystemEntries(folder.FullName)
            .Select(path => Path.GetFileName(path)!)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
