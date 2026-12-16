using Verdict.Core.Tests;

namespace Verdict.Desktop.Tests;

/// <summary>Job 716 (AC-9): the real update source's feed per channel and OS, its fixed repository without a
/// token, and that only it and Program.cs name the update library.</summary>
public sealed class UpdateSourceTests
{
    private static readonly string[] AllowedToNameTheLibrary =
    [
        "src/Verdict.Desktop/Program.cs",
        "src/Verdict.Desktop/VelopackUpdateSource.cs",
    ];

    [Theory]
    [InlineData("release", "release", true, "win", false, false)]
    [InlineData("release", "release", false, "osx", false, false)]
    [InlineData("develop", "develop", true, "develop-win", true, false)]
    [InlineData("develop", "develop", false, "develop-osx", true, false)]
    [InlineData("release", "develop", true, "win", false, true)]
    [InlineData("release", "develop", false, "osx", false, true)]
    [InlineData("develop", "release", true, "develop-win", true, true)]
    [InlineData("develop", "release", false, "develop-osx", true, true)]
    public void FeedOf_ChannelOsPrereleasesAndDowngrade(
        string channel, string build, bool windows, string explicitChannel, bool prereleases, bool downgrade)
    {
        UpdateFeed feed = VelopackUpdateSource.FeedOf(Channel(channel), Channel(build), windows);

        Assert.Equal(explicitChannel, feed.ExplicitChannel);
        Assert.Equal(prereleases, feed.Prereleases);
        Assert.Equal(downgrade, feed.AllowDowngrade);
    }

    [Fact]
    public void Source_UsesTheFixedRepositoryWithoutAToken()
    {
        string text = RepoFiles.ReadText("src", "Verdict.Desktop", "VelopackUpdateSource.cs");

        Assert.Equal("https://github.com/nothisisnotdaniel/Verdict", VelopackUpdateSource.Repository);
        Assert.Contains("new GithubSource(Repository, null, feed.Prereleases)", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "new GithubSource\\("));
        Assert.DoesNotContain("Token", text);
    }

    [Fact]
    public void Program_GivesTheSourceFactoryTheChannel()
    {
        string text = RepoFiles.ReadText("src", "Verdict.Desktop", "Program.cs");

        Assert.Contains(
            "UpdateSources = channel => new VelopackUpdateSource(\n"
            + "                    channel, UpdateChannels.OfBuild(UpdateChannels.CurrentVersion)),",
            text);
    }

    /// <summary>Scans every .cs and .razor file under src/ (bin and obj left out; tests/ is not scanned).</summary>
    [Fact]
    public void OnlyTheSourceAndProgram_NameTheLibrary()
    {
        string root = RepoFiles.Root();
        string src = Path.Combine(root, "src");
        List<string> naming = [];
        List<string> scanned = [];
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string[] parts = relative.Split('/');
            if (parts.Contains("bin") || parts.Contains("obj"))
            {
                continue;
            }

            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".cs" or ".razor"))
            {
                continue;
            }

            scanned.Add(relative);
            if (File.ReadAllText(file).Contains("velopack", StringComparison.OrdinalIgnoreCase))
            {
                naming.Add(relative);
            }
        }

        Assert.Contains("src/Verdict.Desktop/SettingsPage.razor", scanned);
        Assert.Equal(AllowedToNameTheLibrary, naming.Order(StringComparer.Ordinal));
    }

    private static UpdateChannel Channel(string setting)
    {
        return UpdateChannels.FromSetting(setting)!.Value;
    }
}
