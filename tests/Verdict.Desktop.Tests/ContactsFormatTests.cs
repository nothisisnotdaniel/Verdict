using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1168: Verdict itself converts the contacts of an older version at its start, keeps the old file as a
/// copy, and makes a new folder ready (docs/identity.md).</summary>
public sealed class ContactsFormatTests : IDisposable
{
    private const string Crash = "The program ended here.";

    private readonly TempFolder root = new();
    private readonly CountingHandler handler = new();
    private readonly HttpClient http;

    public ContactsFormatTests()
    {
        http = new HttpClient(handler, disposeHandler: false);
    }

    private string Folder => Path.Combine(root.Path, "data");

    private string PeersPath => Path.Combine(Folder, PeerStore.FileName);

    public void Dispose()
    {
        http.Dispose();
        handler.Dispose();
        root.Dispose();
    }

    // AC-1, AC-9: every contact, the mark that counts and the removed name stay; the old file is the copy.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AStartConvertsAnOlderFileAndKeepsACopy(int version)
    {
        byte[] old = PutContacts(version);

        using (VerdictApp app = Open())
        {
            string[] verified = app.Peers.Where(peer => peer.Verified).Select(peer => peer.Id).ToArray();
            string[] expected = version == 1 ? [] : [ParticipantId.FromSigningKey(ContactsFolder.Ann.SigningKey).Value];
            Assert.Equal(3, app.Peers.Count);
            Assert.Equal(expected, verified);
        }

        ExpectConverted(version, old);
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(Solo.OwnerFile, File.GetUnixFileMode(CopyPath(version)));
            Assert.Equal(Solo.OwnerFile, File.GetUnixFileMode(PeersPath));
        }
    }

    // AC-9: a second start writes nothing to the contacts, and makes no copy of a format 3 file.
    [Fact]
    public void ASecondStartLeavesTheConvertedFileAlone()
    {
        PutContacts(2);
        Open().Dispose();
        string[] before = FolderSnapshot.Of(Folder);

        Open().Dispose();

        Assert.Equal(before, FolderSnapshot.Of(Folder));
    }

    // AC-9: an existing copy keeps its bytes, and the conversion still goes on.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnExistingCopyStaysAndTheFileIsConverted(int version)
    {
        PutContacts(version);
        byte[] earlier = ContactsFolder.Empty(version);
        ContactsFolder.Put(Folder, CopyName(version), earlier);

        Open().Dispose();

        ExpectConverted(version, earlier);
    }

    // AC-2: a program that ends before or after each write of the conversion loses nothing; the next start has every
    // contact.
    [Theory]
    [InlineData(1, PeerStore.Version1FileName, false)]
    [InlineData(1, PeerStore.Version1FileName, true)]
    [InlineData(1, PeerStore.FileName, false)]
    [InlineData(1, PeerStore.FileName, true)]
    [InlineData(2, PeerStore.Version2FileName, false)]
    [InlineData(2, PeerStore.Version2FileName, true)]
    [InlineData(2, PeerStore.FileName, false)]
    [InlineData(2, PeerStore.FileName, true)]
    public void AConversionThatBreaksOffLosesNothing(int version, string fileName, bool afterWrite)
    {
        byte[] old = PutContacts(version);
        PeerStore store = Store();
        if (afterWrite)
        {
            store.AfterWrite = EndAt(fileName);
        }
        else
        {
            store.BeforeWrite = EndAt(fileName);
        }

        Assert.Equal(Crash, Assert.Throws<InvalidOperationException>(() => Open(store)).Message);
        if (fileName != PeerStore.FileName || !afterWrite)
        {
            Assert.Equal(old, File.ReadAllBytes(PeersPath));
        }

        Open().Dispose();

        ExpectConverted(version, old);
    }

    // AC-2: another program adds a contact after this start has read the file and before it has the lock.
    [Fact]
    public async Task AContactAddedByASecondProgramDuringTheStartIsKept()
    {
        PutContacts(2);
        PublicIdentity own = OwnIdentity();
        PublicIdentity dora = new("Dora", Instances.Bytes(71), Instances.Bytes(72));
        PeerStore second = Store();
        PeerStore store = Store(TimeSpan.FromSeconds(60));
        Task<VerdictApp> start;
        using (PeerStore.PeerLock held = second.LockForChange(TimeSpan.Zero))
        {
            start = Task.Run(() => Open(store, TimeSpan.FromSeconds(60)));
            Waits.Until(() => store.LockBusyCount > 0, "the start to wait for the lock");
            second.Change(held, own, book => book.Add(dora));
        }

        using VerdictApp app = await Waits.Within(() => start, "the start");

        Assert.Equal(4, app.Peers.Count);
        PeerBook stored = Store().Load(own);
        Assert.Equal(new[] { "Ann", "Ann", "Bob", "Dora" }, stored.Peers.Select(peer => peer.Name));
        Assert.True(stored.IsVerified(ContactsFolder.Ann.SigningKey));
        Assert.Equal(3, ContactsFolder.VersionOf(Folder));
    }

    // AC-2, AC-12: two programs that start at once on an older folder, and on a new one, end with one identity and a
    // ready folder that holds every contact.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TwoProgramsThatStartAtOnceEndWithOneReadyFolder(int version)
    {
        byte[] old = version == 0 ? [] : PutContacts(version);
        using Barrier together = new(2);
        Task<string>[] starts = [Start(1), Start(2)];

        string[] ids = await Waits.Within(() => Task.WhenAll(starts), "both starts");

        Assert.Equal(ids[0], ids[1]);
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
        if (version == 0)
        {
            ContactsFolder.AssertNoContacts(Folder);
        }
        else
        {
            ExpectConverted(version, old);
        }

        using VerdictApp next = Open();
        Assert.Equal(ids[0], next.OwnId);

        Task<string> Start(byte seed)
        {
            return Task.Factory.StartNew(
                () =>
                {
                    together.SignalAndWait(Waits.BackgroundWorkLimit);
                    using VerdictApp app = Open(seed: seed);
                    return app.OwnId;
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    // AC-5
    [Fact]
    public void AStartOnANewFolderLeavesKeysAndAnEmptyFile()
    {
        using VerdictApp app = Open();

        ContactsFolder.AssertNoContacts(Folder);
        Assert.True(File.Exists(Path.Combine(Folder, KeyStore.SigningFile)));
        Assert.True(File.Exists(Path.Combine(Folder, KeyStore.SealingFile)));
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
        Assert.False(app.PeerFileUnreadable);
    }

    // AC-6: signs of earlier contacts and no contacts file: Verdict starts, writes no empty file, and the check still
    // says that the file is missing. The next contact change creates it.
    [Theory]
    [InlineData("copy 1")]
    [InlineData("copy 2")]
    [InlineData("request")]
    public void WithSignsOfEarlierContactsNoEmptyFileIsWritten(string sign)
    {
        ContactsFolder.Create(Folder);
        ContactsFolder.PutKeys(Folder);
        switch (sign)
        {
            case "copy 1":
                ContactsFolder.Put(Folder, PeerStore.Version1FileName, ContactsFolder.WithContacts(1));
                break;
            case "copy 2":
                ContactsFolder.Put(Folder, PeerStore.Version2FileName, ContactsFolder.WithContacts(2));
                break;
            default:
                ContactsFolder.PutRequest(Folder, ContactsFolder.OpenRequest());
                break;
        }

        using VerdictApp app = Open();

        Assert.False(File.Exists(PeersPath));
        Assert.Equal(FolderState.ContactsMissing, FolderCheck.Look(Folder));
        Assert.Null(app.AddPeer(PeerCard.Format(ContactsFolder.Ann)));
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
    }

    // AC-7: the folder is in use at the start; the next contact change, or the next start, converts.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFolderInUseAtTheStartIsConvertedLater(bool byAContact)
    {
        byte[] old = PutContacts(2);
        PeerStore store = Store(TimeSpan.Zero);
        VerdictApp app;
        using (IdentityLock.Acquire(
            Folder, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, null))
        {
            app = Open(store, TimeSpan.Zero);
        }

        using (app)
        {
            ExpectStartedUnconverted(app, old);
            if (byAContact)
            {
                AddDora(app, old);
                return;
            }
        }

        Open().Dispose();
        ExpectConverted(2, old);
    }

    // AC-7, AC-9: the disk refuses the copy, or the new file, at the start.
    [Theory]
    [InlineData(PeerStore.Version2FileName, true)]
    [InlineData(PeerStore.Version2FileName, false)]
    [InlineData(PeerStore.FileName, true)]
    [InlineData(PeerStore.FileName, false)]
    public void ADiskThatRefusesTheWriteAtTheStartLeavesTheOldFile(string fileName, bool byAContact)
    {
        byte[] old = PutContacts(2);
        PeerStore store = Store();
        BlockedWrites.Block(store, fileName);
        using (VerdictApp app = Open(store))
        {
            ExpectStartedUnconverted(app, old);
            Assert.Equal(fileName == PeerStore.FileName, File.Exists(CopyPath(2)));
            store.BeforeWrite = null;
            if (byAContact)
            {
                AddDora(app, old);
                return;
            }
        }

        Open().Dispose();
        ExpectConverted(2, old);
    }

    // AC-12: the contacts file comes before either key, and a first start that ends around any of the three writes is
    // finished by the next one, in Verdict and in a program that does not convert, with the keys already there.
    [Theory]
    [InlineData(PeerStore.FileName, false, true)]
    [InlineData(PeerStore.FileName, true, true)]
    [InlineData(KeyStore.SigningFile, false, true)]
    [InlineData(KeyStore.SigningFile, true, true)]
    [InlineData(KeyStore.SealingFile, false, true)]
    [InlineData(KeyStore.SealingFile, true, true)]
    [InlineData(PeerStore.FileName, false, false)]
    [InlineData(PeerStore.FileName, true, false)]
    [InlineData(KeyStore.SigningFile, false, false)]
    [InlineData(KeyStore.SigningFile, true, false)]
    [InlineData(KeyStore.SealingFile, false, false)]
    [InlineData(KeyStore.SealingFile, true, false)]
    public void AFirstStartThatBreaksOffIsFinishedByTheNext(string fileName, bool afterWrite, bool convertOlder)
    {
        KeyStore first = new(Instances.Curve, new FixedRandomSource(7));
        List<string> written = [];
        first.BeforeWrite = name =>
        {
            if (!afterWrite)
            {
                EndAt(fileName)(name);
            }
        };
        first.AfterWrite = name =>
        {
            written.Add(name);
            if (afterWrite)
            {
                EndAt(fileName)(name);
            }
        };
        Assert.Throws<InvalidOperationException>(() => first.LoadOrCreate(Folder));
        string[] order = [PeerStore.FileName, KeyStore.SigningFile, KeyStore.SealingFile];
        Assert.Equal(order.Take(written.Count), written);
        Assert.Equal(Array.IndexOf(order, fileName) + (afterWrite ? 1 : 0), written.Count);
        Dictionary<string, byte[]> kept = written.ToDictionary(
            name => name, name => File.ReadAllBytes(Path.Combine(Folder, name)));
        Assert.Equal(
            written.Count == order.Length ? FolderState.Ready : FolderState.NewFolder, FolderCheck.Look(Folder));

        using RequestService next = new(Options(seed: 8, convertOlder));

        Assert.All(kept, file => Assert.Equal(file.Value, File.ReadAllBytes(Path.Combine(Folder, file.Key))));
        ContactsFolder.AssertNoContacts(Folder);
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
    }

    // AC-12: with keys, no contacts file and no signs Verdict writes the empty file, as for the folder of an older
    // Verdict that never had a contact.
    [Fact]
    public void KeysWithoutAContactsFileGetTheEmptyFile()
    {
        ContactsFolder.Create(Folder);
        ContactsFolder.PutKeys(Folder);

        Open().Dispose();

        ContactsFolder.AssertNoContacts(Folder);
        Assert.Equal(Instances.Bytes(61), File.ReadAllBytes(Path.Combine(Folder, KeyStore.SigningFile)));
        Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
    }

    // AC-12: the empty file never replaces one that a program without the lock put there meanwhile.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFileThatAppearedMeanwhileIsNeverReplaced(bool withKeys)
    {
        ContactsFolder.Create(Folder);
        byte[] contacts = ContactsFolder.WithContacts(3);
        void Appear(string name)
        {
            if (name == PeerStore.FileName)
            {
                ContactsFolder.Put(Folder, name, contacts);
            }
        }

        if (withKeys)
        {
            ContactsFolder.PutKeys(Folder);
            PeerStore store = Store();
            store.BeforeWrite = Appear;
            using VerdictApp app = Open(store);
            Assert.Equal(3, app.Peers.Count);
        }
        else
        {
            KeyStore keys = new(Instances.Curve, new FixedRandomSource(7)) { BeforeWrite = Appear };
            keys.LoadOrCreate(Folder);
        }

        Assert.Equal(contacts, File.ReadAllBytes(PeersPath));
    }

    // AC-14
    [Theory]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(99, true)]
    public void ANewerFormatIsRefusedBeforeAnythingIsWritten(int version, bool withKeys)
    {
        ContactsFolder.Create(Folder);
        ContactsFolder.Put(Folder, PeerStore.FileName, ContactsFolder.Empty(version));
        if (withKeys)
        {
            ContactsFolder.PutKeys(Folder);
        }

        string[] before = FolderSnapshot.Of(Folder);

        Assert.Equal(PeerStore.Invalid, Assert.Throws<IdentityException>(() => Open()).Message);
        Assert.Equal(
            PeerStore.Invalid,
            Assert.Throws<IdentityException>(() => new RequestService(Options(1, convertOlder: false))).Message);

        Assert.Equal(before, FolderSnapshot.Of(Folder));
    }

    private byte[] PutContacts(int version)
    {
        ContactsFolder.Create(Folder);
        ContactsFolder.PutKeys(Folder);
        byte[] bytes = ContactsFolder.WithContacts(version);
        ContactsFolder.Put(Folder, PeerStore.FileName, bytes);
        return bytes;
    }

    private void ExpectConverted(int version, byte[] copy)
    {
        Assert.Equal(3, ContactsFolder.VersionOf(Folder));
        ContactsFolder.AssertContacts(new PeerStore(Folder).Load(OwnIdentity()), version);
        Assert.Equal(copy, File.ReadAllBytes(CopyPath(version)));
    }

    private void ExpectStartedUnconverted(VerdictApp app, byte[] old)
    {
        Assert.Equal(3, app.Peers.Count);
        Assert.Equal(old, File.ReadAllBytes(PeersPath));
    }

    private void AddDora(VerdictApp app, byte[] old)
    {
        Assert.Null(app.AddPeer(PeerCard.Format(new("Dora", Instances.Bytes(71), Instances.Bytes(72)))));
        Assert.Equal(3, ContactsFolder.VersionOf(Folder));
        Assert.Equal(old, File.ReadAllBytes(CopyPath(2)));
        PeerBook stored = new PeerStore(Folder).Load(OwnIdentity());
        Assert.Equal(new[] { "Ann", "Ann", "Bob", "Dora" }, stored.Peers.Select(peer => peer.Name));
        Assert.True(stored.IsVerified(ContactsFolder.Ann.SigningKey));
        Assert.Equal(ContactsFolder.RemovedName, Assert.Single(stored.Removed).Name);
    }

    private PublicIdentity OwnIdentity()
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(9)).LoadOrCreate(Folder).Identity("own");
    }

    private static string CopyName(int version)
    {
        return version == 1 ? PeerStore.Version1FileName : PeerStore.Version2FileName;
    }

    private string CopyPath(int version)
    {
        return Path.Combine(Folder, CopyName(version));
    }

    private static Action<string> EndAt(string fileName)
    {
        return name =>
        {
            if (name == fileName)
            {
                throw new InvalidOperationException(Crash);
            }
        };
    }

    private PeerStore Store(TimeSpan? lockWait = null)
    {
        return new PeerStore(
            Folder, NativeFile.EffectiveUser(), NativePlatform.Current, lockWait ?? IdentityLock.DefaultWait,
            convertOlder: true);
    }

    private VerdictApp Open(PeerStore? store = null, TimeSpan? startLockWait = null, byte seed = 1)
    {
        return new VerdictApp(new VerdictAppOptions
        {
            Folder = Folder,
            Time = Clock(),
            Random = new FixedRandomSource(seed),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            SystemCulture = TestCulture.English,
            PeerStore = store,
            InviteReplyLockWait = startLockWait ?? RequestService.InviteReplyLockWait,
        });
    }

    private RequestServiceOptions Options(byte seed, bool convertOlder)
    {
        return new RequestServiceOptions
        {
            Folder = Folder,
            Time = Clock(),
            Random = new FixedRandomSource(seed),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            Words = word => word,
            ConvertOlderContacts = convertOlder,
        };
    }

    private static FakeTimeProvider Clock()
    {
        FakeTimeProvider clock = new(Network.Start);
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        return clock;
    }
}
