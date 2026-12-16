using System.Xml.Linq;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-11: Verdict.Outputs uses no packages and references only Verdict.Core.</summary>
public sealed class OutputsProjectTests
{
    [Fact]
    public void OutputsProjectHasNoPackageAndReferencesOnlyCore()
    {
        XDocument project = XDocument.Load(RepoFiles.PathOf("src", "Verdict.Outputs", "Verdict.Outputs.csproj"));

        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("FrameworkReference"));
        XElement reference = Assert.Single(project.Descendants("ProjectReference"));
        Assert.Equal("..\\Verdict.Core\\Verdict.Core.csproj", reference.Attribute("Include")?.Value);
    }

    [Fact]
    public void OutputsProjectIsInTheSolution()
    {
        string solution = RepoFiles.ReadText("Verdict.slnx");

        Assert.Contains("src/Verdict.Outputs/Verdict.Outputs.csproj", solution, StringComparison.Ordinal);
    }
}
