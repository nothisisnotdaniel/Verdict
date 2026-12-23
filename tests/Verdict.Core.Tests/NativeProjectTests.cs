using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Verdict.Core.Tests;

/// <summary>Job 848: the native file calls (open flags, <c>struct stat</c> layouts, the <c>fstat</c> call and its
/// fallbacks, the libc resolver and the kernel32 imports) have one copy, in Verdict.Native, which Verdict.Identity
/// and Verdict.Outputs reference. An architecture test, like <see cref="CoreDependencyTests"/>.</summary>
public sealed partial class NativeProjectTests
{
    private const string NativeFolder = "src/Verdict.Native/";

    [Fact]
    public void NativeProjectHasNoReference()
    {
        XDocument project = Project("Verdict.Native");

        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("FrameworkReference"));
        Assert.Empty(project.Descendants("ProjectReference"));
    }

    [Theory]
    [InlineData("Verdict.Identity")]
    [InlineData("Verdict.Outputs")]
    public void IdentityAndOutputsReferenceNative(string name)
    {
        IEnumerable<string?> references = Project(name).Descendants("ProjectReference")
            .Select(reference => reference.Attribute("Include")?.Value);

        Assert.Contains("..\\Verdict.Native\\Verdict.Native.csproj", references);
    }

    [Fact]
    public void NativeProjectIsInTheSolution()
    {
        string solution = RepoFiles.ReadText("Verdict.slnx");

        Assert.Contains("src/Verdict.Native/Verdict.Native.csproj", solution, StringComparison.Ordinal);
    }

    // AC-1, AC-4: code lines only; a line whose first non-blank text is // or * is a comment.
    [Fact]
    public void NativeCallsAndLayoutsAreOnlyInVerdictNative()
    {
        List<string> hits = [];
        foreach (string file in SourceFiles())
        {
            string[] lines = RepoFiles.ReadText(file.Split('/')).Split('\n');
            for (int line = 0; line < lines.Length; line++)
            {
                string trimmed = lines[line].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('*'))
                {
                    continue;
                }

                if (NativeCall().IsMatch(lines[line]))
                {
                    hits.Add($"{file}:{line + 1}");
                }
            }
        }

        Assert.Contains(hits, hit => hit.StartsWith(NativeFolder + "LibC.cs:", StringComparison.Ordinal));
        Assert.Contains(hits, hit => hit.StartsWith(NativeFolder + "UnixFile.cs:", StringComparison.Ordinal));
        Assert.Contains(hits, hit => hit.StartsWith(NativeFolder + "WindowsFile.cs:", StringComparison.Ordinal));
        Assert.All(hits, hit => Assert.StartsWith(NativeFolder, hit, StringComparison.Ordinal));
    }

    // AC-4
    [Fact]
    public void OnlyNativeAllowsUnsafeBlocks()
    {
        string[] projects = Directory.GetFiles(RepoFiles.PathOf("src"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("<AllowUnsafeBlocks>", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OfType<string>()
            .ToArray();

        Assert.Equal(new[] { "Verdict.Native.csproj" }, projects);
    }

    // AC-8: the re-read of the mode is a named local, never part of an if condition.
    [Fact]
    public void RetryReadsNoStatInsideAnIfCondition()
    {
        string[] native = SourceFiles().Where(file => file.StartsWith(NativeFolder, StringComparison.Ordinal))
            .ToArray();
        string retry = RepoFiles.ReadText("src", "Verdict.Native", "UnixFile.cs");

        Assert.Contains("int modeAgain = StatMode(", retry, StringComparison.Ordinal);
        foreach (string file in native)
        {
            foreach (string line in RepoFiles.ReadText(file.Split('/')).Split('\n'))
            {
                bool condition = line.Contains("if (", StringComparison.Ordinal);
                bool statRead = line.Contains("StatMode(", StringComparison.Ordinal)
                    || line.Contains("FileStat(", StringComparison.Ordinal);
                Assert.False(condition && statRead, $"{file}: {line.Trim()}");
            }
        }
    }

    // AC-11
    [Fact]
    public void NativeDocIsIndexedAndLinked()
    {
        string claude = RepoFiles.ReadText("CLAUDE.md");
        string docs = claude[claude.IndexOf("\n## Docs", StringComparison.Ordinal)..];

        Assert.True(File.Exists(RepoFiles.PathOf("docs", "native.md")));
        Assert.Contains("(docs/native.md)", docs, StringComparison.Ordinal);
        Assert.Contains("(native.md)", RepoFiles.ReadText("docs", "identity.md"), StringComparison.Ordinal);
        Assert.Contains("(native.md)", RepoFiles.ReadText("docs", "outputs.md"), StringComparison.Ordinal);
    }

    /// <summary>Every C# file under <c>src/</c> outside <c>bin/</c> and <c>obj/</c>, as a repo path with
    /// <c>/</c>.</summary>
    private static IEnumerable<string> SourceFiles()
    {
        string root = RepoFiles.Root();
        return Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal)
                && !path.Contains("/obj/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
    }

    private static XDocument Project(string name)
    {
        return XDocument.Load(RepoFiles.PathOf("src", name, name + ".csproj"));
    }

    [GeneratedRegex(
        @"__fxstat|fstat|LibraryImport|DllImport|SetDllImportResolver|kernel32|0x1000000|0x80000\b|0x20000\b|0xF000"
        + @"|\(24, 28, 48|\(16, 24, 48|\(4, 16, 96|ModeAt")]
    private static partial Regex NativeCall();
}
