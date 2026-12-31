using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Verdict.Core.Tests;

namespace Verdict.DecisionUi.Tests;

/// <summary>Job 1104 (AC-8, AC-9, AC-13, AC-14): what the library's project, assembly, sources and docs may hold.</summary>
public sealed partial class LibrarySourceTests
{
    private const string Feed = "https://nuget.pkg.github.com/nothisisnotdaniel/index.json";

    // AC-9
    [Fact]
    public void TheProjectReferencesOnlyTheComponentsPackage()
    {
        XDocument project = XDocument.Load(
            RepoFiles.PathOf("src", "Verdict.DecisionUi", "Verdict.DecisionUi.csproj"));

        XElement package = Assert.Single(project.Descendants("PackageReference"));
        Assert.Equal("Microsoft.AspNetCore.Components.Web", (string?)package.Attribute("Include"));
        Assert.Equal("9.0.1", (string?)package.Attribute("Version"));
        // Job 1155: Core, where SafeText is.
        XElement core = Assert.Single(project.Descendants("ProjectReference"));
        Assert.Equal(@"..\Verdict.Core\Verdict.Core.csproj", (string?)core.Attribute("Include"));
        foreach (string other in new[] { "FrameworkReference", "Reference" })
        {
            Assert.Empty(project.Descendants(other));
        }
    }

    // AC-9
    [Fact]
    public void TheAssemblyReferencesOnlyTheFrameworkAndComponents()
    {
        AssemblyName[] references = typeof(DecisionScreen).Assembly.GetReferencedAssemblies();

        Assert.NotEmpty(references);
        Assert.All(references, reference => Assert.Matches(
            @"^(System(\..+)?|netstandard|Microsoft\.AspNetCore\.Components(\..+)?|Microsoft\.JSInterop|"
                + @"Verdict\.Core)$",
            reference.Name));
    }

    // AC-8
    [Fact]
    public void NoSourceHasRawMarkupInlineStylesImagesLinksOrUrls()
    {
        string separator = Path.DirectorySeparatorChar.ToString();
        string[] files = Directory.GetFiles(
                RepoFiles.PathOf("src", "Verdict.DecisionUi"), "*.*", SearchOption.AllDirectories)
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .Where(file => Path.GetExtension(file) is ".razor" or ".cs" or ".css" or ".js")
            .ToArray();

        Assert.True(files.Length >= 10, $"only {files.Length} sources");
        Assert.All(files, file =>
        {
            string text = File.ReadAllText(file);
            foreach (string forbidden in new[] { "MarkupString", "style=", "<img", "<link" })
            {
                Assert.False(
                    text.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                    Path.GetFileName(file) + ": " + forbidden);
            }

            Assert.False(UrlWithHost().IsMatch(text), Path.GetFileName(file) + ": a URL with a host");
        });
    }

    // AC-13
    [Fact]
    public void TheRepoConfigNamesNugetOrgOnlyAndHoldsNoCredential()
    {
        XDocument config = XDocument.Load(RepoFiles.PathOf("nuget.config"));

        XElement source = Assert.Single(config.Descendants("packageSources").Elements("add"));
        Assert.Equal("https://api.nuget.org/v3/index.json", (string?)source.Attribute("value"));
        Assert.Empty(config.Descendants("packageSourceCredentials"));
        Assert.Empty(config.Descendants("apikeys"));
    }

    // AC-13
    [Fact]
    public void TheDocsNameTheFeedAndTheTokenSetupAndAreIndexed()
    {
        string docs = RepoFiles.ReadText("docs", "decision-ui.md");
        foreach (string part in new[]
        {
            Feed, "read:packages", "NuGetPackageSourceCredentials_github",
            "_content/Verdict.DecisionUi/decision.css",
        })
        {
            Assert.Contains(part, docs, StringComparison.Ordinal);
        }

        string claude = RepoFiles.ReadText("CLAUDE.md");
        Assert.Contains(
            "(docs/decision-ui.md)",
            claude[claude.IndexOf("\n## Docs", StringComparison.Ordinal)..],
            StringComparison.Ordinal);
    }

    // AC-14
    [Fact]
    public void TheDocsSayWhereTheHostsButtonsGoAndNameTheOneRuleOfTheStylesheet()
    {
        string docs = RepoFiles.ReadText("docs", "decision-ui.md").ReplaceLineEndings("\n");
        foreach (string part in new[]
        {
            "in the decide button's row, directly after it, with and without the reason field",
            "The one difference between the two stylesheets",
            "`.decision-screen .verdict-controls { grid-auto-flow: column; }`",
        })
        {
            Assert.Contains(part, docs, StringComparison.Ordinal);
        }
    }

    // The docs list every parameter, so a new one is not forgotten there.
    [Fact]
    public void TheDocsNameEveryParameterOfBothComponents()
    {
        string docs = RepoFiles.ReadText("docs", "decision-ui.md");
        foreach (Type type in new[] { typeof(DecisionScreen), typeof(DecideBox) })
        {
            foreach (PropertyInfo property in type.GetProperties()
                .Where(property => property.IsDefined(
                    typeof(Microsoft.AspNetCore.Components.ParameterAttribute), inherit: false)))
            {
                Assert.True(
                    docs.Contains("`" + property.Name + "`", StringComparison.Ordinal),
                    $"docs/decision-ui.md lacks {type.Name}.{property.Name}");
            }
        }
    }

    [GeneratedRegex(@"(https?:)?//[a-z0-9-]+\.[a-z]", RegexOptions.IgnoreCase)]
    private static partial Regex UrlWithHost();
}
