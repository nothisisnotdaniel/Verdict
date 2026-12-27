using System.Text.RegularExpressions;
using Verdict.Tests.Shared;
using Xunit.Sdk;

namespace Verdict.Core.Tests;

/// <summary>AC-1 to AC-7 and AC-9: the bounded-wait helper lives in one shared file linked into the core and the
/// desktop test projects, keeps its 10 s limit, returns once its state is there, and at the limit fails the test
/// with a message that names what it waited for. The two search texts are built from parts, because this file is
/// in the scan itself.</summary>
public sealed class WaitsTests
{
    private static readonly TimeSpan ShortLimit = TimeSpan.FromMilliseconds(200);

    [Fact]
    public void OneSharedFileDeclaresTheHelper()
    {
        string declaration = "class " + "Waits";
        Regex pattern = new(@"\b" + declaration + @"\b");

        string[] copies = TestSources()
            .Where(file => pattern.IsMatch(File.ReadAllText(file)))
            .Select(RelativePath)
            .ToArray();

        Assert.Equal(["tests/Shared/Waits.cs"], copies);
        Assert.DoesNotContain(declaration, RepoFiles.ReadText("tests", "Verdict.Core.Tests", "Relay", "Fakes.cs"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void CoreAndDesktopTestProjectsLinkTheSharedFile()
    {
        string link = """<Compile Include="..\Shared\Waits.cs" Link="Waits.cs" />""";

        Assert.Contains(link, RepoFiles.ReadText("tests", "Verdict.Core.Tests", "Verdict.Core.Tests.csproj"),
            StringComparison.Ordinal);
        Assert.Contains(link, RepoFiles.ReadText("tests", "Verdict.Desktop.Tests", "Verdict.Desktop.Tests.csproj"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void NoTestFileNamesTheHelperThroughTheRelayNamespace()
    {
        string qualified = "Relay." + "Waits";

        string[] users = TestSources()
            .Where(file => File.ReadAllText(file).Contains(qualified, StringComparison.Ordinal))
            .Select(RelativePath)
            .ToArray();

        Assert.Empty(users);
    }

    [Fact]
    public void BackgroundWorkLimitIsTenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), Waits.BackgroundWorkLimit);
    }

    [Fact]
    public void UntilReturnsOnceItsConditionIsTrue()
    {
        int calls = 0;

        Waits.Until(() => ++calls >= 3, "the third call");

        Assert.Equal(3, calls);
    }

    [Fact]
    public void UntilFailsTheTestAtTheLimitAndNamesWhatItWaitedFor()
    {
        FailException failure = Assert.Throws<FailException>(
            () => Waits.Until(() => false, "a state that never comes", ShortLimit));

        Assert.Equal($"Timed out after {ShortLimit.TotalSeconds} s waiting for a state that never comes.",
            failure.Message);
    }

    [Fact]
    public async Task WithinReturnsTheResultOfItsWork()
    {
        int result = await Waits.Within(() => Task.FromResult(42), "the fixed value");

        Assert.Equal(42, result);
    }

    [Fact]
    public async Task WithinFailsTheTestAtTheLimitAndNamesWhatItWaitedFor()
    {
        TaskCompletionSource<int> never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        FailException failure = await Assert.ThrowsAsync<FailException>(
            () => Waits.Within(() => never.Task, "work that never completes", ShortLimit));

        Assert.Equal($"Timed out after {ShortLimit.TotalSeconds} s waiting for work that never completes.",
            failure.Message);
    }

    [Fact]
    public async Task WithinLetsAnExceptionOfTheWorkThrough()
    {
        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Waits.Within<int>(() => throw new InvalidOperationException("from the work"), "work that throws"));

        Assert.Equal("from the work", thrown.Message);
    }

    [Fact]
    public void RelayDocsNameTheSharedFileUnderTests()
    {
        string docs = RepoFiles.ReadText("docs", "relay.md");
        int start = docs.IndexOf("\n## Tests\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/relay.md has no Tests section.");
        int next = docs.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        string section = next < 0 ? docs[start..] : docs[start..next];

        Assert.Contains("tests/Shared/Waits.cs", section, StringComparison.Ordinal);
    }

    private static string[] TestSources()
    {
        return Directory.GetFiles(RepoFiles.PathOf("tests"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(file))
            .ToArray();
    }

    private static string RelativePath(string file)
    {
        return Path.GetRelativePath(RepoFiles.Root(), file).Replace('\\', '/');
    }

    private static bool IsBuildOutput(string file)
    {
        string[] parts = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("bin", StringComparer.Ordinal) || parts.Contains("obj", StringComparer.Ordinal);
    }
}
