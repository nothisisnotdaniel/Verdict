using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 745, AC-12 and AC-13: two stores on one data folder (Verdict and Context) keep each other's peers
/// (<see cref="PeerStore.Change"/>) and notice each other's writes (<see cref="PeerStore.LoadIfChanged"/>).</summary>
public sealed class PeerStoreSharingTests : IDisposable
{
    private const int Writers = 8;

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
        PeerStore verdict = new(temp.Path);
        PeerStore context = new(temp.Path);
        verdict.Load(Own);
        context.Load(Own);

        PeerBook first = verdict.Change(Own, book =>
        {
            book.Add(Ann);
            book.SetVerified(Ann.SigningKey, true);
        });
        PeerBook second = context.Change(Own, book => book.Add(Bob));

        PeerBook onDisk = new PeerStore(temp.Path).Load(Own);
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
        PeerStore verdict = new(temp.Path);
        verdict.Load(Own);
        new PeerStore(temp.Path).Change(Own, book => book.Add(Ann));
        List<PublicIdentity> seen = [];

        verdict.Change(Own, book =>
        {
            seen.AddRange(book.Peers);
            book.SetVerified(Ann.SigningKey, true);
        });

        Assert.Equal(new[] { Ann }, seen);
        Assert.True(new PeerStore(temp.Path).Load(Own).IsVerified(Ann.SigningKey));
    }

    // AC-12: on a folder that does not exist yet, Change creates it and the file.
    [Fact]
    public void ChangeOnAMissingFolderCreatesTheFile()
    {
        string folder = Path.Combine(temp.Path, "new");

        PeerBook book = new PeerStore(folder).Change(Own, current => current.Add(Ann));

        Assert.Equal(new[] { Ann }, book.Peers);
        Assert.Equal(new[] { Ann }, new PeerStore(folder).Load(Own).Peers);
    }

    // AC-12
    [Fact]
    public void ChangeThatThrowsLeavesTheFileUnchangedAndPassesTheExceptionThrough()
    {
        PeerStore store = new(temp.Path);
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

    // AC-12: eight stores, each adding its own peer at the same time, lose none.
    [Fact]
    public async Task StoresThatAddPeersAtTheSameTimeLoseNone()
    {
        PublicIdentity[] peers = Enumerable.Range(0, Writers)
            .Select(i => new PublicIdentity(
                "peer-" + i, Instances.Bytes((byte)(40 + (i * 10))), Instances.Bytes((byte)(45 + (i * 10)))))
            .ToArray();
        Exception?[] errors = new Exception?[Writers];
        using Barrier start = new(Writers);
        Thread[] threads = new Thread[Writers];
        for (int i = 0; i < Writers; i++)
        {
            int index = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    PeerStore store = new(temp.Path);
                    start.SignalAndWait(Waits.BackgroundWorkLimit);
                    store.Change(Own, book => book.Add(peers[index]));
                }
                catch (Exception error)
                {
                    errors[index] = error;
                }
            });
            threads[i].Start();
        }

        await Waits.Within(
            () =>
            {
                foreach (Thread thread in threads)
                {
                    thread.Join();
                }

                return Task.FromResult(true);
            },
            "the eight writers");

        Assert.All(errors, Assert.Null);
        PeerBook onDisk = new PeerStore(temp.Path).Load(Own);
        Assert.Equal(
            peers.Select(peer => peer.Name).Order(StringComparer.Ordinal),
            onDisk.Peers.Select(peer => peer.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
    }

    // AC-13
    [Fact]
    public void LoadIfChangedIsNullForTheBytesThisStoreLastLoadedOrSaved()
    {
        PeerStore store = new(temp.Path);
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
        PeerStore verdict = new(temp.Path);
        verdict.Load(Own);

        new PeerStore(temp.Path).Change(Own, book =>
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
        PeerStore verdict = new(temp.Path);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        long length = new FileInfo(file).Length;
        DateTime written = File.GetLastWriteTimeUtc(file);

        PeerBook other = new(Own);
        other.Add(new PublicIdentity("Amy", Ann.SigningKey, Ann.SealingKey));
        new PeerStore(temp.Path).Save(other);
        File.SetLastWriteTimeUtc(file, written);
        PeerBook? changed = verdict.LoadIfChanged(Own);

        Assert.Equal(length, new FileInfo(file).Length);
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.NotNull(changed);
        Assert.Equal("Amy", Assert.Single(changed.Peers).Name);
    }

    // AC-13: a file that went away is an empty book, once.
    [Fact]
    public void LoadIfChangedSeesAFileThatWentAway()
    {
        PeerStore verdict = new(temp.Path);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);

        File.Delete(Path.Combine(temp.Path, PeerStore.FileName));
        PeerBook? gone = verdict.LoadIfChanged(Own);
        PeerBook? unchanged = verdict.LoadIfChanged(Own);

        Assert.NotNull(gone);
        Assert.Empty(gone.Peers);
        Assert.Null(unchanged);
    }

    // AC-13: an invalid file throws as Load does, each time, and is never taken as known.
    [Fact]
    public void LoadIfChangedThrowsForAnInvalidFileAsLoadDoes()
    {
        PeerStore verdict = new(temp.Path);
        PeerBook book = new(Own);
        book.Add(Ann);
        verdict.Save(book);
        string file = Path.Combine(temp.Path, PeerStore.FileName);
        byte[] valid = File.ReadAllBytes(file);
        KeyStore.CreateOwnerOnly(file + ".bad", "{\"version\":2,\"peers\":[42]}"u8.ToArray());
        File.Move(file + ".bad", file, overwrite: true);

        IdentityException load = Assert.Throws<IdentityException>(() => new PeerStore(temp.Path).Load(Own));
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
        PeerStore verdict = new(temp.Path);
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

    private string[] Names()
    {
        return Directory.GetFileSystemEntries(temp.Path)
            .Select(entry => Path.GetFileName(entry))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
