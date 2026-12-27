using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 762: <see cref="NativeFile.Describe(SafeFileHandle, NativePlatform)"/> reads the mode twice
/// (<c>fstat</c>, then .NET) as a guard against a wrong <c>struct stat</c> layout. A mode that another thread or
/// program changes between the two reads is not a layout mismatch: the check is tried again, a bounded number of
/// times. The fake mode readers change the folder's mode at exactly that point, so no thread or delay is
/// involved.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class NativeFileDescribeTests : IDisposable
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode Shared = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const int Checkers = 8;

    private const int Rounds = 200;

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        TempFolders.Delete(temp.Path);
    }

    // AC-1
    [UnixFact]
    public void AModeNarrowedBetweenTheTwoReadsIsCheckedAgainAndAccepted()
    {
        string folder = SharedFolder("narrowed");
        using SafeFileHandle handle = Open(folder);
        int calls = 0;

        NativeFileFacts facts = NativeFile.Describe(handle, NativePlatform.Current, opened =>
        {
            calls++;
            if (calls == 1)
            {
                File.SetUnixFileMode(folder, OwnerOnly);
            }

            return File.GetUnixFileMode(opened);
        });

        Assert.Equal(NativeFileKind.Folder, facts.Kind);
        Assert.Equal(NativeFile.EffectiveUser(), facts.Owner);
        Assert.Equal(2, calls);
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(folder));
    }

    // AC-2
    [UnixFact]
    public void AMismatchWhileTheModeStaysTheSameIsRefusedWithoutAnotherTry()
    {
        string folder = SharedFolder("unchanged");
        using SafeFileHandle handle = Open(folder);
        int calls = 0;

        Assert.Throws<IOException>(() => NativeFile.Describe(handle, NativePlatform.Current, _ =>
        {
            calls++;
            return OwnerOnly;
        }));

        Assert.Equal(1, calls);
        Assert.Equal(Shared, File.GetUnixFileMode(folder));
    }

    // AC-3
    [UnixFact]
    public void AModeThatChangesOnEveryTryIsRefusedAfterTheLastTry()
    {
        string folder = SharedFolder("changing");
        using SafeFileHandle handle = Open(folder);
        int calls = 0;

        Assert.Throws<IOException>(() => NativeFile.Describe(handle, NativePlatform.Current, _ =>
        {
            calls++;
            UnixFileMode next = calls % 2 == 1 ? OwnerOnly : Shared;
            File.SetUnixFileMode(folder, next);
            return next;
        }));

        Assert.Equal(3, NativeFile.DescribeTries);
        Assert.Equal(NativeFile.DescribeTries, calls);
    }

    // AC-4
    [UnixFact]
    public async Task FolderChecksThatNarrowTheFolderAtTheSameTimeAllPass()
    {
        uint? owner = NativeFile.EffectiveUser();
        List<string> errors = [];
        List<UnixFileMode> modes = [];

        for (int round = 0; round < Rounds; round++)
        {
            string folder = SharedFolder("round-" + round);
            using Barrier start = new(Checkers);
            Task<string?>[] checks = new Task<string?>[Checkers];
            for (int i = 0; i < Checkers; i++)
            {
                checks[i] = Task.Factory.StartNew(
                    () => Check(folder, owner, start), CancellationToken.None, TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }

            string?[] results = await Waits.Within(() => Task.WhenAll(checks), "the eight folder checks");
            errors.AddRange(results.OfType<string>().Select(error => $"round {round}: {error}"));
            modes.Add(File.GetUnixFileMode(folder));
        }

        Assert.Empty(errors);
        Assert.All(modes, mode => Assert.Equal(OwnerOnly, mode));
    }

    private static string? Check(string folder, uint? owner, Barrier start)
    {
        try
        {
            if (!start.SignalAndWait(Waits.BackgroundWorkLimit))
            {
                return "the other checks did not start";
            }

            OwnerOnlyFile.PrepareFolder(folder, owner, NativePlatform.Current);
            return null;
        }
        catch (Exception exception)
        {
            return exception.GetType().Name + ": " + exception.Message;
        }
    }

    /// <summary>A new folder below the test's own temp folder with mode 0755, whatever the umask is.</summary>
    private string SharedFolder(string name)
    {
        string folder = Path.Combine(temp.Path, name);
        Directory.CreateDirectory(folder);
        File.SetUnixFileMode(folder, Shared);
        return folder;
    }

    private static SafeFileHandle Open(string folder)
    {
        return NativeFile.TryOpen(folder, NativePlatform.Current)
            ?? throw new InvalidOperationException("The test folder is missing.");
    }
}
