using System.Net.Sockets;
using Microsoft.Win32.SafeHandles;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 709: <c>RegularFile.OpenRead</c> with <c>noFollow</c> (how <c>GitAdrChannel</c> reads a superseded
/// ADR) refuses a symbolic link at the path; without it the link is followed, as the webhook secret needs. Job 727:
/// a FIFO or a socket is refused with <see cref="IOException"/>, with and without <c>noFollow</c>, and never
/// blocks.</summary>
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

    // Job 727 AC-1
    [UnixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fifo_RefusedWithoutBlocking(bool noFollow)
    {
        string fifo = Path.Combine(temp.FullName, "0002-pipe.md");
        SpecialFiles.MakeFifo(fifo);

        Exception? thrown = await OpenWithin(fifo, noFollow, "OpenRead on a FIFO");

        Assert.IsType<IOException>(thrown);
        Assert.True(File.Exists(fifo));
    }

    // Job 727 AC-2
    [UnixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Socket_RefusedWithoutBlocking(bool noFollow)
    {
        string path = Path.Combine(temp.FullName, "0003-sock.md");
        using Socket socket = SpecialFiles.MakeSocket(path);

        Exception? thrown = await OpenWithin(path, noFollow, "OpenRead on a socket");

        Assert.IsType<IOException>(thrown);
        Assert.True(new FileInfo(path).Exists);
    }

    /// <summary>The exception <c>OpenRead</c> throws (null when it opens), on a pool thread within
    /// <see cref="Waits.BackgroundWorkLimit"/>, so an open that blocks fails the test instead of hanging it.</summary>
    private static Task<Exception?> OpenWithin(string path, bool noFollow, string what)
    {
        return Waits.Within<Exception?>(
            () => Task.FromResult<Exception?>(Record.Exception(() => RegularFile.OpenRead(path, noFollow).Dispose())),
            what);
    }
}
