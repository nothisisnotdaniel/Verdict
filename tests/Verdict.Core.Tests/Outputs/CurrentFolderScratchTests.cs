namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 754: <see cref="CurrentFolderScratch"/> makes and removes its own Guid-named folder in the current
/// folder, and no test file hands a path in the current folder to the shared temp folder delete, which refuses
/// it.</summary>
public sealed class CurrentFolderScratchTests
{
    private const string SharedDelete = "TempFolders.Delete";

    private static readonly string[] CurrentFolderNames =
        ["Directory.GetCurrentDirectory", "Environment.CurrentDirectory"];

    /// <summary>The two files that may name both: the guard's own test and this scan.</summary>
    private static readonly string[] Exempt =
    [
        "tests/Verdict.Core.Tests/TempFoldersTests.cs",
        "tests/Verdict.Core.Tests/Outputs/CurrentFolderScratchTests.cs",
    ];

    // AC-2
    [Fact]
    public void New_MakesAGuidNamedFolderInTheCurrentFolder()
    {
        using CurrentFolderScratch first = new();
        using CurrentFolderScratch second = new();

        Assert.Matches("^verdict-regular-file-[0-9a-f]{32}$", first.Name);
        Assert.Matches("^verdict-regular-file-[0-9a-f]{32}$", second.Name);
        Assert.Equal(Path.Combine(Directory.GetCurrentDirectory(), first.Name), first.FullPath);
        Assert.True(Directory.Exists(first.FullPath));
        Assert.True(Directory.Exists(second.FullPath));
        Assert.NotEqual(first.Name, second.Name);

        first.Dispose();
        second.Dispose();
        Assert.False(Directory.Exists(first.FullPath));
        Assert.False(Directory.Exists(second.FullPath));
    }

    // AC-3
    [Fact]
    public void Dispose_RemovesTheFolderWithItsContent_Twice_AndKeepsTheCurrentFolder()
    {
        string before = Directory.GetCurrentDirectory();
        CurrentFolderScratch scratch = new();
        string file = Path.Combine(scratch.FullPath, "0001-file.md");
        string subfolder = Path.Combine(scratch.FullPath, "sub");
        File.WriteAllText(file, "text");
        Directory.CreateDirectory(subfolder);
        File.WriteAllText(Path.Combine(subfolder, "0002-file.md"), "text");

        Exception? first = Record.Exception(scratch.Dispose);

        Assert.Null(first);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(subfolder));
        Assert.False(Directory.Exists(scratch.FullPath));
        Assert.Null(Record.Exception(scratch.Dispose));
        Assert.False(Directory.Exists(scratch.FullPath));
        Assert.Equal(before, Directory.GetCurrentDirectory());
    }

    // AC-4
    [Fact]
    public void Dispose_RunsWhenTheBodyThrows()
    {
        InvalidOperationException thrown = new("body");
        string? fullPath = null;

        Action body = () =>
        {
            using (CurrentFolderScratch scratch = new())
            {
                fullPath = scratch.FullPath;
                File.WriteAllText(Path.Combine(scratch.FullPath, "0001-file.md"), "text");
                throw thrown;
            }
        };

        InvalidOperationException caught = Assert.Throws<InvalidOperationException>(body);

        Assert.Same(thrown, caught);
        Assert.NotNull(fullPath);
        Assert.False(Directory.Exists(fullPath));
    }

    // AC-6
    [Fact]
    public void NoTestFileHandsACurrentFolderPathToTheSharedDelete()
    {
        string[] found = Directory.GetFiles(RepoFiles.PathOf("tests"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !TempFoldersTests.IsBuildOutput(file))
            .Where(file => NamesSharedDeleteAndCurrentFolder(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(RepoFiles.Root(), file).Replace('\\', '/'))
            .Where(file => !Exempt.Contains(file, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(found);
    }

    // AC-6: the scan detects the case
    [Fact]
    public void NamesSharedDeleteAndCurrentFolder_OnlyWhenBothAreThere()
    {
        string delete = "TempFolders.Delete(folder);";
        string current = "string folder = Path.Combine(Directory.GetCurrentDirectory(), name);";
        string environment = "string folder = Path.Combine(Environment.CurrentDirectory, name);";

        Assert.True(NamesSharedDeleteAndCurrentFolder(current + "\n" + delete));
        Assert.True(NamesSharedDeleteAndCurrentFolder(delete + "\n" + environment));
        Assert.False(NamesSharedDeleteAndCurrentFolder(delete));
        Assert.False(NamesSharedDeleteAndCurrentFolder(current));
        Assert.False(NamesSharedDeleteAndCurrentFolder(environment));
        Assert.False(NamesSharedDeleteAndCurrentFolder(string.Empty));
    }

    // AC-6: the exempt files exist under these exact paths, and the scan sees the guard's own test
    [Fact]
    public void ExemptFilesExist_AndTheGuardTestNamesBoth()
    {
        foreach (string file in Exempt)
        {
            Assert.True(File.Exists(RepoFiles.PathOf(file.Split('/'))), file);
        }

        Assert.True(NamesSharedDeleteAndCurrentFolder(RepoFiles.ReadText(Exempt[0].Split('/'))));
        Assert.DoesNotMatch(
            @"Directory\.GetCurrentDirectory|Environment\.CurrentDirectory",
            RepoFiles.ReadText("tests", "Verdict.Core.Tests", "Outputs", "RegularFileTests.cs"));
    }

    private static bool NamesSharedDeleteAndCurrentFolder(string text)
    {
        return text.Contains(SharedDelete, StringComparison.Ordinal)
            && CurrentFolderNames.Any(name => text.Contains(name, StringComparison.Ordinal));
    }
}
