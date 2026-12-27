using System.Xml;
using System.Xml.Linq;

namespace Verdict.Core.Tests;

/// <summary>
/// Job 699: every publish profile under deploy/ must load as XML. MSBuild rejects a malformed profile (MSB4024, for
/// example a comment that contains two dashes in a row), and only the release run publishes with it.
/// </summary>
public sealed class PublishProfileTests
{
    [Fact]
    public void EveryPublishProfileUnderDeployLoadsAsXml()
    {
        string deploy = RepoFiles.PathOf("deploy");
        string[] profiles = Directory.GetFiles(deploy, "*.pubxml", SearchOption.AllDirectories);

        Assert.NotEmpty(profiles);
        foreach (string profile in profiles)
        {
            string name = Path.GetRelativePath(RepoFiles.Root(), profile);
            XDocument document;
            try
            {
                document = Load(File.ReadAllText(profile));
            }
            catch (XmlException exception)
            {
                Assert.Fail($"{name} does not load as XML: {exception.Message}");
                throw;
            }

            foreach (XComment comment in document.DescendantNodes().OfType<XComment>())
            {
                Assert.False(comment.Value.Contains("--", StringComparison.Ordinal), $"{name} has '--' in a comment");
            }
        }
    }

    [Fact]
    public void RelayProfileKeepsItsPropertiesAndPointsToDocs()
    {
        XDocument document = Load(RepoFiles.ReadText("deploy", "relay", "SingleFile.pubxml"));

        XComment comment = Assert.Single(document.Nodes().OfType<XComment>());
        Assert.Contains("docs/relay.md", comment.Value, StringComparison.Ordinal);

        XElement group = Assert.Single(document.Root!.Elements("PropertyGroup"));
        Dictionary<string, string> expected = new()
        {
            ["Configuration"] = "Release",
            ["SelfContained"] = "true",
            ["PublishSingleFile"] = "true",
            ["IncludeNativeLibrariesForSelfExtract"] = "true",
            ["EnableCompressionInSingleFile"] = "true",
            ["DebugType"] = "none",
            ["PublishDir"] = "$(MSBuildThisFileDirectory)../../artifacts/relay/$(RuntimeIdentifier)/",
        };
        Assert.Equal(expected.Count, group.Elements().Count());
        foreach (KeyValuePair<string, string> property in expected)
        {
            Assert.Equal(property.Value, group.Element(property.Key)?.Value);
        }
    }

    [Fact]
    public void ACommentWithTwoDashesIsRejected()
    {
        const string Bad = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<!-- dotnet publish src/Verdict.Relay --no-restore -->\n<Project />\n";

        Assert.Throws<XmlException>(() => Load(Bad));
    }

    private static XDocument Load(string text)
    {
        using StringReader reader = new(text);
        return XDocument.Load(reader);
    }
}
