using System.Text;
using System.Text.Json;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Data folders in the states the folder check tells apart, written file by file (linked into the desktop
/// tests).</summary>
internal static class ContactsFolder
{
    public static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));

    /// <summary>A contact with the name of <see cref="Ann"/> and other keys.</summary>
    public static readonly PublicIdentity OtherAnn = new("Ann", Instances.Bytes(31), Instances.Bytes(32));

    public static readonly PublicIdentity Bob = new("Bob", Instances.Bytes(21), Instances.Bytes(22));

    /// <summary>The name that <see cref="WithContacts"/> keeps of a removed contact.</summary>
    public const string RemovedName = "Cleo";

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    public static byte[] Empty(int version)
    {
        return Encoding.UTF8.GetBytes("{\"version\":" + version + ",\"peers\":[]}");
    }

    /// <summary>A file with two contacts of one name and Bob. From version 2 on, the first Ann has a mark that counts,
    /// Bob a mark of his signing key only (which does not count), and one removed name is kept.</summary>
    public static byte[] WithContacts(int version)
    {
        if (version == 1)
        {
            string[] cards = new[] { Ann, OtherAnn, Bob }.Select(peer => Json(PeerCard.Format(peer))).ToArray();
            return Encoding.UTF8.GetBytes("{\"version\":1,\"peers\":[" + string.Join(",", cards) + "]}");
        }

        string removed = "{\"id\":" + Json(ParticipantId.FromSigningKey(Instances.Bytes(51)).Value)
            + ",\"name\":" + Json(RemovedName) + "}";
        return Encoding.UTF8.GetBytes("{\"version\":" + version + ",\"peers\":["
            + Entry(Ann, Json(Fingerprint.Of(Ann))) + "," + Entry(OtherAnn, "null") + ","
            + Entry(Bob, Json("QxLs·M19q·AfDi")) + "],\"removed\":[" + removed + "]}");
    }

    /// <summary>Checks that <paramref name="book"/> holds everything of <see cref="WithContacts"/>.</summary>
    public static void AssertContacts(PeerBook book, int version)
    {
        Assert.Equal(new[] { Ann, OtherAnn, Bob }, book.Peers);
        Assert.Equal(version != 1, book.IsVerified(Ann.SigningKey));
        Assert.False(book.IsVerified(OtherAnn.SigningKey));
        Assert.False(book.IsVerified(Bob.SigningKey));
        string[] expected = version == 1 ? [] : [RemovedName];
        Assert.Equal(expected, book.Removed.Select(entry => entry.Name));
    }

    /// <summary>The number in the folder's <c>peers.json</c>.</summary>
    public static int VersionOf(string folder)
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(folder, PeerStore.FileName)));
        return document.RootElement.GetProperty("version").GetInt32();
    }

    /// <summary>Checks that the folder holds the contacts file of a first start: format 3 and nobody in it.</summary>
    public static void AssertNoContacts(string folder)
    {
        Assert.Equal(PeerStore.EmptyFile(), File.ReadAllBytes(Path.Combine(folder, PeerStore.FileName)));
        Assert.Equal(PeerStore.Version, VersionOf(folder));
    }

    /// <summary>Creates an owner-only folder, as the apps do.</summary>
    public static void Create(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }

        Directory.CreateDirectory(
            folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Writes an owner-only file, as every writer of the data folder does.</summary>
    public static void Put(string folder, string name, byte[] bytes)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static void PutKeys(string folder)
    {
        Put(folder, KeyStore.SigningFile, Instances.Bytes(61));
        Put(folder, KeyStore.SealingFile, Instances.Bytes(62));
    }

    public static void PutRequest(string folder, DecisionRequest request)
    {
        new RequestStore(folder).Save(
        [
            new StoredRequest
            {
                Record = request.ToRecord(),
                At = Now,
                Revision = 1,
                CommentIds = [],
                Answered = [],
                OwnVerdict = null,
                Deliveries = [],
                Reminded = null,
                Reopened = null,
            },
        ]);

        // The store's lock file is no part of the states below.
        File.Delete(Path.Combine(folder, IdentityLock.FileName));
    }

    /// <summary>A draft with a question only, as one that Context hands in.</summary>
    public static DecisionRequest DraftNamingNobody()
    {
        DecisionRequest request = new("request-1", Requests.Asker, new FakeTimeProvider(Now));
        request.SetQuestion("Which database?");
        return request;
    }

    public static DecisionRequest DraftNaming(bool decider, bool consulted)
    {
        DecisionRequest request = DraftNamingNobody();
        if (decider)
        {
            request.SetDeciders([Requests.Ann]);
        }

        if (consulted)
        {
            request.SetConsulted([Requests.Eve]);
        }

        return request;
    }

    public static DecisionRequest OpenRequest()
    {
        return Requests.Open(new FakeTimeProvider(Now), DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
    }

    private static string Entry(PublicIdentity peer, string verified)
    {
        return "{\"card\":" + Json(PeerCard.Format(peer)) + ",\"verified\":" + verified + "}";
    }

    private static string Json(string text)
    {
        return JsonSerializer.Serialize(text);
    }
}
