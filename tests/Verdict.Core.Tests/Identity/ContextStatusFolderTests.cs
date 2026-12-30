using System.Runtime.Versioning;
using Verdict.Core.Intake;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 1105 AC-9: the status folder and its files are owner-only, a file is written under a temporary name and
/// renamed, a link is replaced, and a folder that is not the user's own private one is refused unchanged.</summary>
public sealed class ContextStatusFolderTests : IDisposable
{
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode OwnerFolder = OwnerFile | UnixFileMode.UserExecute;

    private readonly TempFolder temp = new();

    private readonly ContextStatusFolder folder;

    public ContextStatusFolderTests()
    {
        folder = new ContextStatusFolder(temp.Path);
    }

    public void Dispose()
    {
        temp.Dispose();
    }

    // The folder is made by the first write, not by reading; a second write replaces the file.
    [Fact]
    public void Write_CreatesTheFolder_ReadAllGivesTheLatest()
    {
        Assert.Empty(folder.ReadAll()!);
        Assert.False(Directory.Exists(folder.FolderPath));

        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));
        Assert.True(folder.Write(Status("r1", QuestionState.Decided)));
        Assert.True(folder.Write(Status("r2", QuestionState.Draft)));

        Assert.Equal(["r1.json", "r2.json"], Names());
        Assert.Equal(
            [("r1", QuestionState.Decided), ("r2", QuestionState.Draft)],
            folder.ReadAll()!.Select(status => (status.Request, status.State)).Order());
    }

    // A temporary file left by a crash does not block the write, and none remains.
    [Fact]
    public void Write_LeftoverTemporary_Replaced()
    {
        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));
        File.WriteAllText(PathOf("r1.tmp"), "half a file");

        Assert.True(folder.Write(Status("r1", QuestionState.Decided)));

        Assert.Equal(["r1.json"], Names());
        Assert.Equal(QuestionState.Decided, Assert.Single(folder.ReadAll()!).State);
    }

    // A rename that fails (a folder is at the file's name) reports it and leaves no temporary file.
    [Fact]
    public void Write_RenameFails_NoTemporaryLeft()
    {
        Assert.True(folder.Write(Status("r2", QuestionState.Draft)));
        Directory.CreateDirectory(PathOf("r1.json"));

        Assert.False(folder.Write(Status("r1", QuestionState.Draft)));

        Assert.Equal(["r1.json", "r2.json"], Names());
    }

    // Broken files, a file named after another request and other names are left out.
    [Fact]
    public void ReadAll_LeavesOutWhatItCannotTrust()
    {
        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));
        File.Copy(PathOf("r1.json"), PathOf("other.json"));
        File.Copy(PathOf("r1.json"), PathOf("r1.txt"));
        Assert.True(folder.Write(Status("r2", QuestionState.Draft)));
        File.WriteAllText(PathOf("r2.json"), "{");

        Assert.Equal("r1", Assert.Single(folder.ReadAll()!).Request);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Write_FolderAndFileAreOwnerOnly()
    {
        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));
        Assert.Equal(OwnerFolder, File.GetUnixFileMode(folder.FolderPath));
        Assert.Equal(OwnerFile, File.GetUnixFileMode(PathOf("r1.json")));

        File.SetUnixFileMode(PathOf("r1.json"), OwnerFile | UnixFileMode.OtherRead);
        Assert.Empty(folder.ReadAll()!);
        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));
        Assert.Equal(OwnerFile, File.GetUnixFileMode(PathOf("r1.json")));
    }

    // A link at the file's name, and one at the temporary name, are replaced; their target stays as it was.
    [UnixTheory]
    [InlineData("r1.json")]
    [InlineData("r1.tmp")]
    [UnsupportedOSPlatform("windows")]
    public void Write_LinkReplaced_TargetUnchanged(string name)
    {
        Assert.True(folder.Write(Status("r2", QuestionState.Draft)));
        string target = Path.Combine(temp.Path, "target");
        File.WriteAllText(target, "mine");
        File.SetUnixFileMode(target, OwnerFile);
        File.CreateSymbolicLink(PathOf(name), target);

        Assert.True(folder.Write(Status("r1", QuestionState.Draft)));

        Assert.Equal("mine", File.ReadAllText(target));
        Assert.Null(new FileInfo(PathOf("r1.json")).LinkTarget);
        Assert.Equal(["r1.json", "r2.json"], Names());
    }

    [UnixTheory]
    [InlineData(UnixFileMode.GroupRead | UnixFileMode.GroupExecute)]
    [InlineData(UnixFileMode.OtherExecute)]
    [UnsupportedOSPlatform("windows")]
    public void OpenFolder_RefusedAndUnchanged(UnixFileMode extra)
    {
        Directory.CreateDirectory(folder.FolderPath);
        File.SetUnixFileMode(folder.FolderPath, OwnerFolder | extra);

        AssertRefused(folder);

        Assert.Empty(Names());
        Assert.Equal(OwnerFolder | extra, File.GetUnixFileMode(folder.FolderPath));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LinkedFolder_Refused()
    {
        string target = Path.Combine(temp.Path, "elsewhere");
        Directory.CreateDirectory(target, OwnerFolder);
        Directory.CreateSymbolicLink(folder.FolderPath, target);

        AssertRefused(folder);

        Assert.Empty(Directory.GetFileSystemEntries(target));
        Assert.NotNull(new DirectoryInfo(folder.FolderPath).LinkTarget);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AnotherUsersFolder_Refused()
    {
        Directory.CreateDirectory(folder.FolderPath, OwnerFolder);
        uint other = NativeFile.EffectiveUser()!.Value + 1;

        AssertRefused(new ContextStatusFolder(temp.Path, other, NativePlatform.Current));

        Assert.Empty(Names());
    }

    [Fact]
    public void FileInsteadOfFolder_Refused()
    {
        File.WriteAllText(folder.FolderPath, "a file");

        AssertRefused(folder);

        Assert.Equal("a file", File.ReadAllText(folder.FolderPath));
    }

    private static void AssertRefused(ContextStatusFolder refused)
    {
        Assert.Null(refused.ReadAll());
        Assert.False(refused.Write(Status("r1", QuestionState.Draft)));
    }

    private static QuestionStatus Status(string request, QuestionState state)
    {
        return new QuestionStatus(
            new ContextSource("Projects/Queue.md", "q-12"), request, 1, state, null, null, null, Requests.Start);
    }

    private string PathOf(string name)
    {
        return Path.Combine(folder.FolderPath, name);
    }

    private string[] Names()
    {
        return Directory.GetFileSystemEntries(folder.FolderPath)
            .Select(entry => Path.GetFileName(entry))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
