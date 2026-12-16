using Microsoft.Win32.SafeHandles;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 709: <c>RegularFile.OpenRead</c> with <c>noFollow</c> (how <c>GitAdrChannel</c> reads a superseded
/// ADR) refuses a symbolic link at the path; without it the link is followed, as the webhook secret needs.</summary>
public sealed class RegularFileTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-regular-file-");

    public void Dispose()
    {
        TempFolders.Delete(temp.FullName);
    }

    [UnixFact]
    public void NoFollow_RegularFile_Opens_LinkRefused()
    {
        string target = Path.Combine(temp.FullName, "0001-target.md");
        File.WriteAllText(target, "text");
        string link = Path.Combine(temp.FullName, "0002-link.md");
        File.CreateSymbolicLink(link, target);

        using (SafeFileHandle handle = RegularFile.OpenRead(target, noFollow: true))
        {
            Assert.Equal(4, RandomAccess.GetLength(handle));
        }

        Assert.Throws<IOException>(() => RegularFile.OpenRead(link, noFollow: true).Dispose());
        using SafeFileHandle followed = RegularFile.OpenRead(link);
        Assert.Equal(4, RandomAccess.GetLength(followed));
    }

    [UnixFact]
    public void NoFollow_Folder_Refused()
    {
        Assert.Throws<IOException>(() => RegularFile.OpenRead(temp.FullName, noFollow: true).Dispose());
    }
}
