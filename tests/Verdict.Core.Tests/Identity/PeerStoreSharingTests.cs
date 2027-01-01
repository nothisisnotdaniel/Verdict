using System.Diagnostics;
using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 745, AC-12 and AC-13: two stores on one data folder (Verdict and Context) keep each other's peers
/// (<see cref="PeerStore.Change"/>) and notice each other's writes (<see cref="PeerStore.LoadIfChanged"/>). Job 746:
/// a file that is gone although the store has seen one is refused, not read as an empty book.</summary>
public sealed class PeerStoreSharingTests : IDisposable
{
    private const int Writers = 8;

    /// <summary>Job 817: how long the test waits for the seven writers to finish once the lock is free (a failure
    /// limit only; seven writes take well under a second).</summary>
    private static readonly TimeSpan WritersFinishLimit = TimeSpan.FromSeconds(60);

    /// <summary>Job 817: how long each writer waits for the lock; longer than both of the test's own failure limits
    /// (<see cref="Waits.BackgroundWorkLimit"/> and <see cref="WritersFinishLimit"/>) together.</summary>
    private static readonly TimeSpan WriterLockWait = TimeSpan.FromMinutes(10);

    private static readonly PublicIdentity Own = new("own", Instances.Bytes(1), Instances.Bytes(2));
    private static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));
    private static readonly PublicIdentity Bob = new("Bob", Instances.Bytes(21), Instances.Bytes(22));

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        TempFolders.Delete(temp.Path);
    }

    // AC-12
    [Fact]
    public void TwoStoresThatEachAddAPeerLeaveBothInTheFileWithTheirFlags()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        PeerStore context = new(temp.Path, convertOlder: true);
        verdict.Load(Own);
        context.Load(Own);

        PeerBook first = verdict.Change(Own, book =>
        {
            book.Add(Ann);
            book.SetVerified(Ann.SigningKey, true);
        });
        PeerBook second = context.Change(Own, book => book.Add(Bob));

        PeerBook onDisk = new PeerStore(temp.Path, convertOlder: true).Load(Own);
        Assert.Equal(new[] { Ann }, first.Peers);
        Assert.Equal(new[] { Ann, Bob }, second.Peers);
        Assert.Equal(new[] { Ann, Bob }, onDisk.Peers);
        Assert.True(onDisk.IsVerified(Ann.SigningKey));
        Assert.False(onDisk.IsVerified(Bob.SigningKey));
        Assert.True(second.IsVerified(Ann.SigningKey));
    }

    // AC-12: the change is applied to the book on disk, not to an older one this store loaded.
    [Fact]
    public void ChangeSeesWhatAnotherStoreWroteSinceTheLoad()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        verdict.Load(Own);
        new PeerStore(temp.Path, convertOlder: true).Change(Own, book => book.Add(Ann));
        List<PublicIdentity> seen = [];

        verdict.Change(Own, book =>
        {
            seen.AddRange(book.Peers);
            book.SetVerified(Ann.SigningKey, true);
        });

        Assert.Equal(new[] { Ann }, seen);
        Assert.True(new PeerStore(temp.Path, convertOlder: true).Load(Own).IsVerified(Ann.SigningKey));
    }

    // AC-12: on a folder that does not exist yet, Change creates it and the file.
    [Fact]
    public void ChangeOnAMissingFolderCreatesTheFile()
    {
        string folder = Path.Combine(temp.Path, "new");

        PeerBook book = new PeerStore(folder, convertOlder: true).Change(Own, current => current.Add(Ann));

        Assert.Equal(new[] { Ann }, book.Peers);
        Assert.Equal(new[] { Ann }, new PeerStore(folder, convertOlder: true).Load(Own).Peers);
    }

    // AC-12
    [Fact]
    public void ChangeThatThrowsLeavesTheFileUnchangedAndPassesTheExceptionThrough()
    {
        PeerStore store = new(temp.Path, convertOlder: true);
        store.Change(Own, book => book.Add(Ann));
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        InvalidOperationException thrown = new("refused by the caller");

        InvalidOperationException caught = Assert.Throws<InvalidOperationException>(() => store.Change(Own, book =>
        {
            book.Add(Bob);
            throw thrown;
        }));
        IdentityException refused = Assert.Throws<IdentityException>(() => store.Change(Own, book => book.Add(Ann)));

        Assert.Same(thrown, caught);
        Assert.Equal("A peer with this signing key is already added.", refused.Message);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
        Assert.Null(store.LoadIfChanged(Own));

        // The lock was let go: the next change goes through.
        Assert.Equal(new[] { Ann, Bob }, store.Change(Own, book => book.Add(Bob)).Peers);
    }

    // AC-12: eight stores, each adding its own peer at the same time, lose none. Job 817: the contention is set up
    // through observable state, not timing. Store 0 holds the lock while the seven others call Change; it lets go
    // only once each of them has found the lock held (LockBusyCount above 0), so all seven really wait.
    [Fact]
    public void StoresThatAddPeersAtTheSameTimeLoseNone()
    {
        PublicIdentity[] peers = Enumerable.Range(0, Writers)
            .Select(i => new PublicIdentity(
                "peer-" + i, Instances.Bytes((byte)(40 + (i * 10))), Instances.Bytes((byte)(45 + (i * 10)))))
            .ToArray();

        // The writers wait for the lock far longer than this test waits for them (Waits.BackgroundWorkLimit plus
        // WritersFinishLimit), so a slow machine fails the test with a message that names the wait, never with
        // "The data folder is in use by another program." from a writer that gave up first.
        PeerStore[] stores = peers
            .Select(_ => new PeerStore(
                temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, WriterLockWait, convertOlder: true))
            .ToArray();
        Exception?[] errors = new Exception?[Writers];
        Thread[] threads = new Thread[Writers];

        using (PeerStore.PeerLock held = stores[0].LockForChange(TimeSpan.Zero))
        {
            for (int i = 1; i < Writers; i++)
            {
                int index = i;
                threads[i] = new Thread(() =>
                {
                    try
                    {
                        stores[index].Change(Own, book => book.Add(peers[index]));
                    }
                    catch (Exception error)
                    {
                        errors[index] = error;
                    }
                })
                {
                    IsBackground = true,
                };
                threads[i].Start();
            }

            // A writer that failed before it waited ends its thread; it is reported below, not as this wait.
            Waits.Until(
                () => Enumerable.Range(1, Writers - 1)
                    .All(i => stores[i].LockBusyCount > 0 || !threads[i].IsAlive),
                "the seven writers wait for the lock");
            stores[0].Change(held, Own, book => book.Add(peers[0]));
        }

        // Thread.Join on this thread: no pool thread is needed to join the writers.
        Stopwatch watch = Stopwatch.StartNew();
        for (int i = 1; i < Writers; i++)
        {
            TimeSpan left = WritersFinishLimit - watch.Elapsed;
            if (!threads[i].Join(left > TimeSpan.Zero ? left : TimeSpan.Zero))
            {
                Assert.Fail($"Timed out after {WritersFinishLimit.TotalSeconds} s waiting for writer {i} to finish.");
            }
        }

        string[] failures = errors
            .Select((error, index) => error is null ? null : $"writer {index}: {error.GetType().Name}: {error.Message}")
            .OfType<string>()
            .ToArray();
        Assert.True(failures.Length == 0, "Writers failed: " + string.Join("; ", failures));
        PeerBook onDisk = new PeerStore(temp.Path, convertOlder: true).Load(Own);
        Assert.Equal(
            peers.Select(peer => peer.Name).Order(StringComparer.Ordinal),
            onDisk.Peers.Select(peer => peer.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
    }

    // AC-13
    [Fact]
    public void LoadIfChangedIsNullForTheBytesThisStoreLastLoadedOrSaved()
    {
        PeerStore store = new(temp.Path, convertOlder: true);
        Assert.Null(store.LoadIfChanged(Own));
        PeerBook book = new(Own);
        book.Add(Ann);

        store.Save(book);
        Assert.Null(store.LoadIfChanged(Own));
        store.Change(Own, current => current.Add(Bob));
        Assert.Null(store.LoadIfChanged(Own));
        store.Load(Own);
        Assert.Null(store.LoadIfChanged(Own));
    }

    // AC-13: a file another store wrote is loaded once; then it is the known one.
    [Fact]
    public void LoadIfChangedReturnsTheBookAnotherStoreWrote()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        verdict.Load(Own);

        new PeerStore(temp.Path, convertOlder: true).Change(Own, book =>
        {
            book.Add(Ann);
            book.SetVerified(Ann.SigningKey, true);
        });
        PeerBook? appeared = verdict.LoadIfChanged(Own);
        PeerBook? unchanged = verdict.LoadIfChanged(Own);

        Assert.NotNull(appeared);
        Assert.Equal(new[] { Ann }, appeared.Peers);
        Assert.True(appeared.IsVerified(Ann.SigningKey));
        Assert.Null(unchanged);
    }

    // AC-13: the bytes decide, not the size or the write time: a change of the same length, written right after
    // the load, is seen.
    [Fact]
    public void LoadIfChangedSeesAChangeOfTheSameLength()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        long length = new FileInfo(file).Length;
        DateTime written = File.GetLastWriteTimeUtc(file);

        PeerBook other = new(Own);
        other.Add(new PublicIdentity("Amy", Ann.SigningKey, Ann.SealingKey));
        new PeerStore(temp.Path, convertOlder: true).Save(other);
        File.SetLastWriteTimeUtc(file, written);
        PeerBook? changed = verdict.LoadIfChanged(Own);

        Assert.Equal(length, new FileInfo(file).Length);
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.NotNull(changed);
        Assert.Equal("Amy", Assert.Single(changed.Peers).Name);
    }

    // Job 746 AC-1 (replaces job 745's rule "a file that went away is an empty book, once"): a file that is gone
    // although this store has seen one throws, on every call, and gives no book.
    [Fact]
    public void LoadIfChangedSeesAFileThatWentAway()
    {
        PeerStore verdict = Impatient(temp.Path);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);

        File.Delete(Path.Combine(temp.Path, PeerStore.FileName));
        IdentityException first = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        IdentityException second = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        Assert.Equal("The peer file is gone.", first.Message);
        Assert.Equal(first.Message, second.Message);
        Assert.False(File.Exists(Path.Combine(temp.Path, PeerStore.FileName)));
    }

    // Job 746 AC-1: each way a store can have seen a file counts (Load, LoadIfChanged, Save, Change), also a file
    // without peers.
    [Theory]
    [InlineData("Load")]
    [InlineData("LoadIfChanged")]
    [InlineData("Save")]
    [InlineData("Change")]
    public void LoadIfChangedThrowsForAGoneFileHoweverTheStoreSawIt(string how)
    {
        PeerStore verdict = Impatient(temp.Path);
        if (how is "Load" or "LoadIfChanged")
        {
            Impatient(temp.Path).Save(new PeerBook(Own));
        }

        switch (how)
        {
            case "Load":
                Assert.Empty(verdict.Load(Own).Peers);
                break;
            case "LoadIfChanged":
                Assert.NotNull(verdict.LoadIfChanged(Own));
                break;
            case "Save":
                verdict.Save(new PeerBook(Own));
                break;
            default:
                verdict.Change(Own, _ => { });
                break;
        }

        File.Delete(Path.Combine(temp.Path, PeerStore.FileName));

        IdentityException gone = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        Assert.Equal("The peer file is gone.", gone.Message);
    }

    // Job 746 AC-1: the whole data folder gone is the same.
    [Fact]
    public void LoadIfChangedThrowsWhenTheWholeFolderIsGone()
    {
        string folder = Path.Combine(temp.Path, "data");
        PeerStore verdict = Impatient(folder);
        verdict.Change(Own, book => book.Add(Ann));

        Directory.Delete(folder, recursive: true);
        IdentityException first = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        IdentityException second = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        Assert.Equal("The peer file is gone.", first.Message);
        Assert.Equal(first.Message, second.Message);
        Assert.False(Directory.Exists(folder));
    }

    // Job 746 AC-2: the file put back with the bytes last seen is the known one again.
    [Fact]
    public void LoadIfChangedIsNullWhenTheGoneFileIsPutBackWithTheSameBytes()
    {
        PeerStore verdict = Impatient(temp.Path);
        verdict.Change(Own, book => book.Add(Ann));
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        File.Delete(file);
        Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        KeyStore.CreateOwnerOnly(file, before);

        Assert.Null(verdict.LoadIfChanged(Own));
    }

    // Job 746 AC-2: a valid file with other bytes put back is loaded, once.
    [Fact]
    public void LoadIfChangedReturnsTheBookOfAnotherFilePutBack()
    {
        PeerStore verdict = Impatient(temp.Path);
        verdict.Change(Own, book => book.Add(Ann));
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        File.Delete(file);
        Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        PeerBook other = new(Own);
        other.Add(Ann);
        other.Add(Bob);
        other.SetVerified(Bob.SigningKey, true);
        Impatient(temp.Path).Save(other);
        PeerBook? back = verdict.LoadIfChanged(Own);

        Assert.NotNull(back);
        Assert.Equal(new[] { Ann, Bob }, back.Peers);
        Assert.True(back.IsVerified(Bob.SigningKey));
        Assert.Null(verdict.LoadIfChanged(Own));
    }

    // Job 746 AC-3: Change refuses a gone file before it calls the change, writes nothing and lets the lock go.
    [Fact]
    public void ChangeThrowsForAGoneFileCallsNothingAndWritesNothing()
    {
        PeerStore verdict = Impatient(temp.Path);
        verdict.Change(Own, book => book.Add(Ann));
        File.Delete(Path.Combine(temp.Path, PeerStore.FileName));
        int calls = 0;

        IdentityException gone = Assert.Throws<IdentityException>(() => verdict.Change(Own, book =>
        {
            calls++;
            book.Add(Bob);
        }));

        Assert.Equal("The peer file is gone.", gone.Message);
        Assert.Equal(0, calls);
        Assert.Equal(new[] { "identity.lock" }, Names());

        // The store still refuses, and the lock is free: a second store that does not wait changes the folder.
        Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        PeerStore second = Impatient(temp.Path);
        Assert.Equal(new[] { Bob }, second.Change(Own, book => book.Add(Bob)).Peers);
        Assert.Equal(0, second.LockBusyCount);
    }

    // Job 746 AC-3: with the whole data folder gone, Change may create the folder again but no file in it.
    [Fact]
    public void ChangeThrowsWhenTheWholeFolderIsGoneAndWritesNoFile()
    {
        string folder = Path.Combine(temp.Path, "data");
        PeerStore verdict = Impatient(folder);
        verdict.Change(Own, book => book.Add(Ann));
        Directory.Delete(folder, recursive: true);
        int calls = 0;

        IdentityException gone = Assert.Throws<IdentityException>(() => verdict.Change(Own, _ => calls++));

        Assert.Equal("The peer file is gone.", gone.Message);
        Assert.Equal(0, calls);
        Assert.DoesNotContain(
            Directory.Exists(folder) ? Directory.GetFileSystemEntries(folder).Select(Path.GetFileName) : [],
            name => name!.StartsWith(PeerStore.FileName, StringComparison.Ordinal));
    }

    // Job 746 AC-4: a store that has seen no file is as before: nothing changed for it while there is none, and
    // its Change creates the file.
    [Fact]
    public void AStoreThatHasSeenNoFileStillCreatesIt()
    {
        PeerStore verdict = Impatient(temp.Path);

        Assert.Empty(verdict.Load(Own).Peers);
        Assert.Null(verdict.LoadIfChanged(Own));
        Assert.Null(verdict.LoadIfChanged(Own));
        PeerBook book = verdict.Change(Own, current => current.Add(Ann));

        Assert.Equal(new[] { Ann }, book.Peers);
        Assert.Equal(new[] { Ann }, Impatient(temp.Path).Load(Own).Peers);
        Assert.Null(verdict.LoadIfChanged(Own));
    }

    // Job 746 AC-4: Load of a new store on a folder whose file is gone is an empty book, and Save writes the file
    // although the store has seen one that is gone.
    [Fact]
    public void LoadOfANewStoreIsEmptyAndSaveStillWritesAGoneFile()
    {
        PeerStore verdict = Impatient(temp.Path);
        PeerBook book = verdict.Change(Own, current => current.Add(Ann));
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        File.Delete(file);

        Assert.Empty(Impatient(temp.Path).Load(Own).Peers);
        Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        verdict.Save(book);

        Assert.True(File.Exists(file));
        Assert.Null(verdict.LoadIfChanged(Own));
        Assert.Equal(new[] { Ann }, Impatient(temp.Path).Load(Own).Peers);
        Assert.Equal(new[] { Ann, Bob }, verdict.Change(Own, current => current.Add(Bob)).Peers);
    }

    // AC-13: an invalid file throws as Load does, each time, and is never taken as known.
    [Fact]
    public void LoadIfChangedThrowsForAnInvalidFileAsLoadDoes()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        byte[] valid = File.ReadAllBytes(file);
        KeyStore.CreateOwnerOnly(file + ".bad", "{\"version\":2,\"peers\":[42]}"u8.ToArray());
        File.Move(file + ".bad", file, overwrite: true);

        IdentityException load = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));
        IdentityException first = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));
        IdentityException second = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        Assert.Equal("The peer file is not valid.", load.Message);
        Assert.Equal(load.Message, first.Message);
        Assert.Equal(load.Message, second.Message);

        // Back to the bytes the store knows: nothing changed for it.
        KeyStore.CreateOwnerOnly(file + ".good", valid);
        File.Move(file + ".good", file, overwrite: true);
        Assert.Null(verdict.LoadIfChanged(Own));
    }

    // AC-13: an unsafe file (readable by others, or a link) throws as Load does.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LoadIfChangedThrowsForAnUnsafeFileAsLoadDoes()
    {
        PeerStore verdict = new(temp.Path, convertOlder: true);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        IdentityException wide = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        string real = Path.Combine(temp.Path, "real.json");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(file, real);
        File.CreateSymbolicLink(file, real);
        IdentityException link = Assert.Throws<IdentityException>(() => verdict.LoadIfChanged(Own));

        Assert.Equal("The peer file grants access to group or others.", wide.Message);
        Assert.Equal("The peer file is a link.", link.Message);
    }

    /// <summary>A store that tries the lock once (zero wait).</summary>
    private static PeerStore Impatient(string folder)
    {
        return new PeerStore(
            folder, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, convertOlder: true);
    }

    private string[] Names()
    {
        return Directory.GetFileSystemEntries(temp.Path)
            .Select(entry => Path.GetFileName(entry))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
