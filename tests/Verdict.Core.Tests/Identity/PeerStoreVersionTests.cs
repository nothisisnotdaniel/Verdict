using System.Runtime.Versioning;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 720 AC-4, AC-5: peers.json keeps each peer's Verified flag bound to its fingerprint (versions 2 and
/// 3); a version 1 file loads Unverified and is kept as peers.v1.json on the next save. Job 748 AC-5 to AC-7: that
/// fingerprint covers the card's signing key and sealing key.</summary>
public sealed class PeerStoreVersionTests : IDisposable
{
    private static readonly PublicIdentity Own = new("own", Instances.Bytes(1), Instances.Bytes(2));
    private static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));
    private static readonly PublicIdentity Bob = new("Bob", Instances.Bytes(21), Instances.Bytes(22));

    // Bob's verdict-fingerprint-v1 text (signing key only), as a build before job 748 stored it.
    private const string BobVersion1Fingerprint = "QxLs·M19q·AfDi";

    private readonly TempFolder temp = new();

    private string PeersPath => Path.Combine(temp.Path, PeerStore.FileName);

    private string CopyPath => Path.Combine(temp.Path, PeerStore.Version1FileName);

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void SaveWritesVersion3WithTheFingerprintOrNull()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        book.SetVerified(Bob.SigningKey, true);

        new PeerStore(temp.Path, convertOlder: true).Save(book);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(PeersPath));
        JsonElement root = document.RootElement;
        Assert.Equal(["version", "peers"], root.EnumerateObject().Select(property => property.Name));
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        JsonElement[] peers = root.GetProperty("peers").EnumerateArray().ToArray();
        Assert.Equal(2, peers.Length);
        Assert.Equal(["card", "verified"], peers[0].EnumerateObject().Select(property => property.Name));
        Assert.Equal(PeerCard.Format(Ann), peers[0].GetProperty("card").GetString());
        Assert.Equal(JsonValueKind.Null, peers[0].GetProperty("verified").ValueKind);
        Assert.Equal(PeerCard.Format(Bob), peers[1].GetProperty("card").GetString());
        Assert.Equal(
            Fingerprint.Of(Bob.SigningKey, Bob.SealingKey), peers[1].GetProperty("verified").GetString());
        Assert.Equal("7fpw·Rkxw·O4FE", peers[1].GetProperty("verified").GetString());
        Assert.False(File.Exists(CopyPath));
        Assert.True(new PeerStore(temp.Path, convertOlder: true).Load(Own).IsVerified(Bob.SigningKey));
    }

    // Job 748 AC-6: the stored fingerprint is right for the card, then only the card's sealing key is replaced (a
    // valid card with the same signing key and name, as a swap on the way or in the file would give).
    [Fact]
    public void ACardWhoseSealingKeyWasReplacedLoadsUnverified()
    {
        PublicIdentity cara = Instances.Keys(31).Identity("Cara");
        PublicIdentity swapped = new(cara.Name, cara.SigningKey, Instances.Keys(32).SealingKey);
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(cara);
        book.SetVerified(Ann.SigningKey, true);
        book.SetVerified(cara.SigningKey, true);
        PeerStore store = new(temp.Path, convertOlder: true);
        store.Save(book);
        Assert.True(store.Load(Own).IsVerified(cara.SigningKey));
        string saved = File.ReadAllText(PeersPath);
        string oldCard = JsonSerializer.Serialize(PeerCard.Format(cara));
        string newCard = JsonSerializer.Serialize(PeerCard.Format(swapped));
        Assert.NotEqual(oldCard, newCard);
        Assert.Contains(oldCard, saved, StringComparison.Ordinal);

        WriteOwnerOnly(PeersPath, saved.Replace(oldCard, newCard, StringComparison.Ordinal));
        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal(new[] { Ann, swapped }, loaded.Peers);
        Assert.Equal(swapped.SealingKey, loaded.Find(cara.SigningKey)!.SealingKey);
        Assert.False(loaded.IsVerified(cara.SigningKey));
        Assert.True(loaded.IsVerified(Ann.SigningKey));
    }

    // Job 748 AC-7: a flag from a build before job 748 proved the signing key only, so it does not count.
    [Fact]
    public void AFileOfAnOlderBuildLoadsUnverifiedAndTheNextSaveWritesNull()
    {
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":["
            + Entry(Ann, "null") + ","
            + Entry(Bob, JsonSerializer.Serialize(BobVersion1Fingerprint)) + "]}");
        byte[] version2 = File.ReadAllBytes(PeersPath);
        PeerStore store = new(temp.Path, convertOlder: true);

        PeerBook loaded = store.Load(Own);

        Assert.Equal(new[] { Ann, Bob }, loaded.Peers);
        Assert.False(loaded.IsVerified(Ann.SigningKey));
        Assert.False(loaded.IsVerified(Bob.SigningKey));

        store.Save(loaded);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(PeersPath));
        Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());
        JsonElement[] peers = document.RootElement.GetProperty("peers").EnumerateArray().ToArray();
        Assert.Equal(2, peers.Length);
        Assert.Equal(PeerCard.Format(Bob), peers[1].GetProperty("card").GetString());
        Assert.Equal(JsonValueKind.Null, peers[1].GetProperty("verified").ValueKind);
        Assert.False(File.Exists(CopyPath));
        Assert.Equal(version2, File.ReadAllBytes(Path.Combine(temp.Path, PeerStore.Version2FileName)));
        Assert.False(new PeerStore(temp.Path, convertOlder: true).Load(Own).IsVerified(Bob.SigningKey));
    }

    [Fact]
    public void LoadRoundTripsTheFlagsAlsoOfTwoPeersWithOneName()
    {
        PublicIdentity bob2 = new("Bob", Instances.Bytes(41), Instances.Bytes(42));
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        book.Add(bob2);
        book.SetVerified(Bob.SigningKey, true);
        book.SetVerified(bob2.SigningKey, true);
        PeerStore store = new(temp.Path, convertOlder: true);

        store.Save(book);
        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal(new[] { Ann, Bob, bob2 }, loaded.Peers);
        Assert.False(loaded.IsVerified(Ann.SigningKey));
        Assert.True(loaded.IsVerified(Bob.SigningKey));
        Assert.True(loaded.IsVerified(bob2.SigningKey));
    }

    [Theory]
    [InlineData("other")]
    [InlineData("")]
    [InlineData("m3Vv·Ectq·HZ3O")]
    [InlineData("Vl0s·KaYU·GacC")]
    public void AStoredFingerprintThatIsNotTheCardsLoadsUnverified(string stored)
    {
        string bobFingerprint = Fingerprint.Of(Bob);
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":["
            + Entry(Ann, JsonSerializer.Serialize(stored)) + ","
            + Entry(Bob, JsonSerializer.Serialize(bobFingerprint)) + "]}");

        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal(new[] { Ann, Bob }, loaded.Peers);
        Assert.False(loaded.IsVerified(Ann.SigningKey));
        Assert.True(loaded.IsVerified(Bob.SigningKey));
    }

    [Fact]
    public void AnotherPeersFingerprintLoadsUnverified()
    {
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":["
            + Entry(Ann, JsonSerializer.Serialize(Fingerprint.Of(Bob))) + "]}");

        Assert.False(new PeerStore(temp.Path, convertOlder: true).Load(Own).IsVerified(Ann.SigningKey));
    }

    public static TheoryData<string> BadEntries()
    {
        string card = JsonSerializer.Serialize(PeerCard.Format(Ann));
        return new TheoryData<string>
        {
            "{\"verified\":null}",
            "{\"card\":" + card + "}",
            "{\"card\":" + card + ",\"verified\":1}",
            "{\"card\":" + card + ",\"verified\":true}",
            "{\"card\":" + card + ",\"verified\":[]}",
            "{\"card\":" + card + ",\"verified\":{}}",
            "{\"card\":" + card + ",\"verified\":null,\"note\":\"x\"}",
            "{\"card\":" + card + ",\"card\":" + card + ",\"verified\":null}",
            "{\"card\":" + card + ",\"verified\":null,\"verified\":null}",
            "{\"card\":1,\"verified\":null}",
            "{\"card\":null,\"verified\":null}",
            card,
            "[" + card + "]",
            "null",
        };
    }

    [Theory]
    [MemberData(nameof(BadEntries))]
    public void AnyOtherEntryShapeIsRefusedAndTheFileStays(string entry)
    {
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":[" + entry + "]}");
        byte[] before = File.ReadAllBytes(PeersPath);

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.Equal("The peer file is not valid.", error.Message);
        Assert.Equal(before, File.ReadAllBytes(PeersPath));
        Assert.False(File.Exists(CopyPath));
    }

    // A duplicate peer (the same card twice) is refused by PeerBook.Add with its own fixed text, as in version 1;
    // the file stays.
    [Fact]
    public void ADuplicatePeerIsRefusedAndTheFileStays()
    {
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":[" + Entry(Ann, "null") + "," + Entry(Ann, "null") + "]}");
        byte[] before = File.ReadAllBytes(PeersPath);

        IdentityException error = Assert.Throws<IdentityException>(
            () => new PeerStore(temp.Path, convertOlder: true).Load(Own));

        Assert.Equal("A peer with this signing key is already added.", error.Message);
        Assert.Equal(before, File.ReadAllBytes(PeersPath));
    }

    [Fact]
    public void AVersion1FileLoadsWithEveryPeerUnverified()
    {
        WriteOwnerOnly(PeersPath, Version1(Ann, Bob));

        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);

        Assert.Equal(new[] { Ann, Bob }, loaded.Peers);
        Assert.False(loaded.IsVerified(Ann.SigningKey));
        Assert.False(loaded.IsVerified(Bob.SigningKey));
    }

    [Fact]
    public void TheNextSaveKeepsTheVersion1FileAsPeersV1JsonThenWritesVersion3()
    {
        WriteOwnerOnly(PeersPath, Version1(Ann, Bob));
        byte[] version1 = File.ReadAllBytes(PeersPath);
        PeerStore store = new(temp.Path, convertOlder: true);
        PeerBook book = store.Load(Own);
        book.SetVerified(Ann.SigningKey, true);

        store.Save(book);

        Assert.Equal(version1, File.ReadAllBytes(CopyPath));
        PeerBook loaded = store.Load(Own);
        Assert.Equal(new[] { Ann, Bob }, loaded.Peers);
        Assert.True(loaded.IsVerified(Ann.SigningKey));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(PeersPath));
        Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());

        loaded.SetVerified(Bob.SigningKey, true);
        store.Save(loaded);

        Assert.Equal(version1, File.ReadAllBytes(CopyPath));
    }

    [Fact]
    public void AnExistingPeersV1JsonIsNeverOverwritten()
    {
        WriteOwnerOnly(PeersPath, Version1(Ann, Bob));
        WriteOwnerOnly(CopyPath, "an older copy");
        byte[] before = File.ReadAllBytes(CopyPath);
        PeerStore store = new(temp.Path, convertOlder: true);

        store.Save(store.Load(Own));

        Assert.Equal(before, File.ReadAllBytes(CopyPath));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(PeersPath));
        Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void PeersV1JsonAndTheNewPeersJsonAre0600()
    {
        WriteOwnerOnly(PeersPath, Version1(Ann));
        PeerStore store = new(temp.Path, convertOlder: true);

        store.Save(store.Load(Own));

        UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(ownerOnly, File.GetUnixFileMode(CopyPath));
        Assert.Equal(ownerOnly, File.GetUnixFileMode(PeersPath));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AFileThatGrantsGroupAccessIsStillRefused()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        PeerStore store = new(temp.Path, convertOlder: true);
        store.Save(book);
        File.SetUnixFileMode(PeersPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        IdentityException error = Assert.Throws<IdentityException>(() => store.Load(Own));

        Assert.Equal("The peer file grants access to group or others.", error.Message);
    }

    private static string Entry(PublicIdentity peer, string verified)
    {
        return "{\"card\":" + JsonSerializer.Serialize(PeerCard.Format(peer)) + ",\"verified\":" + verified + "}";
    }

    private static string Version1(params PublicIdentity[] peers)
    {
        return "{\"version\":1,\"peers\":["
            + string.Join(",", peers.Select(peer => JsonSerializer.Serialize(PeerCard.Format(peer)))) + "]}";
    }

    private static void WriteOwnerOnly(string path, string text)
    {
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // Job 1164, AC-15: the kept names round-trip, with the id and the name only.
    [Fact]
    public void RemovedPeersRoundTripWithIdAndNameOnly()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);
        book.Remove(Ann.SigningKey);

        new PeerStore(temp.Path, convertOlder: true).Save(book);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(PeersPath));
        Assert.Equal(
            ["version", "peers", "removed"],
            document.RootElement.EnumerateObject().Select(property => property.Name));
        JsonElement entry = Assert.Single(document.RootElement.GetProperty("removed").EnumerateArray());
        Assert.Equal(["id", "name"], entry.EnumerateObject().Select(property => property.Name));
        Assert.Equal(ParticipantId.FromSigningKey(Ann.SigningKey).Value, entry.GetProperty("id").GetString());
        Assert.Equal("Ann", entry.GetProperty("name").GetString());
        PeerBook loaded = new PeerStore(temp.Path, convertOlder: true).Load(Own);
        Assert.Equal([Bob], loaded.Peers);
        RemovedPeer removed = Assert.Single(loaded.Removed);
        Assert.Equal("Ann", removed.Name);
        Assert.Equal(Ann.SigningKey, removed.SigningKey);
    }

    // A peers.json over the read limit is never written: the old file stays readable.
    [Fact]
    public void ASaveOverTheSizeLimitIsRefusedAndTheFileStays()
    {
        PeerBook book = new(Own);
        book.Add(Bob);
        new PeerStore(temp.Path, convertOlder: true).Save(book);
        byte[] before = File.ReadAllBytes(PeersPath);
        string name = new('a', PublicIdentity.MaxNameBytes);
        for (int index = 0; index < 6000; index++)
        {
            byte[] key = new byte[PublicIdentity.KeyBytes];
            BitConverter.TryWriteBytes(key, index + 1);
            book.RestoreRemoved(new RemovedPeer(key, name));
        }

        PeerStore store = new(temp.Path, convertOlder: true);
        store.Load(Own);
        IdentityException refused = Assert.Throws<IdentityException>(() => store.Save(book));

        Assert.Equal("The peer file is not valid.", refused.Message);
        Assert.Equal(before, File.ReadAllBytes(PeersPath));
    }

    // Job 1164, AC-15: {0} is the id of Ann, {1} the own one. Each malformed list is refused; the file stays.
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"x\"")]
    [InlineData("[1]")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("[{\"id\":\"{0}\"}]")]
    [InlineData("[{\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":1,\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":null}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":\"\"}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":\" \"}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":\"Ann\",\"more\":1}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":\"Ann\",\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":\"{0}=\",\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":\"AAAA\",\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":\"\",\"name\":\"Ann\"}]")]
    [InlineData("[{\"id\":\"{1}\",\"name\":\"Me\"}]")]
    [InlineData("[{\"id\":\"{0}\",\"name\":\"Ann\"},{\"id\":\"{0}\",\"name\":\"Ann 2\"}]")]
    [InlineData("[],\"removed\":[]")]
    public void AMalformedRemovedListIsRefusedAndTheFileStays(string removed)
    {
        string list = removed
            .Replace("{0}", ParticipantId.FromSigningKey(Ann.SigningKey).Value, StringComparison.Ordinal)
            .Replace("{1}", ParticipantId.FromSigningKey(Own.SigningKey).Value, StringComparison.Ordinal);
        WriteOwnerOnly(
            PeersPath, "{\"version\":2,\"peers\":[" + Entry(Bob, "null") + "],\"removed\":" + list + "}");
        byte[] before = File.ReadAllBytes(PeersPath);
        PeerStore store = new(temp.Path, convertOlder: true);

        Assert.Equal(
            "The peer file is not valid.", Assert.Throws<IdentityException>(() => store.Load(Own)).Message);
        Assert.Throws<IdentityException>(() => store.Change(Own, book => book.Add(Ann)));

        Assert.Equal(before, File.ReadAllBytes(PeersPath));
    }

    [Fact]
    public void ARemovedNameOver100BytesIsRefused()
    {
        string id = ParticipantId.FromSigningKey(Ann.SigningKey).Value;
        WriteOwnerOnly(PeersPath, "{\"version\":2,\"peers\":[],\"removed\":[{\"id\":\"" + id
            + "\",\"name\":\"" + new string('a', 101) + "\"}]}");

        Assert.Throws<IdentityException>(() => new PeerStore(temp.Path, convertOlder: true).Load(Own));
    }
}
