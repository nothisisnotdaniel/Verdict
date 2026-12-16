using System.Runtime.Versioning;
using Verdict.Core.Outputs;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-5: the <c>context</c> channel drops one decision file per request into its folder.</summary>
public sealed class ContextDropChannelTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-context-");

    public void Dispose()
    {
        TempFolders.Delete(temp.FullName);
    }

    [Fact]
    public async Task WritesTheDecisionJsonAndCreatesAMissingFolder()
    {
        string folder = Path.Combine(temp.FullName, "inbox", "verdict");
        DecisionRecord record = Records.Rich();

        PublishResult result = await Channel(folder).PublishAsync(record, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Null(result.Error);
        Assert.Equal(["request-9.json"], Files(folder));
        Assert.Equal(DecisionJson.Write(record), File.ReadAllBytes(Path.Combine(folder, "request-9.json")));
    }

    [Fact]
    public async Task AnExistingFileMeansPublishedAndIsNotOverwritten()
    {
        string folder = temp.FullName;
        string file = Path.Combine(folder, "request-1.json");
        File.WriteAllText(file, "already there");

        PublishResult result = await Channel(folder).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal("already there", File.ReadAllText(file));
        Assert.Equal(["request-1.json"], Files(folder));
    }

    [Fact]
    public async Task PublishingTwiceWritesOneFile()
    {
        ContextDropChannel channel = Channel(temp.FullName);

        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        PublishResult again = await channel.PublishAsync(Records.With(question: "Changed?"), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, again.Outcome);
        Assert.Equal(["request-1.json"], Files(temp.FullName));
        Assert.Equal("Which database?", DecisionJson.Read(File.ReadAllBytes(
            Path.Combine(temp.FullName, "request-1.json"))).Question);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task AMissingFolderIs0700AndTheFileIs0600()
    {
        string folder = Path.Combine(temp.FullName, "drop");

        await Channel(folder).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(folder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(folder, "request-1.json")));
    }

    [UnixFact]
    public async Task ALinkAtTheNameMeansPublishedAndNothingIsWrittenThroughIt()
    {
        string target = Path.Combine(temp.FullName, "elsewhere.txt");
        string folder = Path.Combine(temp.FullName, "drop");
        Directory.CreateDirectory(folder);
        File.CreateSymbolicLink(Path.Combine(folder, "request-1.json"), target);

        PublishResult result = await Channel(folder).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.False(File.Exists(target));
        Assert.Equal(["request-1.json"], Files(folder));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("has space")]
    [InlineData("/")]
    [InlineData("line\nbreak")]
    public async Task AnUnusableRequestIdFailsAndWritesNothing(string id)
    {
        string folder = Path.Combine(temp.FullName, "drop");

        PublishResult result = await Channel(folder).PublishAsync(Records.With(id: id), CancellationToken.None);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(ContextDropChannel.BadRequestId, result.Error);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.FullName, "*", SearchOption.AllDirectories));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task AFolderThatCannotBeWrittenIsRetryLaterAndLeavesNoTempFile()
    {
        string folder = Path.Combine(temp.FullName, "locked");
        Directory.CreateDirectory(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            PublishResult result = await Channel(folder).PublishAsync(Records.Decided(), CancellationToken.None);

            Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
            Assert.Equal(ContextDropChannel.FolderNotWritten, result.Error);
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task AFolderThatCannotBeCreatedIsRetryLater()
    {
        string blocker = Path.Combine(temp.FullName, "file");
        File.WriteAllText(blocker, "not a folder");

        PublishResult result = await Channel(Path.Combine(blocker, "drop"))
            .PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(ContextDropChannel.FolderNotWritten, result.Error);
        Assert.Equal(["file"], Files(temp.FullName));
    }

    [Fact]
    public async Task NoTempFileIsLeftAfterAWrite()
    {
        ContextDropChannel channel = Channel(temp.FullName);

        await channel.PublishAsync(Records.With(id: "r1"), CancellationToken.None);
        await channel.PublishAsync(Records.With(id: "r2"), CancellationToken.None);

        Assert.Equal(["r1.json", "r2.json"], Files(temp.FullName));
        Assert.Empty(Directory.EnumerateFiles(temp.FullName, "*.tmp"));
    }

    private static ContextDropChannel Channel(string folder)
    {
        return new ContextDropChannel(new ContextChannelConfig("context", folder));
    }

    private static List<string> Files(string folder)
    {
        return Directory.EnumerateFileSystemEntries(folder)
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
