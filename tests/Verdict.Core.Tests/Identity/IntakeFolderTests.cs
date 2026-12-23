using Verdict.Core.Intake;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 731: the intake listing stops after a fixed number of entries of any kind (AC-1, AC-3), counts one
/// <see cref="IntakeFolder.TooManyEntries"/> refusal while the folder stays over the cap (AC-2) and never counts a
/// kept refusal again under a capped listing (AC-4). The folder is built with a cap of 3; where the result depends
/// on the file system's listing order, only counts are asserted.</summary>
public sealed class IntakeFolderTests : IDisposable
{
    private const int Cap = 3;

    private readonly TempFolder temp = new();

    private readonly IntakeFolder folder;

    public IntakeFolderTests()
    {
        folder = new IntakeFolder(temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, Cap);
        Directory.CreateDirectory(folder.FolderPath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                folder.FolderPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public void Dispose()
    {
        temp.Dispose();
    }

    // AC-1: with 5 valid files a scan takes 3 and counts the cap once; once those are deleted the next takes the
    // other 2 and counts nothing.
    [Fact]
    public void Scan_OverCap_TakesListedFilesAndCountsOnce()
    {
        for (int i = 0; i < 5; i++)
        {
            Drop($"f{i}.json", Valid());
        }

        IntakeScan first = folder.Scan();

        Assert.Equal(Cap, first.Taken.Count);
        Assert.Equal([IntakeFolder.TooManyEntries], first.Refusals);
        foreach (IntakeFile file in first.Taken)
        {
            Assert.True(folder.Delete(file.Name));
        }

        IntakeScan second = folder.Scan();

        Assert.Equal(2, second.Taken.Count);
        Assert.Empty(second.Refusals);
        Assert.Empty(first.Taken.Select(file => file.Name).Intersect(second.Taken.Select(file => file.Name)));
    }

    // AC-2: the cap is counted once while the folder stays over it, not when it is at the cap, and again once it is
    // over it once more.
    [Fact]
    public void Scan_StaysOverCap_CountedOnceUntilBelow()
    {
        for (int i = 0; i < 4; i++)
        {
            Drop($"x{i}.tmp", []);
        }

        int counted = 0;
        for (int i = 0; i < 3; i++)
        {
            IntakeScan scan = folder.Scan();
            Assert.Empty(scan.Taken);
            counted += scan.Refusals.Count(refusal => refusal == IntakeFolder.TooManyEntries);
            Assert.All(scan.Refusals, refusal => Assert.Equal(IntakeFolder.TooManyEntries, refusal));
        }

        Assert.Equal(1, counted);
        File.Delete(Path.Combine(folder.FolderPath, "x3.tmp"));
        Assert.Empty(folder.Scan().Refusals);
        Drop("x3.tmp", []);
        Assert.Equal([IntakeFolder.TooManyEntries], folder.Scan().Refusals);
    }

    // AC-3: ignored names and sub-folders count towards the cap like valid files; exactly the cap is not over it.
    [Fact]
    public void Scan_EveryKindOfEntryCounts()
    {
        Drop("a.tmp", []);
        Drop("b.txt", []);
        Directory.CreateDirectory(Path.Combine(folder.FolderPath, "sub"));
        Drop("c.json", Valid());

        Assert.Contains(IntakeFolder.TooManyEntries, folder.Scan().Refusals);

        Directory.Delete(Path.Combine(folder.FolderPath, "sub"));

        Assert.Empty(folder.Scan().Refusals);
    }

    // AC-4: under a capped listing a kept refusal is not counted again: 10 further scans count nothing new.
    [Fact]
    public void Scan_CappedListing_KeptRefusalNotCountedAgain()
    {
        Drop("big.json", new byte[PushedQuestions.MaxFileBytes + 1]);
        for (int i = 0; i < 3; i++)
        {
            Drop($"x{i}.tmp", []);
        }

        IntakeScan first = folder.Scan();

        Assert.Empty(first.Taken);
        Assert.Single(first.Refusals, refusal => refusal == IntakeFolder.TooManyEntries);
        Assert.All(
            first.Refusals,
            refusal => Assert.Contains(refusal, new[] { IntakeFolder.TooManyEntries, IntakeFolder.TooLarge }));
        Assert.True(first.Refusals.Count <= 2);
        int total = first.Refusals.Count;
        for (int i = 0; i < 10; i++)
        {
            IntakeScan scan = folder.Scan();
            Assert.Empty(scan.Taken);
            total += scan.Refusals.Count;
        }

        Assert.Equal(first.Refusals.Count, total);
        Assert.True(File.Exists(Path.Combine(folder.FolderPath, "big.json")));
    }

    // Job 731 PR nit: while the folder stays over the cap, a kept name that is gone is forgotten even though the
    // capped listing does not show it, so rotating refused names cannot grow the memory.
    [Fact]
    public void Scan_CappedListing_GoneKeptNamesForgotten()
    {
        Drop("x0.tmp", []);
        Drop("x1.tmp", []);
        for (int round = 0; round < 5; round++)
        {
            string big = $"big{round}.json";
            Drop(big, new byte[PushedQuestions.MaxFileBytes + 1]);
            Assert.Equal([IntakeFolder.TooLarge], folder.Scan().Refusals);
            Assert.Equal(1, folder.KeptCount);
            Drop("x2.tmp", []);
            Drop("x3.tmp", []);
            File.Delete(Path.Combine(folder.FolderPath, big));

            IntakeScan capped = folder.Scan();

            Assert.Equal([IntakeFolder.TooManyEntries], capped.Refusals);
            Assert.Equal(0, folder.KeptCount);
            File.Delete(Path.Combine(folder.FolderPath, "x2.tmp"));
            File.Delete(Path.Combine(folder.FolderPath, "x3.tmp"));
        }
    }

    private static byte[] Valid()
    {
        return PushedQuestions.Write(new PushedQuestion(
            "Which database?", new ContextSource("Projects/Queue.md", "q-1"), [new PushedOption("SQLite", [], [])]));
    }

    private void Drop(string name, byte[] bytes)
    {
        string path = Path.Combine(folder.FolderPath, name);
        File.WriteAllBytes(path, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
