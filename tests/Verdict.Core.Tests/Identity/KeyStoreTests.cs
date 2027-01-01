using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-1, AC-2: key files are created owner-only, loaded again unchanged, and refused when they are too
/// open or the wrong size.</summary>
public sealed class KeyStoreTests : IDisposable
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void LoadOrCreateWritesTwoRandomKeysAndLoadsTheSameKeysAgain()
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        InstanceKeys first = store.LoadOrCreate(temp.Path);
        InstanceKeys second = new KeyStore(Instances.Curve, new FixedRandomSource(8)).LoadOrCreate(temp.Path);

        byte[] signing = File.ReadAllBytes(Path.Combine(temp.Path, "signing.key"));
        byte[] sealing = File.ReadAllBytes(Path.Combine(temp.Path, "sealing.key"));
        FixedRandomSource expected = new(7);
        Assert.Equal(expected.GetBytes(32), signing);
        Assert.Equal(expected.GetBytes(32), sealing);
        Assert.Equal(Instances.Curve.SigningPublicKey(signing), first.SigningKey);
        Assert.Equal(Instances.Curve.SealingPublicKey(sealing), first.SealingKey);
        Assert.Equal(first.SigningKey, second.SigningKey);
        Assert.Equal(first.SealingKey, second.SealingKey);
        string[] files = Directory.GetFiles(temp.Path).Select(file => Path.GetFileName(file)).Order().ToArray();
        Assert.Equal(new[] { "identity.lock", "peers.json", "sealing.key", "signing.key" }, files);
    }

    // Job 745 AC-9: eight stores that create the keys of one empty folder at the same time all return the same
    // identity, the one on disk, and leave no temp file.
    [Fact]
    public async Task StoresThatCreateTheKeysAtTheSameTimeAllReturnTheIdentityOnDisk()
    {
        const int Starters = 8;
        string folder = Path.Combine(temp.Path, "shared");
        InstanceKeys?[] results = new InstanceKeys?[Starters];
        Exception?[] errors = new Exception?[Starters];
        using Barrier start = new(Starters);
        Thread[] threads = new Thread[Starters];
        for (int i = 0; i < Starters; i++)
        {
            int index = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    KeyStore store = new(Instances.Curve, new FixedRandomSource((byte)(index + 1)));
                    start.SignalAndWait(Waits.BackgroundWorkLimit);
                    results[index] = store.LoadOrCreate(folder);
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
            "the eight starters");

        Assert.All(errors, Assert.Null);
        byte[] signing = File.ReadAllBytes(Path.Combine(folder, "signing.key"));
        byte[] sealing = File.ReadAllBytes(Path.Combine(folder, "sealing.key"));
        byte[] signingKey = Instances.Curve.SigningPublicKey(signing);
        byte[] sealingKey = Instances.Curve.SealingPublicKey(sealing);
        foreach (InstanceKeys? keys in results)
        {
            Assert.NotNull(keys);
            Assert.Equal(signingKey, keys.SigningKey);
            Assert.Equal(sealingKey, keys.SealingKey);
        }

        string[] files = Directory.GetFileSystemEntries(folder)
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "identity.lock", "peers.json", "sealing.key", "signing.key" }, files);
    }

    [Fact]
    public void RealRandomKeysDifferPerFolder()
    {
        KeyStore store = new(Instances.Curve, new SystemRandomSource());
        string other = Path.Combine(temp.Path, "other");

        InstanceKeys one = store.LoadOrCreate(Path.Combine(temp.Path, "one"));
        InstanceKeys two = store.LoadOrCreate(other);

        Assert.NotEqual(one.SigningKey, two.SigningKey);
        Assert.NotEqual(one.SealingKey, two.SealingKey);
        Assert.NotEqual(one.SigningKey, one.SealingKey);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void FolderIs0700AndKeyFilesAre0600()
    {
        File.SetUnixFileMode(temp.Path, OwnerReadWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
            | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        string missing = Path.Combine(temp.Path, "missing");
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        store.LoadOrCreate(temp.Path);
        store.LoadOrCreate(missing);

        UnixFileMode folderMode = OwnerReadWrite | UnixFileMode.UserExecute;
        foreach (string folder in new[] { temp.Path, missing })
        {
            Assert.Equal(folderMode, File.GetUnixFileMode(folder));
            Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(Path.Combine(folder, "signing.key")));
            Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(Path.Combine(folder, "sealing.key")));
            Assert.False(File.Exists(Path.Combine(folder, "signing.key.new")));
        }
    }

    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData("signing.key", UnixFileMode.GroupRead)]
    [InlineData("signing.key", UnixFileMode.OtherRead)]
    [InlineData("sealing.key", UnixFileMode.GroupWrite)]
    [InlineData("sealing.key", UnixFileMode.OtherExecute)]
    public void KeyFileThatGrantsGroupOrOtherAccessIsRefusedAndLeftUnchanged(string file, UnixFileMode extra)
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));
        store.LoadOrCreate(temp.Path);
        string path = Path.Combine(temp.Path, file);
        File.SetUnixFileMode(path, OwnerReadWrite | extra);
        byte[] before = File.ReadAllBytes(path);

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("A key file grants access to group or others.", error.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(OwnerReadWrite | extra, File.GetUnixFileMode(path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void KeyFileMade0644IsRefused()
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));
        store.LoadOrCreate(temp.Path);
        string path = Path.Combine(temp.Path, "signing.key");
        File.SetUnixFileMode(path, OwnerReadWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        byte[] before = File.ReadAllBytes(path);

        Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("signing.key", 0)]
    [InlineData("signing.key", 31)]
    [InlineData("sealing.key", 33)]
    [InlineData("sealing.key", 64)]
    public void KeyFileThatIsNot32BytesIsRefusedAndLeftUnchanged(string file, int length)
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));
        store.LoadOrCreate(temp.Path);
        string path = Path.Combine(temp.Path, file);
        File.WriteAllBytes(path, Instances.Bytes(9, length));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerReadWrite);
        }

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("A key file does not have 32 bytes.", error.Message);
        Assert.Equal(Instances.Bytes(9, length), File.ReadAllBytes(path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void KeyFileThatIsALinkIsRefused()
    {
        string target = Path.Combine(temp.Path, "elsewhere.key");
        File.WriteAllBytes(target, Instances.Bytes(1));
        File.SetUnixFileMode(target, OwnerReadWrite);
        File.CreateSymbolicLink(Path.Combine(temp.Path, "signing.key"), target);
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("A key file is a link.", error.Message);
        Assert.Equal(Instances.Bytes(1), File.ReadAllBytes(target));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void KeyFileThatIsAFifoIsRefusedWithoutBlocking()
    {
        SpecialFiles.MakeFifo(Path.Combine(temp.Path, "sealing.key"));
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("A key file is not a regular file.", error.Message);
    }

    [Fact]
    public void KeyFileThatIsAFolderIsRefused()
    {
        Directory.CreateDirectory(Path.Combine(temp.Path, "signing.key"));
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("A key file is not a regular file.", error.Message);
        Assert.True(Directory.Exists(Path.Combine(temp.Path, "signing.key")));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void KeyFileOwnedByAnotherUserIsRefusedAndLeftUnchanged()
    {
        string path = Path.Combine(temp.Path, "signing.key");
        File.WriteAllBytes(path, Instances.Bytes(1));
        File.SetUnixFileMode(path, OwnerReadWrite);

        // The test cannot chown the file away, so it asks for another owner instead.
        IdentityException error = Assert.Throws<IdentityException>(() => OwnerOnlyFile.Read(
            path, "A key file", 32, 32, "A key file does not have 32 bytes.", AnotherUser(), NativePlatform.Current));

        Assert.Equal("A key file is owned by another user.", error.Message);
        Assert.Equal(Instances.Bytes(1), File.ReadAllBytes(path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void KeyFileOfTheOwnUserIsRead()
    {
        string path = Path.Combine(temp.Path, "signing.key");
        File.WriteAllBytes(path, Instances.Bytes(1));
        File.SetUnixFileMode(path, OwnerReadWrite);

        byte[] bytes = OwnerOnlyFile.Read(
            path, "A key file", 32, 32, "A key file does not have 32 bytes.", NativeFile.EffectiveUser(),
            NativePlatform.Current);

        Assert.Equal(Instances.Bytes(1), bytes);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void DataFolderOwnedByAnotherUserIsRefusedAndGetsNoKey()
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7), AnotherUser(), NativePlatform.Current);

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));

        Assert.Equal("The data folder is owned by another user.", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void DataFolderThatIsALinkIsRefusedAndGetsNoKey()
    {
        string target = Path.Combine(temp.Path, "real");
        Directory.CreateDirectory(target);
        File.SetUnixFileMode(target, OwnerReadWrite | UnixFileMode.UserExecute);
        string link = Path.Combine(temp.Path, "data");
        Directory.CreateSymbolicLink(link, target);
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(link));

        Assert.Equal("The data folder is a link.", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void DataFolderThatIsAFileIsRefused()
    {
        string path = Path.Combine(temp.Path, "data");
        File.WriteAllBytes(path, [1]);
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        IdentityException error = Assert.Throws<IdentityException>(() => store.LoadOrCreate(path));

        Assert.Equal("The data folder is not a folder.", error.Message);
        Assert.Equal([1], File.ReadAllBytes(path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void MissingDataFolderIsCreated0700()
    {
        string folder = Path.Combine(temp.Path, "new");
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));

        store.LoadOrCreate(folder);

        Assert.Equal(OwnerReadWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
    }

    /// <summary>Linux arm32, and a FreeBSD-like system that is neither macOS nor Linux: no flags or stat layout.
    /// </summary>
    public static TheoryData<bool, Architecture> UnknownPlatforms => new()
    {
        { true, Architecture.Arm },
        { false, Architecture.X64 },
    };

    [UnixTheory]
    [MemberData(nameof(UnknownPlatforms))]
    public void UnknownPlatformFailsClosedWithAFixedIdentityException(bool isLinux, Architecture architecture)
    {
        NativePlatform unknown = new(false, isLinux, architecture);
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7), NativeFile.EffectiveUser(), unknown);
        string path = Path.Combine(temp.Path, "signing.key");
        File.WriteAllBytes(path, Instances.Bytes(1));

        IdentityException folder = Assert.Throws<IdentityException>(() => store.LoadOrCreate(temp.Path));
        IdentityException file = Assert.Throws<IdentityException>(() => OwnerOnlyFile.Read(
            path, "A key file", 32, 32, "A key file does not have 32 bytes.", NativeFile.EffectiveUser(), unknown));
        PeerStore peerStore = new(temp.Path, NativeFile.EffectiveUser(), unknown);
        IdentityException peers = Assert.Throws<IdentityException>(
            () => peerStore.Load(Instances.Keys(1).Identity("own")));

        Assert.Equal("The data folder could not be checked.", folder.Message);
        Assert.Equal("A key file could not be checked.", file.Message);
        Assert.Equal("The data folder could not be checked.", peers.Message);
        Assert.Equal([path], Directory.GetFileSystemEntries(temp.Path));
    }

    private static uint AnotherUser()
    {
        return NativeFile.EffectiveUser()!.Value + 1;
    }
}
