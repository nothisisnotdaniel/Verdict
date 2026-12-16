using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Verdict.Relay.Tests;

/// <summary>Job 712: the per-client share (<c>ClientMaxBytes</c>), the unclaimed pool (<c>UnclaimedMaxBytes</c>,
/// <c>UnclaimedRetentionDays</c>), claims by signed requests, and the check order of a post.</summary>
public sealed class AvailabilityTests
{
    private const string Client1 = "203.0.113.1";
    private const string Client2 = "203.0.113.2";
    private const string Client3 = "203.0.113.3";
    private const string Client4 = "203.0.113.4";

    // AC-0: body size before MaxTotalBytes.
    [Fact]
    public async Task OversizedPostToAFullRelayGets413()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("MaxBlobBytes", 50), ("MaxTotalBytes", 100)));
        AddDirect(host, Relays.Ann.Mailbox, 100, Relays.Start);

        (HttpStatusCode status, string body) = await PostAsync(host, Relays.Bob.Mailbox, 51, Client1);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal("too large", body);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-0: MaxTotalBytes and the unclaimed pool both break: 507.
    [Fact]
    public async Task PostBreakingTheTotalAndTheUnclaimedPoolGets507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("MaxTotalBytes", 100), ("UnclaimedMaxBytes", 100)));
        AddDirect(host, Relays.Ann.Mailbox, 100, Relays.Start);

        (HttpStatusCode status, string body) = await PostAsync(host, Relays.Bob.Mailbox, 1, Client1);

        Assert.Equal(HttpStatusCode.InsufficientStorage, status);
        Assert.Equal("relay full", body);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-0: the unclaimed pool before the client's cap.
    [Fact]
    public async Task PostBreakingTheUnclaimedPoolAndItsClientsCapGets507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("UnclaimedMaxBytes", 100), ("ClientMaxBytes", 100)));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Junk(1), 100, Client1)).Status);

        (HttpStatusCode status, string body) = await PostAsync(host, Junk(2), 1, Client1);

        Assert.Equal(HttpStatusCode.InsufficientStorage, status);
        Assert.Equal("relay full", body);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-0: the client's cap before the mailbox quotas.
    [Fact]
    public async Task PostBreakingItsClientsCapAndTheMailboxQuotaGetsClientFull()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 100), ("MailboxMaxBytes", 100)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 100, Client1)).Status);

        (HttpStatusCode status, string body) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);
        (HttpStatusCode otherStatus, string otherBody) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client2);

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("client full", body);
        Assert.Equal(HttpStatusCode.TooManyRequests, otherStatus);
        Assert.Equal("mailbox full", otherBody);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-1
    [Fact]
    public async Task ClientOverItsShareGetsClientFullWhileAnotherClientPosts()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 100)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 60, Client1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Bob.Mailbox, 40, Client1)).Status);

        (HttpStatusCode refused, string body) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);
        long afterRefusal = Relays.CountMessages(host.DatabaseFile);
        (HttpStatusCode other, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client2);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused);
        Assert.Equal("client full", body);
        Assert.Equal(2, afterRefusal);
        Assert.Equal(HttpStatusCode.Created, other);
        Assert.Equal(3, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(101, host.Store.TotalBytes);
    }

    // AC-1: the in-memory share follows a delete and a purge.
    [Fact]
    public async Task DeleteAndPurgeFreeTheClientsShare()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 100)));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 60, Client1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 40, Client1)).Status);
        (HttpStatusCode full, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);

        string first = host.Store.List(Relays.Ann.Mailbox, DateTimeOffset.MinValue, 1)[0].Id;
        Assert.True(host.Store.Delete(Relays.Ann.Mailbox, first));
        (HttpStatusCode afterDelete, _) = await PostAsync(host, Relays.Ann.Mailbox, 60, Client1);
        (HttpStatusCode fullAgain, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);
        host.Store.Purge(Relays.Start.AddSeconds(1), Relays.Start.AddSeconds(1), Relays.Start);
        (HttpStatusCode afterPurge, _) = await PostAsync(host, Relays.Ann.Mailbox, 100, Client1);

        Assert.Equal(HttpStatusCode.TooManyRequests, full);
        Assert.Equal(HttpStatusCode.Created, afterDelete);
        Assert.Equal(HttpStatusCode.TooManyRequests, fullAgain);
        Assert.Equal(HttpStatusCode.Created, afterPurge);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-2
    [Fact]
    public async Task Ipv6ClientsInOneSlash64ShareOneShare()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 100)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(
            HttpStatusCode.Created,
            (await PostAsync(host, Relays.Ann.Mailbox, 100, "2001:db8:1:2::1")).Status);

        (HttpStatusCode sameSlash64, string body) = await PostAsync(host, Relays.Ann.Mailbox, 1, "2001:db8:1:2:ff::9");
        (HttpStatusCode otherSlash64, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, "2001:db8:1:3::1");

        Assert.Equal(HttpStatusCode.TooManyRequests, sameSlash64);
        Assert.Equal("client full", body);
        Assert.Equal(HttpStatusCode.Created, otherSlash64);
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-3
    [Fact]
    public async Task RelayDbHoldsNoClientAddress()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 5, "203.0.113.77")).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Bob.Mailbox, 5, "2001:db8:7::7")).Status);
        await Relays.ListAsync(host, Relays.Ann, 1);

        List<string> senders = TextValues(host.DatabaseFile, "SELECT sender FROM messages;");
        List<string> texts = AllTextValues(host.DatabaseFile);

        Assert.Equal(2, senders.Count);
        Assert.All(senders, sender => Assert.Matches("^[A-Za-z0-9_-]{43}$", sender));
        Assert.NotEqual(senders[0], senders[1]);
        Assert.NotEmpty(texts);
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain("203.0.113", text, StringComparison.Ordinal);
            Assert.DoesNotContain("2001:db8", text, StringComparison.Ordinal);
        });
    }

    // AC-4
    [Fact]
    public async Task FullUnclaimedPoolRefusesUnclaimedPostsWith507ButNotClaimedOnes()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("UnclaimedMaxBytes", 100), ("ClientMaxBytes", 60)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Junk(1), 50, Client1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Junk(2), 50, Client2)).Status);

        (HttpStatusCode refused, string body) = await PostAsync(host, Junk(3), 1, Client3);
        long afterRefusal = Relays.CountMessages(host.DatabaseFile);
        (HttpStatusCode claimed, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client4);

        Assert.Equal(HttpStatusCode.InsufficientStorage, refused);
        Assert.Equal("relay full", body);
        Assert.Equal(2, afterRefusal);
        Assert.Equal(HttpStatusCode.Created, claimed);
        Assert.Equal(100, host.Store.UnclaimedBytes);
        Assert.Equal(101, host.Store.TotalBytes);
    }

    // AC-5
    [Fact]
    public async Task SignedGetClaimsAnEmptyMailboxAndTheClaimSurvivesARestart()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Assert.False(host.Store.IsClaimed(Relays.Ann.Mailbox));

        await Relays.ListAsync(host, Relays.Ann, 1);
        bool claimed = host.Store.IsClaimed(Relays.Ann.Mailbox);
        host.Restart();

        Assert.True(claimed);
        Assert.True(host.Store.IsClaimed(Relays.Ann.Mailbox));
        Assert.False(host.Store.IsClaimed(Relays.Bob.Mailbox));
    }

    // AC-5
    [Fact]
    public async Task ClaimTakesTheMailboxsBytesOutOfTheUnclaimedPool()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 10, Client1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Bob.Mailbox, 3, Client1)).Status);
        long before = host.Store.UnclaimedBytes;

        await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.Equal(13, before);
        Assert.Equal(3, host.Store.UnclaimedBytes);
        Assert.Equal(13, host.Store.TotalBytes);
    }

    // AC-5
    [Fact]
    public async Task SignedDeleteClaimsTheMailboxEvenFor404()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string path = "/mailboxes/" + Relays.Bob.Mailbox + "/messages/missing";
        using HttpRequestMessage request = Relays.Bob.Signed(HttpMethod.Delete, path, Relays.Start, Nonces.Of(1));

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(host.Store.IsClaimed(Relays.Bob.Mailbox));
    }

    // AC-5
    [Fact]
    public async Task RequestThatGets401ClaimsNothing()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string listPath = "/mailboxes/" + Relays.Ann.Mailbox;
        string deletePath = listPath + "/messages/missing";
        using HttpRequestMessage get = Relays.Bob.Signed(HttpMethod.Get, listPath, Relays.Start, Nonces.Of(1));
        using HttpRequestMessage delete = Relays.Bob.Signed(HttpMethod.Delete, deletePath, Relays.Start, Nonces.Of(2));

        using HttpResponseMessage getResponse = await host.Client.SendAsync(get);
        using HttpResponseMessage deleteResponse = await host.Client.SendAsync(delete);

        Assert.Equal(HttpStatusCode.Unauthorized, getResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deleteResponse.StatusCode);
        Assert.False(host.Store.IsClaimed(Relays.Ann.Mailbox));
    }

    // AC-6
    [Fact]
    public void PurgeDeletesOldUnclaimedMessagesAndKeepsClaimedOnesUntilRetentionDays()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        host.Store.Claim(Relays.Ann.Mailbox, Relays.Start);
        AddDirect(host, Relays.Bob.Mailbox, 1, Relays.Start.AddDays(-7).AddSeconds(-1));
        AddDirect(host, Relays.Bob.Mailbox, 2, Relays.Start.AddDays(-7));
        AddDirect(host, Relays.Ann.Mailbox, 4, Relays.Start.AddDays(-29));
        AddDirect(host, Relays.Ann.Mailbox, 8, Relays.Start.AddDays(-31));

        host.Store.Purge(Relays.Start.AddDays(-30), Relays.Start.AddDays(-7), Relays.Start);

        Assert.Equal(new byte[][] { [2, 2], [4, 4, 4, 4] }, Relays.AllBlobs(host.DatabaseFile));
        Assert.Equal(6, host.Store.TotalBytes);
        Assert.Equal(2, host.Store.UnclaimedBytes);
        Assert.Equal(Scalar(host.DatabaseFile, "SELECT SUM(size) FROM messages;"), host.Store.TotalBytes);
        Assert.Equal(
            Scalar(
                host.DatabaseFile,
                "SELECT SUM(size) FROM messages WHERE mailbox NOT IN (SELECT mailbox FROM claimed);"),
            host.Store.UnclaimedBytes);
    }

    // AC-6
    [Fact]
    public void BackgroundPurgeUsesUnclaimedRetentionDays()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("UnclaimedRetentionDays", 2)));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        host.Store.Claim(Relays.Ann.Mailbox, Relays.Start);
        AddDirect(host, Relays.Bob.Mailbox, 1, Relays.Start.AddDays(-1).AddHours(-1));
        AddDirect(host, Relays.Ann.Mailbox, 2, Relays.Start.AddDays(-1).AddHours(-1));
        AddDirect(host, Relays.Bob.Mailbox, 3, Relays.Start.AddDays(-1).AddHours(1));

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.PurgeCount == 2, "the purge after 24 h");

        Assert.Equal(new byte[][] { [2, 2], [3, 3, 3] }, Relays.AllBlobs(host.DatabaseFile));
        Assert.Equal(5, host.Store.TotalBytes);
        Assert.Equal(3, host.Store.UnclaimedBytes);
    }

    // AC-7
    [Fact]
    public async Task JunkFromFiveClientsCannotKeepAnnsMailFromBeingDelivered()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("MaxTotalBytes", 1000), ("UnclaimedMaxBytes", 400), ("ClientMaxBytes", 200)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        List<HttpStatusCode> refusals = [];
        for (int client = 1; client <= 5; client++)
        {
            string ip = "203.0.113." + (100 + client).ToString(CultureInfo.InvariantCulture);
            for (int post = 0; ; post++)
            {
                (HttpStatusCode status, _) = await PostAsync(host, Junk((client * 10) + post), 50, ip);
                if (status != HttpStatusCode.Created)
                {
                    refusals.Add(status);
                    break;
                }
            }
        }

        List<HttpStatusCode> further = [];
        for (int client = 1; client <= 5; client++)
        {
            string ip = "203.0.113." + (100 + client).ToString(CultureInfo.InvariantCulture);
            further.Add((await PostAsync(host, Junk(90 + client), 1, ip)).Status);
        }

        byte[] honest = [42, 43, 44];
        using HttpResponseMessage posted = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, honest, Client1);
        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 2);

        Assert.All(refusals, status => Assert.Contains(
            status,
            new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.InsufficientStorage }));
        Assert.All(further, status => Assert.Equal(HttpStatusCode.InsufficientStorage, status));
        Assert.Equal(400, host.Store.UnclaimedBytes);
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Equal(honest, Assert.Single(listed).Blob);
    }

    // AC-8
    [Fact]
    public async Task ClaimedMailboxesFillingMaxTotalBytesStillGive507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("MaxTotalBytes", 100)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 50, Client1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 50, Client2)).Status);

        (HttpStatusCode toClaimed, string body) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client3);
        (HttpStatusCode toUnclaimed, _) = await PostAsync(host, Relays.Bob.Mailbox, 1, Client4);

        Assert.Equal(HttpStatusCode.InsufficientStorage, toClaimed);
        Assert.Equal("relay full", body);
        Assert.Equal(HttpStatusCode.InsufficientStorage, toUnclaimed);
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-9
    [Fact]
    public async Task RelayDbOfTheOldSchemaOpensAndItsBytesCountForNoClient()
    {
        using TempFolder folder = new();
        string file = System.IO.Path.Combine(folder.Path, SqliteMailboxStore.FileName);
        WriteOldSchema(file);
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 10)));
        long total = host.Store.TotalBytes;
        long unclaimed = host.Store.UnclaimedBytes;

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);
        long unclaimedAfterClaim = host.Store.UnclaimedBytes;
        (HttpStatusCode status, _) = await PostAsync(host, Relays.Bob.Mailbox, 10, RelayHost.DefaultClientIp);

        Assert.Equal(8, total);
        Assert.Equal(8, unclaimed);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, Assert.Single(listed).Blob);
        Assert.Equal(3, unclaimedAfterClaim);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(2, Scalar(file, "SELECT COUNT(*) FROM messages WHERE sender IS NULL;"));
    }

    // AC-10
    [Fact]
    public async Task RestartMakesEarlierMessagesCountForNoClient()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("ClientMaxBytes", 100)));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(host, Relays.Ann.Mailbox, 100, Client1)).Status);
        (HttpStatusCode full, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);

        host.Restart();
        (HttpStatusCode afterRestart, _) = await PostAsync(host, Relays.Ann.Mailbox, 100, Client1);

        Assert.Equal(HttpStatusCode.TooManyRequests, full);
        Assert.Equal(HttpStatusCode.Created, afterRestart);
        Assert.Equal(200, host.Store.TotalBytes);
        Assert.True(host.Store.IsClaimed(Relays.Ann.Mailbox));
    }

    // AC-11
    [Theory]
    [InlineData("ClientMaxBytes", "0")]
    [InlineData("ClientMaxBytes", "-1")]
    [InlineData("UnclaimedMaxBytes", "0")]
    [InlineData("UnclaimedMaxBytes", "-1")]
    [InlineData("UnclaimedRetentionDays", "0")]
    [InlineData("UnclaimedRetentionDays", "-1")]
    public async Task RelayRefusesToStartWithAZeroOrNegativeSetting(string setting, string value)
    {
        // As Main does: Program.Build, then start. The first read of the options (Kestrel's, while building)
        // throws. In WebApplicationFactory the entry point fails on its own thread and disposes the host, so
        // CreateClient could see ObjectDisposedException instead (job 712, CI).
        using TempFolder folder = new();
        string[] args =
        [
            "--urls=http://127.0.0.1:0",
            "--Relay:DataFolder=" + folder.Path,
            "--Relay:" + setting + "=" + value,
        ];

        OptionsValidationException error = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            await using WebApplication app = Program.Build(args);
            await app.StartAsync();
        });

        Assert.Equal(setting, error.Message);
    }

    // AC-11
    [Fact]
    public async Task CapsAboveMaxTotalBytesAreAllowed()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("MaxTotalBytes", 100), ("UnclaimedMaxBytes", 1000), ("ClientMaxBytes", 1000)));

        (HttpStatusCode fits, _) = await PostAsync(host, Relays.Ann.Mailbox, 100, Client1);
        (HttpStatusCode full, _) = await PostAsync(host, Relays.Ann.Mailbox, 1, Client1);

        Assert.Equal(HttpStatusCode.Created, fits);
        Assert.Equal(HttpStatusCode.InsufficientStorage, full);
    }

    private static Dictionary<string, string?> Settings(params (string Name, long Value)[] settings)
    {
        Dictionary<string, string?> result = new(StringComparer.Ordinal);
        foreach ((string name, long value) in settings)
        {
            result["Relay:" + name] = value.ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }

    /// <summary>A fresh mailbox nobody has claimed.</summary>
    private static string Junk(int number)
    {
        return new TestKey((byte)(150 + number)).Mailbox;
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(
        RelayHost host,
        string mailbox,
        int size,
        string clientIp)
    {
        byte[] blob = new byte[size];
        Array.Fill(blob, (byte)7);
        using HttpResponseMessage response = await Relays.PostAsync(host.Client, mailbox, blob, clientIp);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Stores <paramref name="size"/> bytes of value <paramref name="size"/> without a sender and
    /// limits.</summary>
    private static void AddDirect(RelayHost host, string mailbox, int size, DateTimeOffset receivedAt)
    {
        byte[] blob = new byte[size];
        Array.Fill(blob, (byte)size);
        Assert.NotNull(host.Store.TryAdd(
            mailbox,
            blob,
            null,
            receivedAt,
            DateTimeOffset.MinValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            out _));
    }

    /// <summary>The relay.db of before job 712: no sender column, no claimed table; Ann holds 5 bytes, Bob 3.</summary>
    private static void WriteOldSchema(string file)
    {
        using SqliteConnection connection = Open(file, SqliteOpenMode.ReadWriteCreate);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE messages (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                id TEXT NOT NULL UNIQUE,
                mailbox TEXT NOT NULL,
                received_at INTEGER NOT NULL,
                size INTEGER NOT NULL,
                blob BLOB NOT NULL);
            CREATE INDEX messages_mailbox ON messages (mailbox, received_at);
            CREATE TABLE nonces (
                mailbox TEXT NOT NULL,
                nonce TEXT NOT NULL,
                keep_until INTEGER NOT NULL,
                PRIMARY KEY (mailbox, nonce));
            INSERT INTO messages (id, mailbox, received_at, size, blob) VALUES ('old1', $ann, $at, 5, $annBlob);
            INSERT INTO messages (id, mailbox, received_at, size, blob) VALUES ('old2', $bob, $at, 3, $bobBlob);
            """;
        command.Parameters.AddWithValue("$ann", Relays.Ann.Mailbox);
        command.Parameters.AddWithValue("$bob", Relays.Bob.Mailbox);
        command.Parameters.AddWithValue("$at", Relays.Start.ToUnixTimeMilliseconds());
        command.Parameters.Add("$annBlob", SqliteType.Blob).Value = new byte[] { 1, 2, 3, 4, 5 };
        command.Parameters.Add("$bobBlob", SqliteType.Blob).Value = new byte[] { 6, 7, 8 };
        command.ExecuteNonQuery();
    }

    private static long Scalar(string file, string sql)
    {
        using SqliteConnection connection = Open(file, SqliteOpenMode.ReadOnly);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static List<string> TextValues(string file, string sql)
    {
        using SqliteConnection connection = Open(file, SqliteOpenMode.ReadOnly);
        return TextValues(connection, sql);
    }

    /// <summary>Every text value of every column of every table in the file.</summary>
    private static List<string> AllTextValues(string file)
    {
        using SqliteConnection connection = Open(file, SqliteOpenMode.ReadOnly);
        List<string> values = [];
        foreach (string table in TextValues(connection, "SELECT name FROM sqlite_master WHERE type = 'table';"))
        {
            foreach (string column in TextValues(connection, $"SELECT name FROM pragma_table_info('{table}');"))
            {
                values.AddRange(TextValues(connection, $"SELECT \"{column}\" FROM \"{table}\";"));
            }
        }

        return values;
    }

    private static List<string> TextValues(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> values = [];
        while (reader.Read())
        {
            if (reader.GetValue(0) is string text)
            {
                values.Add(text);
            }
        }

        return values;
    }

    private static SqliteConnection Open(string file, SqliteOpenMode mode)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = file,
            Mode = mode,
            Pooling = false,
        };
        SqliteConnection connection = new(builder.ToString());
        connection.Open();
        return connection;
    }
}
