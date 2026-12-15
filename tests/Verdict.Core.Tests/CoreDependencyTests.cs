using System.Reflection;
using System.Xml.Linq;

namespace Verdict.Core.Tests;

/// <summary>AC-2: Context references Verdict.Core, so it may use framework assemblies only.</summary>
public sealed class CoreDependencyTests
{
    [Fact]
    public void CoreReferencesOnlyFrameworkAssemblies()
    {
        AssemblyName[] references = typeof(DecisionRequest).Assembly.GetReferencedAssemblies();

        Assert.NotEmpty(references);
        foreach (AssemblyName reference in references)
        {
            string name = reference.Name ?? "";
            bool framework = name == "System"
                || name.StartsWith("System.", StringComparison.Ordinal)
                || name == "netstandard"
                || name == "mscorlib";
            Assert.True(framework, $"Verdict.Core references {name}");
        }
    }

    [Fact]
    public void CoreProjectHasNoPackageOrFrameworkReference()
    {
        XDocument project = XDocument.Load(Path.Combine(RepoRoot(), "src", "Verdict.Core", "Verdict.Core.csproj"));

        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("FrameworkReference"));
        Assert.Empty(project.Descendants("ProjectReference"));
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return folder.FullName;
    }
}
