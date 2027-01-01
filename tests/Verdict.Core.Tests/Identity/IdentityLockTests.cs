using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 745, AC-10 and AC-11: every write of a key file or peers.json holds <c>identity.lock</c> and goes
/// through a temp file with a random name; a held lock makes a write wait, then fail with a fixed text.</summary>
public sealed class IdentityLockTests : IDisposable
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly PublicIdentity Own = new("own", Instances.Bytes(1), Instances.Bytes(2));
    private static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        TempFolders.Delete(temp.Path);
    }

    // AC-10: the temp name is <file>.<32 hex digits>.tmp, different each time, and the file is created new.
    [Fact]
    public void TemporaryFileHasARandomNameOf16BytesAndHoldsTheBytes()
    {
        using IdentityLock held = Hold();

        string first = held.WriteTemporary("peers.json", [1, 2, 3]);
        string second = held.WriteTemporary("peers.json", [4]);

        Assert.NotEqual(first, second);
        foreach (string file in new[] { first, second })
        {
            string name = Path.GetFileName(file);
            Assert.Equal(temp.Path, Path.GetDirectoryName(file));
            Assert.True(IdentityLock.IsTemporaryOf("peers.json", name), name);
            Assert.Equal("peers.json.".Length + 32 + ".tmp".Length, name.Length);
            Assert.Matches("^peers\\.json\\.[0-9a-f]{32}\\.tmp$", name);
        }

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(first));
        Assert.Throws<IOException>(() => KeyStore.CreateOwnerOnly(first, [9]));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(first));
    }

    // AC-10
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void TemporaryFileAndLockFileAreOwnerOnly()
    {
        using IdentityLock held = Hold();

        string temporary = held.WriteTemporary("signing.key", new byte[32]);

        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(temporary));
        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(LockFile()));
    }

    [Theory]
    [InlineData("peers.json.0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("peers.json.0123456789ABCDEF0123456789abcdef.tmp", false)]
    [InlineData("peers.json.0123456789abcdef0123456789abcde.tmp", false)]
    [InlineData("peers.json.0123456789abcdef0123456789abcdef0.tmp", false)]
    [InlineData("peers.json.0123456789abcdef0123456789abcdeg.tmp", false)]
    [InlineData("peers.json.0123456789abcdef0123456789abcdef.new", false)]
    [InlineData("peers.json.new", false)]
    [InlineData("peers.json", false)]
    [InlineData("peers_json.0123456789abcdef0123456789abcdef.tmp", false)]
    [InlineData("other.json.0123456789abcdef0123456789abcdef.tmp", false)]
    public void TemporaryNamePatternIsExact(string name, bool expected)
    {
        Assert.Equal(expected, IdentityLock.IsTemporaryOf("peers.json", name));
    }

    // AC-10: after the creation of the keys, a save and a change the folder holds the files and the lock only.
    [Fact]
    public void WritesLeaveNoTempFileAndTheLockFileStays()
    {
        new KeyStore(Instances.Curve, new FixedRandomSource(7)).LoadOrCreate(temp.Path);
        PeerStore store = new(temp.Path, convertOlder: true);
        store.Save(new PeerBook(Own));
        Assert.Equal(new[] { "identity.lock", "peers.json", "sealing.key", "signing.key" }, Names());

        store.Change(Own, book => book.Add(Ann));
        store.Save(store.Load(Own));

        Assert.Equal(new[] { "identity.lock", "peers.json", "sealing.key", "signing.key" }, Names());
        Assert.Equal(0, new FileInfo(LockFile()).Length);
        Assert.Equal(Ann, Assert.Single(store.Load(Own).Peers));
    }

    // AC-10: a write that fails after its temp file was written removes it.
    [Fact]
    public void FailedWriteLeavesNoTempFile()
    {
        Directory.CreateDirectory(Path.Combine(temp.Path, "peers.json"));
        File.WriteAllText(Path.Combine(temp.Path, "peers.json", "inside"), "x");
        using IdentityLock held = Hold();

        Assert.ThrowsAny<Exception>(() => held.Write("peers.json", [1], overwrite: true));

        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
        Assert.True(File.Exists(Path.Combine(temp.Path, "peers.json", "inside")));
    }

    // AC-10: a key file that is already there is not replaced, and the temp file of the try is gone.
    [Fact]
    public void WriteWithoutOverwriteKeepsAnExistingFile()
    {
        File.WriteAllBytes(Path.Combine(temp.Path, "signing.key"), [5]);
        using IdentityLock held = Hold();

        Assert.Throws<IOException>(() => held.Write("signing.key", [6], overwrite: false));

        Assert.Equal(new byte[] { 5 }, File.ReadAllBytes(Path.Combine(temp.Path, "signing.key")));
        Assert.Equal(new[] { "identity.lock", "signing.key" }, Names());
    }

    // AC-10: the temp files a crash left (random names, and the .new of earlier versions) are removed by the next
    // write; nothing else is.
    [Fact]
    public void LeftoverTempFilesAreRemovedByTheNextWrite()
    {
        string hex = "0123456789abcdef0123456789abcdef";
        string[] leftovers =
        [
            "peers.json." + hex + ".tmp", "signing.key." + hex + ".tmp", "sealing.key." + hex + ".tmp",
            "peers.json.new", "signing.key.new", "sealing.key.new", "requests.json." + hex + ".tmp",
            "requests.json.new", "outbox.json." + hex + ".tmp", "commit.json." + hex + ".tmp",
            "invites.json." + hex + ".tmp",
        ];
        string[] others =
        [
            "notes.tmp", "peers.json.short.tmp", "notes.json." + hex + ".tmp", "notes.json.new",
            "peers.json." + hex + ".bak",
        ];
        foreach (string name in leftovers.Concat(others))
        {
            File.WriteAllBytes(Path.Combine(temp.Path, name), [1]);
        }

        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(temp.Path, convertOlder: true).Save(book);

        Assert.Equal(others.Concat(["identity.lock", "peers.json"]).Order(StringComparer.Ordinal), Names());
        Assert.Equal(Ann, Assert.Single(new PeerStore(temp.Path, convertOlder: true).Load(Own).Peers));
    }

    // AC-10: loading existing keys or peers takes no lock.
    [Fact]
    public void LoadingExistingKeysAndPeersTakesNoLock()
    {
        InstanceKeys created = new KeyStore(Instances.Curve, new FixedRandomSource(7)).LoadOrCreate(temp.Path);
        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(temp.Path, convertOlder: true).Save(book);
        using IdentityLock held = Hold();
        KeyStore keys = ZeroWaitKeys(8);
        PeerStore peers = ZeroWaitPeers();

        InstanceKeys loaded = keys.LoadOrCreate(temp.Path);
        PeerBook loadedBook = peers.Load(Own);
        PeerBook? again = peers.LoadIfChanged(Own);

        Assert.Equal(created.SigningKey, loaded.SigningKey);
        Assert.Equal(Ann, Assert.Single(loadedBook.Peers));
        Assert.Null(again);
        Assert.Equal(0, keys.LockBusyCount);
        Assert.Equal(0, peers.LockBusyCount);
    }

    // AC-10: a folder that was only ever read holds no lock file.
    [Fact]
    public void LoadingAnEmptyFolderCreatesNoLockFile()
    {
        PeerStore peers = new(temp.Path, convertOlder: true);

        Assert.Empty(peers.Load(Own).Peers);
        Assert.Null(peers.LoadIfChanged(Own));

        Assert.Empty(Names());
    }

    // AC-11: with the lock held and a wait limit of zero, each write fails with the fixed text and changes nothing.
    [Fact]
    public void WriteWhileTheLockIsHeldFailsWithTheFixedTextAndChangesNothing()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(temp.Path, convertOlder: true).Save(book);
        byte[] before = File.ReadAllBytes(Path.Combine(temp.Path, "peers.json"));
        using IdentityLock held = Hold();
        PeerStore peers = ZeroWaitPeers();
        KeyStore keys = ZeroWaitKeys(7);
        bool changeRan = false;

        IdentityException save = Assert.Throws<IdentityException>(() => peers.Save(new PeerBook(Own)));
        IdentityException change = Assert.Throws<IdentityException>(
            () => peers.Change(Own, _ => changeRan = true));
        IdentityException create = Assert.Throws<IdentityException>(() => keys.LoadOrCreate(temp.Path));

        Assert.Equal("The data folder is in use by another program.", save.Message);
        Assert.Equal(save.Message, change.Message);
        Assert.Equal(save.Message, create.Message);
        Assert.Equal(IdentityLock.InUse, save.Message);
        Assert.False(changeRan);
        Assert.Equal(2, peers.LockBusyCount);
        Assert.Equal(1, keys.LockBusyCount);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(temp.Path, "peers.json")));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
    }

    // AC-11: the wait limit is 10 s unless the internal constructor says otherwise.
    [Fact]
    public void DefaultWaitLimitIsTenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), IdentityLock.DefaultWait);
    }

    // AC-11: a second holder in the same process waits too; after the first lets go it gets the lock.
    [Fact]
    public void SecondHolderGetsTheLockOnlyAfterTheFirstLetsGo()
    {
        IdentityLock first = Hold();
        int busy = 0;

        IdentityException refused = Assert.Throws<IdentityException>(() => IdentityLock.Acquire(
            temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, () => busy++));
        first.Dispose();
        using IdentityLock second = Hold();

        Assert.Equal(IdentityLock.InUse, refused.Message);
        Assert.Equal(1, busy);
        Assert.True(File.Exists(LockFile()));
    }

    // AC-11: a write that waits succeeds when the holder lets go before the limit. The test waits for the state
    // "the writer found the lock held once", never for time.
    [Fact]
    public async Task WaitingWriteSucceedsWhenTheHolderLetsGo()
    {
        Directory.CreateDirectory(temp.Path);
        IdentityLock holder = Hold();
        PeerStore store = new(temp.Path, convertOlder: true);
        PeerBook book = new(Own);
        book.Add(Ann);
        Task<bool> writer;
        try
        {
            writer = Waits.Within(
                () =>
                {
                    store.Save(book);
                    return Task.FromResult(true);
                },
                "the save that waits for the lock");
            Waits.Until(() => store.LockBusyCount >= 1, "the writer to find the lock held");
            Assert.False(File.Exists(Path.Combine(temp.Path, "peers.json")));
        }
        finally
        {
            holder.Dispose();
        }

        Assert.True(await writer);
        Assert.Equal(Ann, Assert.Single(new PeerStore(temp.Path, convertOlder: true).Load(Own).Peers));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
    }

    // AC-11: a lock file that is a link is refused (to a file or to nothing), and nothing is written.
    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData(true)]
    [InlineData(false)]
    public void LockFileThatIsALinkIsRefusedAndNothingIsWritten(bool targetExists)
    {
        string outside = Path.Combine(temp.Path, "outside");
        string data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(data);
        string target = Path.Combine(outside, "target");
        if (targetExists)
        {
            File.WriteAllBytes(target, [1]);
        }

        File.CreateSymbolicLink(Path.Combine(data, "identity.lock"), target);

        IdentityException save = Assert.Throws<IdentityException>(
            () => new PeerStore(data, convertOlder: true).Save(new PeerBook(Own)));
        IdentityException change = Assert.Throws<IdentityException>(
            () => new PeerStore(data, convertOlder: true).Change(Own, book => book.Add(Ann)));
        IdentityException create = Assert.Throws<IdentityException>(
            () => new KeyStore(Instances.Curve, new FixedRandomSource(7)).LoadOrCreate(data));

        Assert.Equal("The lock file is a link.", save.Message);
        Assert.Equal(save.Message, change.Message);
        Assert.Equal(save.Message, create.Message);
        Assert.Equal(new[] { "identity.lock" }, Names(data));
        Assert.Equal(targetExists, File.Exists(target));
        Assert.Equal(targetExists ? ["target"] : [], Names(outside));
    }

    // AC-11
    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData(true)]
    [InlineData(false)]
    public void LockFileThatIsNotARegularFileIsRefused(bool fifo)
    {
        if (fifo)
        {
            SpecialFiles.MakeFifo(LockFile());
        }
        else
        {
            Directory.CreateDirectory(LockFile());
        }

        IdentityException save = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Save(new PeerBook(Own)));
        IdentityException create = Assert.Throws<IdentityException>(
            () => new KeyStore(Instances.Curve, new FixedRandomSource(7)).LoadOrCreate(temp.Path));

        Assert.Equal("The lock file is not a regular file.", save.Message);
        Assert.Equal(save.Message, create.Message);
        Assert.Equal(new[] { "identity.lock" }, Names());
    }

    // AC-11: the test cannot chown the file away, so it asks for another owner instead (checked on the handle).
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LockFileOwnedByAnotherUserIsRefused()
    {
        Hold().Dispose();
        uint other = NativeFile.EffectiveUser()!.Value + 1;

        IdentityException error = Assert.Throws<IdentityException>(
            () => IdentityLock.Acquire(temp.Path, other, NativePlatform.Current, TimeSpan.Zero, null));

        Assert.Equal("The lock file is owned by another user.", error.Message);
        Assert.Equal(new[] { "identity.lock" }, Names());
    }

    // AC-11: an unknown Unix flavour fails closed with a fixed text.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void UnknownPlatformIsRefusedWithAFixedText()
    {
        NativePlatform unknown = new(false, false, Architecture.X64);

        IdentityException error = Assert.Throws<IdentityException>(
            () => IdentityLock.Acquire(temp.Path, NativeFile.EffectiveUser(), unknown, TimeSpan.Zero, null));

        Assert.Equal("The lock file could not be checked.", error.Message);
    }

    // Job 888 AC-2, AC-6: on Windows the lock is the unshared open (NativeFile.TryOpenUnshared, no flock). A second
    // holder with a wait limit of zero is refused once; after the first lets go a new holder gets the lock.
    [WindowsFact]
    public void Windows_SecondHolderIsRefusedUntilTheFirstLetsGo()
    {
        IdentityLock first = Hold();
        int busy = 0;

        IdentityException refused = Assert.Throws<IdentityException>(() => IdentityLock.Acquire(
            temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, () => busy++));
        first.Dispose();
        using IdentityLock second = Hold();

        Assert.Equal(IdentityLock.InUse, refused.Message);
        Assert.Equal(1, busy);
    }

    // Job 888 AC-2, AC-6: the lock file is created empty, no one else can open it while it is held, and disposing
    // the holder leaves it in place.
    [WindowsFact]
    public void Windows_LockFileIsEmptyUnsharedWhileHeldAndStaysAfterDispose()
    {
        IdentityLock held = Hold();

        Assert.True(File.Exists(LockFile()));
        Assert.Equal(0, new FileInfo(LockFile()).Length);
        Assert.Throws<IOException>(() => File.OpenRead(LockFile()).Dispose());
        held.Dispose();

        Assert.True(File.Exists(LockFile()));
        Assert.Equal(0, new FileInfo(LockFile()).Length);
        Assert.Equal(new[] { "identity.lock" }, Names());
        using (FileStream reopened = File.OpenRead(LockFile()))
        {
            Assert.Equal(0, reopened.Length);
        }
    }

    // Job 888 AC-2, AC-6: a write while the lock is held fails with the fixed text and changes nothing.
    [WindowsFact]
    public void Windows_WriteWhileTheLockIsHeldFailsAndChangesNothing()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(temp.Path, convertOlder: true).Save(book);
        byte[] before = File.ReadAllBytes(Path.Combine(temp.Path, "peers.json"));
        PeerStore peers = ZeroWaitPeers();
        IdentityException save;
        using (IdentityLock held = Hold())
        {
            save = Assert.Throws<IdentityException>(() => peers.Save(new PeerBook(Own)));
        }

        Assert.Equal(IdentityLock.InUse, save.Message);
        Assert.Equal(1, peers.LockBusyCount);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(temp.Path, "peers.json")));
        Assert.Equal(new[] { "identity.lock", "peers.json" }, Names());
        Assert.Equal(Ann, Assert.Single(new PeerStore(temp.Path, convertOlder: true).Load(Own).Peers));
    }

    // Job 888 AC-2, AC-6: a lock file that is a link to a file is refused with the fixed text; nothing is written.
    [WindowsFact]
    public void Windows_LockFileThatIsALinkToAFileIsRefused()
    {
        AssertLinkedLockFileIsRefused(targetExists: true);
    }

    // Job 888 AC-2, AC-6: a lock file that is a link to nothing is refused too, and nothing is created behind it.
    [WindowsFact]
    public void Windows_LockFileThatIsALinkToNothingIsRefused()
    {
        AssertLinkedLockFileIsRefused(targetExists: false);
    }

    private void AssertLinkedLockFileIsRefused(bool targetExists)
    {
        string outside = Path.Combine(temp.Path, "outside");
        string data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(data);
        string target = Path.Combine(outside, "target");
        if (targetExists)
        {
            File.WriteAllBytes(target, [1]);
        }

        // Needs the symlink privilege: on a Windows developer machine, turn on Developer Mode (the CI runner has it).
        File.CreateSymbolicLink(Path.Combine(data, IdentityLock.FileName), target);

        IdentityException acquire = Assert.Throws<IdentityException>(() => IdentityLock.Acquire(
            data, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, null));
        IdentityException save = Assert.Throws<IdentityException>(
            () => new PeerStore(data, convertOlder: true).Save(new PeerBook(Own)));

        Assert.Equal("The lock file is a link.", acquire.Message);
        Assert.Equal(acquire.Message, save.Message);
        Assert.Equal(new[] { "identity.lock" }, Names(data));
        Assert.Equal(targetExists ? ["target"] : [], Names(outside));
        if (targetExists)
        {
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(target));
        }
    }

    private IdentityLock Hold()
    {
        return IdentityLock.Acquire(
            temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, null);
    }

    private PeerStore ZeroWaitPeers()
    {
        return new PeerStore(
            temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, convertOlder: true);
    }

    private static KeyStore ZeroWaitKeys(byte seed)
    {
        return new KeyStore(
            Instances.Curve, new FixedRandomSource(seed), NativeFile.EffectiveUser(), NativePlatform.Current,
            TimeSpan.Zero);
    }

    private string LockFile()
    {
        return Path.Combine(temp.Path, IdentityLock.FileName);
    }

    private string[] Names()
    {
        return Names(temp.Path);
    }

    private static string[] Names(string folder)
    {
        return Directory.GetFileSystemEntries(folder)
            .Select(entry => Path.GetFileName(entry))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
