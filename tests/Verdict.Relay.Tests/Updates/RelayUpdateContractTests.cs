namespace Verdict.Relay.Tests.Updates;

/// <summary>Job 717 AC-11: the relay self-update reads the archive names and SHA256SUMS that release.yml makes;
/// renaming them there breaks every relay's update, so this test fails first.</summary>
public sealed class RelayUpdateContractTests
{
    [Theory]
    [InlineData("osx-arm64")]
    [InlineData("win-x64")]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    public void ReleaseWorkflowNamesTheRelayArchive(string runtime)
    {
        string workflow = ReleaseWorkflow();

        Assert.Contains("verdict-relay-$RELEASE_VERSION-" + runtime, workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseWorkflowWritesSha256Sums()
    {
        Assert.Contains("> SHA256SUMS", ReleaseWorkflow(), StringComparison.Ordinal);
    }

    private static string ReleaseWorkflow()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine(folder.FullName, ".github", "workflows", "release.yml"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
