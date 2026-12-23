using System.Xml.Linq;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-11: Verdict.Outputs uses no packages and references only Verdict.Core and (job 848) Verdict.Native,
/// which holds its native file calls.</summary>
public sealed class OutputsProjectTests
{
    [Fact]
    public void OutputsProjectHasNoPackageAndReferencesCoreAndNative()
    {
        XDocument project = XDocument.Load(RepoFiles.PathOf("src", "Verdict.Outputs", "Verdict.Outputs.csproj"));

        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("FrameworkReference"));
        Assert.Equal(
            new[] { "..\\Verdict.Core\\Verdict.Core.csproj", "..\\Verdict.Native\\Verdict.Native.csproj" },
            project.Descendants("ProjectReference").Select(reference => reference.Attribute("Include")?.Value));
    }

    [Fact]
    public void OutputsProjectIsInTheSolution()
    {
        string solution = RepoFiles.ReadText("Verdict.slnx");

        Assert.Contains("src/Verdict.Outputs/Verdict.Outputs.csproj", solution, StringComparison.Ordinal);
    }
}
