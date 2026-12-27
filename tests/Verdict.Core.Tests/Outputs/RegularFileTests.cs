using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Verdict.Core.Tests.Identity;
using Verdict.Native;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 709: <c>RegularFile.OpenRead</c> with <c>noFollow</c> (how <c>GitAdrChannel</c> reads a superseded
/// ADR) refuses a symbolic link at the path; without it the link is followed, as the webhook secret needs. Job 727:
/// a FIFO or a socket is refused with <see cref="IOException"/>, with and without <c>noFollow</c>, and never
/// blocks. Job 752: on Windows <c>noFollow</c> opens the entry itself and checks the opened handle, never the
/// path. Job 754: the relative-path test runs on every OS in a <see cref="CurrentFolderScratch"/>
/// folder. Job 848: a mode that changes between the <c>fstat</c> and the .NET read of <c>OpenRead</c> is checked
/// again (the fake mode readers change the file's mode at exactly that point, so no thread or delay is involved);
/// a steady mismatch is still refused. Job 892: on Windows a device path (<c>\\.\</c>, <c>\\?\GLOBALROOT\…</c>) is
/// refused by its form before the open.</summary>
public sealed class RegularFileTests : IDisposable
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode Shared = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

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

    // Job 752 AC-1
    [WindowsFact]
    public void Windows_NoFollow_RegularFile_ReadsLengthAndBytes_AndOpensTwice()
    {
        string file = Path.Combine(temp.FullName, "0001-file.md");
        File.WriteAllText(file, "decision");

        using SafeFileHandle first = RegularFile.OpenRead(file, noFollow: true);
        using SafeFileHandle second = RegularFile.OpenRead(file, noFollow: true);

        Assert.Equal("decision", ReadAll(first));
        Assert.Equal("decision", ReadAll(second));
    }

    // Job 752 AC-1, job 754 AC-1
    [Fact]
    public void NoFollow_RelativePath_Opens()
    {
        // Relative to the current folder, which no test of this assembly changes; the temp folder may be on
        // another drive, so this test's folder is made in the current one and removed by the scratch itself.
        using CurrentFolderScratch scratch = new();
        File.WriteAllText(Path.Combine(scratch.FullPath, "0001-file.md"), "relative");
        string relative = Path.Combine(scratch.Name, "0001-file.md");
        Assert.False(Path.IsPathRooted(relative));

        using (SafeFileHandle handle = RegularFile.OpenRead(relative, noFollow: true))
        {
            Assert.Equal("relative", ReadAll(handle));
        }
    }

    // Job 752 AC-1
    [WindowsFact]
    public void Windows_NoFollow_PathLongerThan260_Opens()
    {
        string folder = temp.FullName;
        for (int part = 0; part < 6; part++)
        {
            folder = Path.Combine(folder, new string('a', 50));
        }

        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "0001-file.md");
        File.WriteAllText(file, "long");
        Assert.True(file.Length > 260);

        using SafeFileHandle handle = RegularFile.OpenRead(file, noFollow: true);

        Assert.Equal("long", ReadAll(handle));
    }

    // Job 752 AC-2, AC-4, AC-7
    [WindowsFact]
    public void Windows_NoFollow_LinkToFile_Refused_FollowedWithoutNoFollow()
    {
        string target = Path.Combine(temp.FullName, "0001-target.md");
        File.WriteAllText(target, "text");
        string link = Path.Combine(temp.FullName, "0002-link.md");
        File.CreateSymbolicLink(link, target);

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(link, noFollow: true).Dispose());

        AssertFixedText(refused, link);
        Assert.Equal("not a regular file", refused.Message);
        Assert.Equal("text", File.ReadAllText(target));
        using (SafeFileHandle followed = RegularFile.OpenRead(link))
        {
            Assert.Equal("text", ReadAll(followed));
        }

        File.Delete(link);
        Assert.False(File.Exists(link));
        Assert.Equal("text", File.ReadAllText(target));
    }

    // Job 752 AC-3, AC-4, AC-7
    [WindowsFact]
    public void Windows_NoFollow_Folder_Refused()
    {
        string folder = Path.Combine(temp.FullName, "0001-folder.md");
        Directory.CreateDirectory(folder);

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(folder, noFollow: true).Dispose());

        AssertFixedText(refused, folder);
        Directory.Delete(folder);
        Assert.False(Directory.Exists(folder));
    }

    // Job 752 AC-3, AC-4, AC-7
    [WindowsFact]
    public void Windows_NoFollow_LinkToFolder_Refused()
    {
        string target = Path.Combine(temp.FullName, "target");
        Directory.CreateDirectory(target);
        string link = Path.Combine(temp.FullName, "0001-link.md");
        Directory.CreateSymbolicLink(link, target);

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(link, noFollow: true).Dispose());

        AssertFixedText(refused, link);
        Directory.Delete(link);
        Assert.False(Directory.Exists(link));
        Assert.True(Directory.Exists(target));
    }

    // Job 752 AC-3, AC-4, AC-7
    [WindowsFact]
    public void Windows_NoFollow_Junction_Refused()
    {
        string target = Path.Combine(temp.FullName, "target");
        Directory.CreateDirectory(target);
        string junction = Path.Combine(temp.FullName, "0001-junction.md");
        MakeJunction(junction, target);

        IOException refused = Assert.Throws<IOException>(
            () => RegularFile.OpenRead(junction, noFollow: true).Dispose());

        AssertFixedText(refused, junction);
        Directory.Delete(junction);
        Assert.False(Directory.Exists(junction));
        Assert.True(Directory.Exists(target));
    }

    // Job 752 AC-3, AC-7
    [WindowsFact]
    public void Windows_NoFollow_NothingThere_Refused()
    {
        string missing = Path.Combine(temp.FullName, "0001-missing.md");

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(missing, noFollow: true).Dispose());

        AssertFixedText(refused, missing);
        Assert.Equal("open failed", refused.Message);
    }

    // Job 892 AC-1, AC-3, AC-5: \\.\ plus a disk file's full path names that very file in the device namespace,
    // and the handle check would accept it; only the refusal by path, before CreateFileW, stops the open.
    [WindowsFact]
    public void Windows_NoFollow_DotDevicePath_RefusedBeforeTheOpen()
    {
        string file = Path.Combine(temp.FullName, "0001-file.md");
        File.WriteAllText(file, "decision");
        string device = @"\\.\" + file;
        string slashed = "//./" + file.Replace('\\', '/');

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(device, noFollow: true).Dispose());
        IOException slashedRefused = Assert.Throws<IOException>(
            () => RegularFile.OpenRead(slashed, noFollow: true).Dispose());

        Assert.Equal("open failed", refused.Message);
        Assert.Equal("open failed", slashedRefused.Message);
        using SafeFileHandle plain = RegularFile.OpenRead(file, noFollow: true);
        Assert.Equal("decision", ReadAll(plain));
    }

    // Job 892 AC-2, AC-3, AC-5
    [WindowsFact]
    public void Windows_NoFollow_GlobalRootPath_RefusedBeforeTheOpen()
    {
        const string GlobalRoot = @"\\?\GLOBALROOT\Device\HarddiskVolume1\x";

        IOException refused = Assert.Throws<IOException>(
            () => RegularFile.OpenRead(GlobalRoot, noFollow: true).Dispose());

        Assert.Equal("open failed", refused.Message);
    }

    // Job 892 AC-2, AC-3
    [WindowsFact]
    public void Windows_NoFollow_LongDrivePath_StillOpens()
    {
        string file = Path.Combine(temp.FullName, "0001-file.md");
        File.WriteAllText(file, "long form");

        using SafeFileHandle handle = RegularFile.OpenRead(@"\\?\" + file, noFollow: true);

        Assert.Equal("long form", ReadAll(handle));
    }

    // Job 892 AC-5, AC-6: a pure string check, so it runs on every OS.
    [Theory]
    [InlineData(@"\\.\COM1", true)]
    [InlineData(@"\\.\C:\x", true)]
    [InlineData(@"\\?\GLOBALROOT\Device\x", true)]
    [InlineData(@"\\?\Volume{0b6f2c4e-1d3a-4c5b-9e8f-7a6b5c4d3e2f}\x", true)]
    [InlineData(@"\\?\C:", true)]
    [InlineData(@"\\?\UNCx\s", true)]
    [InlineData(@"\\?\C:\x", false)]
    [InlineData(@"\\?\z:\x", false)]
    [InlineData(@"\\?\UNC\s\sh\f", false)]
    [InlineData(@"\\?\unc\s\sh\f", false)]
    [InlineData(@"C:\x", false)]
    [InlineData(@"\\server\share\f", false)]
    public void IsWindowsDevicePath_RefusesOnlyDeviceForms(string fullPath, bool expected)
    {
        Assert.Equal(expected, RegularFile.IsWindowsDevicePath(fullPath));
    }

    // Job 752 AC-5
    [Theory]
    [InlineData(0x20u, 1u, true)]
    [InlineData(0x80u, 1u, true)]
    [InlineData(0x0u, 1u, true)]
    [InlineData(0x420u, 1u, false)]
    [InlineData(0x400u, 1u, false)]
    [InlineData(0x10u, 1u, false)]
    [InlineData(0x410u, 1u, false)]
    [InlineData(0x20u, 0u, false)]
    [InlineData(0x20u, 2u, false)]
    [InlineData(0x20u, 3u, false)]
    [InlineData(0x80u, 0x8000u, false)]
    [InlineData(0x400u, 2u, false)]
    [InlineData(0x10u, 3u, false)]
    [InlineData(0x410u, 0u, false)]
    public void IsWindowsRegularFile_OnlyDiskFileWithoutReparseOrFolderBit(
        uint attributes, uint fileType, bool expected)
    {
        Assert.Equal(expected, RegularFile.IsWindowsRegularFile(attributes, fileType));
    }

    // Job 752 AC-1 (the path form that keeps long paths and shares opening)
    [Theory]
    [InlineData(@"C:\repo\docs\0001-a.md", @"\\?\C:\repo\docs\0001-a.md")]
    [InlineData(@"\\server\share\docs\0001-a.md", @"\\?\UNC\server\share\docs\0001-a.md")]
    [InlineData(@"\\?\C:\repo\0001-a.md", @"\\?\C:\repo\0001-a.md")]
    [InlineData(@"\\?\UNC\server\share\0001-a.md", @"\\?\UNC\server\share\0001-a.md")]
    [InlineData(@"\\.\NUL", @"\\.\NUL")]
    public void WindowsLongPath_PrefixesFullPath(string fullPath, string expected)
    {
        Assert.Equal(expected, WindowsFile.WindowsLongPath(fullPath));
    }

    // Job 752 AC-6, job 848 AC-10
    [Fact]
    public void Source_HasNoPathBasedLinkCheck()
    {
        string native = string.Concat(
            Directory.GetFiles(RepoFiles.PathOf("src", "Verdict.Native"), "*.cs", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));

        foreach (string source in new[] { RepoFiles.ReadText("src", "Verdict.Outputs", "RegularFile.cs"), native })
        {
            Assert.DoesNotContain("LinkTarget", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FileAttributes.ReparsePoint", source, StringComparison.Ordinal);
            Assert.DoesNotContain("IsLink", source, StringComparison.Ordinal);
        }

        Assert.Contains("CreateFileW", native, StringComparison.Ordinal);
        Assert.Contains("GetFileInformationByHandle", native, StringComparison.Ordinal);
    }

    // Job 848 AC-2
    [UnixTheory]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public void AModeNarrowedBetweenTheTwoReadsIsCheckedAgainAndOpens(bool noFollow)
    {
        string file = SharedFile("0001-narrowed.md", "narrowed");
        int calls = 0;

        using SafeFileHandle handle = RegularFile.OpenRead(file, noFollow, opened =>
        {
            calls++;
            if (calls == 1)
            {
                File.SetUnixFileMode(file, OwnerOnly);
            }

            return File.GetUnixFileMode(opened);
        });

        Assert.False(handle.IsInvalid);
        Assert.Equal("narrowed", ReadAll(handle));
        Assert.Equal(2, calls);
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(file));
    }

    // Job 848 AC-7
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AMismatchWhileTheModeStaysTheSameIsRefusedAfterOneRead()
    {
        string file = SharedFile("0001-unchanged.md", "unchanged");
        int calls = 0;
        SafeFileHandle? seen = null;

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(file, false, opened =>
        {
            calls++;
            seen = opened;
            return OwnerOnly;
        }));

        Assert.Equal("stat layout mismatch", refused.Message);
        Assert.Equal(1, calls);
        Assert.True(seen?.IsClosed);
        Assert.Equal(Shared, File.GetUnixFileMode(file));
        File.Delete(file);
        Assert.False(File.Exists(file));
    }

    // Job 848 AC-7
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AModeThatChangesOnEveryTryIsRefusedAfterTheLastTry()
    {
        string file = SharedFile("0001-changing.md", "changing");
        int calls = 0;
        SafeFileHandle? seen = null;

        IOException refused = Assert.Throws<IOException>(() => RegularFile.OpenRead(file, true, opened =>
        {
            calls++;
            seen = opened;
            UnixFileMode next = calls % 2 == 1 ? OwnerOnly : Shared;
            File.SetUnixFileMode(file, next);
            return next;
        }));

        Assert.Equal("stat layout mismatch", refused.Message);
        Assert.Equal(3, UnixFile.StatTries);
        Assert.Equal(UnixFile.StatTries, calls);
        Assert.True(seen?.IsClosed);
        using (FileStream exclusive = new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("changing".Length, exclusive.Length);
        }

        File.Delete(file);
        Assert.False(File.Exists(file));
    }

    // Job 752 AC-9
    [Fact]
    public void OutputsDoc_DescribesTheWindowsOpen()
    {
        // ReadText has already turned CRLF into LF, so joining the wrapped lines needs only '\n'.
        string doc = RepoFiles.ReadText("docs", "outputs.md").Replace('\n', ' ');

        Assert.Contains("FILE_FLAG_OPEN_REPARSE_POINT", doc, StringComparison.Ordinal);
        Assert.Contains("refuses any reparse point", doc, StringComparison.Ordinal);
        Assert.Contains("folder or non-disk file on the opened handle", doc, StringComparison.Ordinal);
    }

    /// <summary>A new file with <paramref name="text"/> in the test's own temp folder, with mode 0644 whatever the
    /// umask is.</summary>
    [UnsupportedOSPlatform("windows")]
    private string SharedFile(string name, string text)
    {
        string file = Path.Combine(temp.FullName, name);
        File.WriteAllText(file, text);
        File.SetUnixFileMode(file, Shared);
        return file;
    }

    private static string ReadAll(SafeFileHandle handle)
    {
        byte[] bytes = new byte[RandomAccess.GetLength(handle)];
        int read = 0;
        while (read < bytes.Length)
        {
            int count = RandomAccess.Read(handle, bytes.AsSpan(read), read);
            Assert.True(count > 0);
            read += count;
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Job 752 AC-7: the message is one of the fixed texts and does not name the path.</summary>
    private static void AssertFixedText(IOException refused, string path)
    {
        Assert.Contains(refused.Message, new[] { "open failed", "stat failed", "not a regular file" });
        Assert.DoesNotContain(Path.GetFileName(path), refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Makes a junction with <c>cmd /c mklink /J</c> (Windows), waiting for it within
    /// <see cref="SpecialFiles.ProcessExitLimit"/>.</summary>
    private static void MakeJunction(string junction, string target)
    {
        ProcessStartInfo start = new("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(junction);
        start.ArgumentList.Add(target);
        using Process process = Process.Start(start)!;
        if (!process.WaitForExit(SpecialFiles.ProcessExitLimit))
        {
            process.Kill();
            Assert.Fail($"mklink did not exit within {SpecialFiles.ProcessExitLimit.TotalSeconds} s.");
        }

        Assert.Equal(0, process.ExitCode);
        Assert.True(Directory.Exists(junction));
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
