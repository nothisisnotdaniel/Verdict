namespace Verdict.Core.Tests;

/// <summary>Finds files of this repository from the test output folder (the folder that holds Verdict.slnx).</summary>
internal static class RepoFiles
{
    public static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return folder.FullName;
    }

    public static string PathOf(params string[] parts)
    {
        return Path.Combine([Root(), .. parts]);
    }

    /// <summary>The file's text with CRLF line ends turned into LF, so checks work on a Windows checkout too.</summary>
    public static string ReadText(params string[] parts)
    {
        return File.ReadAllText(PathOf(parts)).Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
