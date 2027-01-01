using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-6: the peer book refuses the own key and duplicate keys; the peer store keeps it in
/// peers.json.</summary>
public sealed class PeerBookTests : IDisposable
{
    private static readonly PublicIdentity Own = new("own", Instances.Bytes(1), Instances.Bytes(2));
    private static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));
    private static readonly PublicIdentity Bob = new("Bob", Instances.Bytes(21), Instances.Bytes(22));

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    public static TheoryData<PublicIdentity, string> Refusals()
    {
        return new TheoryData<PublicIdentity, string>
        {
            { new PublicIdentity("me again", Own.SigningKey, Instances.Bytes(31)),
                "A peer cannot use this instance's own key." },
            { new PublicIdentity("me again", Instances.Bytes(31), Own.SealingKey),
                "A peer cannot use this instance's own key." },
            { new PublicIdentity("Ann 2", Ann.SigningKey, Instances.Bytes(31)),
                "A peer with this signing key is already added." },
            { new PublicIdentity("Ann", Ann.SigningKey, Ann.SealingKey),
                "A peer with this signing key is already added." },
            { new PublicIdentity("Not Bob", Instances.Bytes(31), Bob.SealingKey),
                "A peer with this sealing key is already added." },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void AddRefusesTheOwnKeyAndKnownKeysAndLeavesTheBookUnchanged(PublicIdentity peer, string message)
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);

        IdentityException error = Assert.Throws<IdentityException>(() => book.Add(peer));

        Assert.Equal(message, error.Message);
        Assert.Equal(new[] { Ann, Bob }, book.Peers);
    }

    // Job 720 AC-2: a new peer is Unverified; SetVerified sets and clears the flag.
    [Fact]
    public void ANewPeerIsUnverifiedAndSetVerifiedSetsAndClearsTheFlag()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);

        Assert.False(book.IsVerified(Ann.SigningKey));
        book.SetVerified(Ann.SigningKey, true);
        Assert.True(book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(Bob.SigningKey));
        book.SetVerified(Ann.SigningKey, false);
        Assert.False(book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(Own.SigningKey));
    }

    // Job 720 AC-2: an unknown key (also the own one) is refused and nothing changes.
    [Fact]
    public void SetVerifiedRefusesAnUnknownKey()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.SetVerified(Ann.SigningKey, true);

        IdentityException unknown = Assert.Throws<IdentityException>(
            () => book.SetVerified(Instances.Bytes(99), true));
        IdentityException own = Assert.Throws<IdentityException>(() => book.SetVerified(Own.SigningKey, true));

        Assert.Equal("The peer is not known.", unknown.Message);
        Assert.Equal("The peer is not known.", own.Message);
        Assert.True(book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(Own.SigningKey));
        Assert.Equal(new[] { Ann }, book.Peers);
    }

    // Job 720 AC-3: a card with a known peer's name and other keys is added Unverified and clears that name's flags.
    [Fact]
    public void AddOfASameNameCardClearsTheFlagOfEveryPeerWithThatName()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        PublicIdentity bob2 = new("Bob", Instances.Bytes(41), Instances.Bytes(42));
        book.Add(bob2);
        book.SetVerified(Ann.SigningKey, true);
        book.SetVerified(Bob.SigningKey, true);
        book.SetVerified(bob2.SigningKey, true);
        PublicIdentity bob3 = new("Bob", Instances.Bytes(51), Instances.Bytes(52));
        PublicIdentity bobLower = new("bob", Instances.Bytes(61), Instances.Bytes(62));

        book.Add(bob3);
        book.Add(bobLower);

        Assert.True(book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(Bob.SigningKey));
        Assert.False(book.IsVerified(bob2.SigningKey));
        Assert.False(book.IsVerified(bob3.SigningKey));
        Assert.False(book.IsVerified(bobLower.SigningKey));
        Assert.Equal(new[] { Ann, Bob, bob2, bob3, bobLower }, book.Peers);
    }

    // Job 720 AC-3: the existing refusals are unchanged and leave every flag as it was.
    [Theory]
    [MemberData(nameof(Refusals))]
    public void ARefusedAddKeepsEveryFlag(PublicIdentity peer, string message)
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        book.SetVerified(Ann.SigningKey, true);

        IdentityException error = Assert.Throws<IdentityException>(() => book.Add(peer));

        Assert.Equal(message, error.Message);
        Assert.True(book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(Bob.SigningKey));
        Assert.Equal(new[] { Ann, Bob }, book.Peers);
    }

    [Fact]
    public void FindReturnsThePeerWithTheSigningKey()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);

        Assert.Same(book.Peers[1], book.Find(Bob.SigningKey));
        Assert.Null(book.Find(Own.SigningKey));
        Assert.Null(book.Find(Bob.SealingKey));
    }

    [Fact]
    public void StoreWritesPeersJsonAndReadsTheBookBackEqual()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(new PublicIdentity("Bob \"the\" 🙂", Bob.SigningKey, Bob.SealingKey));
        PeerStore store = new(temp.Path, convertOlder: true);

        store.Save(book);
        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal(book.Peers, loaded.Peers);
        Assert.Equal(Own, loaded.Own);
        Assert.Equal(
            new[] { "identity.lock", "peers.json" },
            Directory.GetFiles(temp.Path).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SaveReplacesTheEarlierFile()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        PeerStore store = new(temp.Path, convertOlder: true);
        store.Save(book);
        book.Add(Bob);

        store.Save(book);

        Assert.Equal(new[] { Ann, Bob }, store.Load(Own).Peers);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersJsonIs0600()
    {
        new PeerStore(temp.Path, convertOlder: true).Save(new PeerBook(Own));

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(temp.Path, "peers.json")));
    }

    [Fact]
    public void LoadWithoutAFileGivesAnEmptyBook()
    {
        Assert.Empty(new PeerStore(temp.Path, convertOlder: true).Load(Own).Peers);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":4,\"peers\":[]}")]
    [InlineData("{\"version\":1,\"peers\":[1]}")]
    [InlineData("{\"version\":1,\"peers\":[\"verdict-peer-v1.bad\"]}")]
    public void LoadRefusesAnInvalidFile(string text)
    {
        string path = Path.Combine(temp.Path, "peers.json");
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.NotEqual("The peer file grants access to group or others.", error.Message);
    }

    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData(UnixFileMode.GroupRead | UnixFileMode.OtherRead)]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    public void PeersJsonThatGrantsGroupOrOtherAccessIsRefused(UnixFileMode extra)
    {
        PeerStore store = new(temp.Path, convertOlder: true);
        PeerBook book = new(Own);
        book.Add(Ann);
        store.Save(book);
        string path = Path.Combine(temp.Path, "peers.json");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | extra);
        byte[] before = File.ReadAllBytes(path);

        IdentityException error = Assert.Throws<IdentityException>(() => store.Load(Own));

        Assert.Equal("The peer file grants access to group or others.", error.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LoadNarrowsTheDataFolderTo0700()
    {
        File.SetUnixFileMode(temp.Path, (UnixFileMode)0b111_101_101);

        new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(temp.Path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersJsonThatIsALinkIsRefused()
    {
        string other = Path.Combine(temp.Path, "other");
        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(other, convertOlder: true).Save(book);
        File.CreateSymbolicLink(Path.Combine(temp.Path, "peers.json"), Path.Combine(other, "peers.json"));

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.Equal("The peer file is a link.", error.Message);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersJsonThatIsAFifoIsRefusedWithoutBlocking()
    {
        SpecialFiles.MakeFifo(Path.Combine(temp.Path, "peers.json"));

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.Equal("The peer file is not a regular file.", error.Message);
    }

    [Fact]
    public void PeersJsonThatIsAFolderIsRefused()
    {
        Directory.CreateDirectory(Path.Combine(temp.Path, "peers.json"));

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.Equal("The peer file is not a regular file.", error.Message);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersJsonOwnedByAnotherUserIsRefused()
    {
        new PeerStore(temp.Path, convertOlder: true).Save(new PeerBook(Own));
        string path = Path.Combine(temp.Path, "peers.json");

        // The test cannot chown the file away, so it asks for another owner instead.
        IdentityException error = Assert.Throws<IdentityException>(() => OwnerOnlyFile.Read(
            path, "The peer file", 1, 1024, "The peer file is not valid.", NativeFile.EffectiveUser()!.Value + 1,
            NativePlatform.Current));

        Assert.Equal("The peer file is owned by another user.", error.Message);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LoadAndSaveRefuseADataFolderOwnedByAnotherUser()
    {
        PeerStore store = new(temp.Path, NativeFile.EffectiveUser()!.Value + 1, NativePlatform.Current);

        IdentityException load = Assert.Throws<IdentityException>(() => store.Load(Own));
        IdentityException save = Assert.Throws<IdentityException>(() => store.Save(new PeerBook(Own)));

        Assert.Equal("The data folder is owned by another user.", load.Message);
        Assert.Equal("The data folder is owned by another user.", save.Message);
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LoadAndSaveRefuseADataFolderThatIsALink()
    {
        string target = Path.Combine(temp.Path, "real");
        PeerBook book = new(Own);
        book.Add(Ann);
        new PeerStore(target, convertOlder: true).Save(book);
        byte[] before = File.ReadAllBytes(Path.Combine(target, "peers.json"));
        string link = Path.Combine(temp.Path, "data");
        Directory.CreateSymbolicLink(link, target);
        PeerStore store = new(link, convertOlder: true);

        IdentityException load = Assert.Throws<IdentityException>(() => store.Load(Own));
        IdentityException save = Assert.Throws<IdentityException>(() => store.Save(new PeerBook(Own)));

        Assert.Equal("The data folder is a link.", load.Message);
        Assert.Equal("The data folder is a link.", save.Message);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(target, "peers.json")));
    }

    // Job 1164, AC-11, AC-15: a removed peer is gone from every lookup that opens or seals a message; only its key and
    // last name stay, and adding it again gives an Unverified peer.
    [Fact]
    public void RemoveKeepsOnlyTheKeyAndTheName()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        book.SetVerified(Ann.SigningKey, true);

        book.Remove(Ann.SigningKey);

        Assert.Equal([Bob], book.Peers);
        Assert.Null(book.Find(Ann.SigningKey));
        Assert.False(book.IsVerified(Ann.SigningKey));
        RemovedPeer entry = Assert.Single(book.Removed);
        Assert.Equal("Ann", entry.Name);
        Assert.Equal(Ann.SigningKey, entry.SigningKey);

        PublicIdentity anna = new("Anna", Ann.SigningKey, Ann.SealingKey);
        book.Add(anna);

        Assert.Equal([Bob, anna], book.Peers);
        Assert.False(book.IsVerified(Ann.SigningKey));
        Assert.Equal("Ann", Assert.Single(book.Removed).Name);

        book.Remove(Ann.SigningKey);

        Assert.Equal("Anna", Assert.Single(book.Removed).Name);
    }

    [Fact]
    public void RemoveRefusesAnUnknownKeyAndTheOwnOne()
    {
        PeerBook book = new(Own);
        book.Add(Ann);

        foreach (byte[] key in new[] { Own.SigningKey, Bob.SigningKey })
        {
            IdentityException error = Assert.Throws<IdentityException>(() => book.Remove(key));
            Assert.Equal("The peer is not known.", error.Message);
        }

        Assert.Equal([Ann], book.Peers);
        Assert.Empty(book.Removed);
    }
}
