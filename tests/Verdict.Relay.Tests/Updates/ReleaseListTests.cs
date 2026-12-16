using System.Text;
using Verdict.Relay.Updates;

namespace Verdict.Relay.Tests.Updates;

/// <summary>Job 717 AC-4, AC-5: picking the release, comparing versions and reading SHA256SUMS.</summary>
public sealed class ReleaseListTests
{
    private static readonly IReadOnlyList<Release> List = ReleaseList.Parse(UpdateRig.ReleaseJson(
        new FakeRelease("v1.10.0", false, []),
        new FakeRelease("v1.9.0", false, []),
        new FakeRelease("v2.0.0", false, [], draft: true),
        new FakeRelease("v1.11.0-develop.2", true, []),
        new FakeRelease("v1.11.0-develop.10", true, []),
        new FakeRelease("v1.12.0-develop.1", false, []),
        new FakeRelease("v1.13.0", true, []),
        new FakeRelease("v3.0.0-rc.1", true, []),
        new FakeRelease("3.0.0", false, []),
        new FakeRelease("v3.0.0 ", false, []),
        new FakeRelease("v01.0.0", false, [])));

    [Theory]
    [InlineData("1.9.0", null, "v1.10.0")]
    [InlineData("1.10.0+abc", null, null)]
    [InlineData("1.11.0-develop.3", null, "v1.11.0-develop.10")]
    [InlineData("1.11.0-develop.10+abc", null, null)]
    [InlineData("1.11.0-develop.10", "release", "v1.10.0")]
    [InlineData("1.10.0", "develop", "v1.11.0-develop.10")]
    [InlineData("1.12.0", "develop", "v1.11.0-develop.10")]
    [InlineData("1.11.0", null, null)]
    public void PickTakesTheHighestOfTheChannel(string running, string? setting, string? expected)
    {
        UpdateChannel build = RelayVersion.ChannelOf(running);
        UpdateChannel channel = setting is null ? build
            : setting == "develop" ? UpdateChannel.Develop : UpdateChannel.Release;

        Release? release = ReleaseList.Pick(List, channel, RelayVersion.Parse(running)!, build);

        Assert.Equal(expected, release?.Tag);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0+abc", 0)]
    [InlineData("1.2.0-develop.2", "1.2.0-develop.10", -1)]
    [InlineData("1.2.0-develop.10", "1.2.0", -1)]
    [InlineData("1.2.0-alpha", "1.2.0-alpha.1", -1)]
    [InlineData("1.2.0-1", "1.2.0-alpha", -1)]
    [InlineData("1.10.0", "1.9.0", 1)]
    public void VersionsCompareBySemVer(string left, string right, int order)
    {
        Assert.Equal(order, Math.Sign(RelayVersion.Parse(left)!.CompareTo(RelayVersion.Parse(right))));
    }

    [Theory]
    [InlineData("1.3.0-develop.5", "develop")]
    [InlineData("1.3.0-develop.5+abc", "develop")]
    [InlineData("1.3.0+abc-def", "release")]
    [InlineData("1.3.0", "release")]
    [InlineData("", "release")]
    public void BuildChannelComesFromThePrereleaseLabel(string version, string channel)
    {
        Assert.Equal(channel, RelayVersion.Name(RelayVersion.ChannelOf(version)));
    }

    [Fact]
    public void SumsLineIsFoundByExactName()
    {
        string hash = new('a', 64);
        string other = new('b', 64);
        byte[] sums = Encoding.UTF8.GetBytes(
            other + "  verdict-relay-1.3.0-linux-x64.tar.gz.sig\r\n"
            + hash.ToUpperInvariant() + "  verdict-relay-1.3.0-linux-x64.tar.gz\r\n"
            + other + " *verdict-relay-1.3.0-linux-x64.tar.gz\n");

        Assert.Equal(hash, RelayUpdateService.HashFor(sums, "verdict-relay-1.3.0-linux-x64.tar.gz"));
    }

    [Fact]
    public void ListThatIsNotAnArrayOfObjectsIsRefused()
    {
        UpdateException error = Assert.Throws<UpdateException>(
            () => ReleaseList.Parse(Encoding.UTF8.GetBytes("[1, 2]")));

        Assert.Equal(UpdateException.UnreadableList, error.Message);
    }
}
