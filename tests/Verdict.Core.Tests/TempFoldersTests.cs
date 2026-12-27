using System.Text.RegularExpressions;
using Verdict.Tests.Shared;
using Xunit.Sdk;

namespace Verdict.Core.Tests;

/// <summary>AC-1 to AC-7: the shared temp folder delete retries a locked folder within a named limit, fails with the
/// folder path at the limit, lets other errors through, and is the only way the relay tests remove their
/// folders.</summary>
public sealed class TempFoldersTests : IDisposable
{
    private readonly string folder;

    public TempFoldersTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "verdict-temp-folders-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "relay"));
        File.WriteAllText(Path.Combine(folder, "relay", "relay.db"), "test");
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void IOExceptionIsRetriedUntilTheFolderIsGone()
    {
        FakeDelete delete = new(2, () => new IOException("locked"));

        TempFolders.Delete(folder, delete.Run, TempFolders.BackgroundWorkLimit);

        Assert.Equal(3, delete.Calls);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void UnauthorizedAccessExceptionIsRetriedUntilTheFolderIsGone()
    {
        FakeDelete delete = new(2, () => new UnauthorizedAccessException("locked"));

        TempFolders.Delete(folder, delete.Run, TempFolders.BackgroundWorkLimit);

        Assert.Equal(3, delete.Calls);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void FolderStillLockedAtTheLimitFailsTheTestWithItsPath()
    {
        FakeDelete delete = new(int.MaxValue, () => new IOException("locked"));

        FailException failure = Assert.Throws<FailException>(
            () => TempFolders.Delete(folder, delete.Run, TimeSpan.FromMilliseconds(200)));

        Assert.Contains(folder, failure.Message, StringComparison.Ordinal);
        Assert.Contains("still locked", failure.Message, StringComparison.Ordinal);
        Assert.True(delete.Calls > 1);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void OtherExceptionsPropagateWithoutRetry()
    {
        FakeDelete delete = new(int.MaxValue, () => new InvalidOperationException("other"));

        Assert.Throws<InvalidOperationException>(
            () => TempFolders.Delete(folder, delete.Run, TempFolders.BackgroundWorkLimit));

        Assert.Equal(1, delete.Calls);
    }

    [Fact]
    public void MissingFolderIsANoOp()
    {
        string missing = Path.Combine(folder, "missing");
        FakeDelete delete = new(0, () => new IOException("never"));

        TempFolders.Delete(missing, delete.Run, TempFolders.BackgroundWorkLimit);

        Assert.Equal(0, delete.Calls);
    }

    [Fact]
    public void PathOutsideTheTempRootIsRefusedBeforeAnyDelete()
    {
        // The delete only counts and never removes anything, so a broken guard fails this test (at the 200 ms
        // limit) without deleting a real folder.
        int calls = 0;
        string[] refused =
        [
            RepoFiles.PathOf("tests", Guid.NewGuid().ToString("N")),
            Path.GetTempPath(),
            Path.Combine(folder, "..", "..", "..", "..", "..", "..", "..", "..", "..", "..", "..", "..", "x"),
        ];

        foreach (string path in refused)
        {
            Assert.Throws<ArgumentException>(
                () => TempFolders.Delete(path, _ => calls++, TimeSpan.FromMilliseconds(200)));
        }

        Assert.Equal(0, calls);
    }

    // Job 754 AC-5
    [Fact]
    public void ExistingFolderInTheCurrentFolderIsRefusedAndLeft()
    {
        // The delete only counts, so a weakened guard fails here (at the 200 ms limit) without deleting anything.
        int calls = 0;
        string inCurrent = Path.Combine(Directory.GetCurrentDirectory(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inCurrent);
        try
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(
                () => TempFolders.Delete(inCurrent, _ => calls++, TimeSpan.FromMilliseconds(200)));

            Assert.Equal("path", refused.ParamName);
            Assert.Equal(0, calls);
            Assert.True(Directory.Exists(inCurrent));
        }
        finally
        {
            Directory.Delete(inCurrent);
        }

        Assert.False(Directory.Exists(inCurrent));
    }

    [Fact]
    public void BothTestProjectsLinkTheOneSharedCopy()
    {
        string link = """<Compile Include="..\Shared\TempFolders.cs" Link="TempFolders.cs" />""";
        Assert.Contains(link, RepoFiles.ReadText("tests", "Verdict.Core.Tests", "Verdict.Core.Tests.csproj"),
            StringComparison.Ordinal);
        Assert.Contains(link, RepoFiles.ReadText("tests", "Verdict.Relay.Tests", "Verdict.Relay.Tests.csproj"),
            StringComparison.Ordinal);
        Assert.Contains(link, RepoFiles.ReadText("tests", "Verdict.Desktop.Tests", "Verdict.Desktop.Tests.csproj"),
            StringComparison.Ordinal);

        string[] copies = Directory.GetFiles(RepoFiles.PathOf("tests"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(file))
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass TempFolders\b"))
            .Select(file => Path.GetRelativePath(RepoFiles.Root(), file).Replace('\\', '/'))
            .ToArray();
        Assert.Equal(["tests/Shared/TempFolders.cs"], copies);
    }

    [Theory]
    [InlineData("tests/Verdict.Core.Tests/Relay/RelayClientTests.cs")]
    [InlineData("tests/Verdict.Relay.Tests/TempFolder.cs")]
    [InlineData("tests/Verdict.Desktop.Tests/Harness.cs")]
    public void RelayFolderRemovalGoesThroughTheSharedDelete(string file)
    {
        string text = RepoFiles.ReadText(file.Split('/'));

        Assert.DoesNotContain("Directory.Delete(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("catch (IOException", text, StringComparison.Ordinal);
        Assert.Contains("TempFolders.Delete(", text, StringComparison.Ordinal);
    }

    internal static bool IsBuildOutput(string file)
    {
        string[] parts = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("bin", StringComparer.Ordinal) || parts.Contains("obj", StringComparer.Ordinal);
    }

    /// <summary>A delete that throws the scripted exception for its first calls, then deletes for real.</summary>
    private sealed class FakeDelete
    {
        private readonly int failures;
        private readonly Func<Exception> error;

        public FakeDelete(int failures, Func<Exception> error)
        {
            this.failures = failures;
            this.error = error;
        }

        public int Calls { get; private set; }

        public void Run(string path)
        {
            Calls++;
            if (Calls <= failures)
            {
                throw error();
            }

            Directory.Delete(path, recursive: true);
        }
    }
}
