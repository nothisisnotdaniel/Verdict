using System.Runtime.Versioning;
using Verdict.Core.Identity;
using Verdict.Identity;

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
        PeerStore store = new(temp.Path);

        store.Save(book);
        PeerBook loaded = new PeerStore(temp.Path).Load(Own);

        Assert.Equal(book.Peers, loaded.Peers);
        Assert.Equal(Own, loaded.Own);
        Assert.Equal(new[] { "peers.json" }, Directory.GetFiles(temp.Path).Select(file => Path.GetFileName(file)));
    }

    [Fact]
    public void SaveReplacesTheEarlierFile()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        PeerStore store = new(temp.Path);
        store.Save(book);
        book.Add(Bob);

        store.Save(book);

        Assert.Equal(new[] { Ann, Bob }, store.Load(Own).Peers);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersJsonIs0600()
    {
        new PeerStore(temp.Path).Save(new PeerBook(Own));

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(temp.Path, "peers.json")));
    }

    [Fact]
    public void LoadWithoutAFileGivesAnEmptyBook()
    {
        Assert.Empty(new PeerStore(temp.Path).Load(Own).Peers);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"peers\":[]}")]
    [InlineData("{\"version\":1,\"peers\":[1]}")]
    [InlineData("{\"version\":1,\"peers\":[\"verdict-peer-v1.bad\"]}")]
    public void LoadRefusesAnInvalidFile(string text)
    {
        File.WriteAllText(Path.Combine(temp.Path, "peers.json"), text);

        Assert.Throws<IdentityException>(() => new PeerStore(temp.Path).Load(Own));
    }
}
