using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Verdict.Relay.Tests;

/// <summary>Shared test data and calls: the fixed start instant, posts, signed lists and direct SQLite reads.</summary>
internal static class Relays
{
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    public static readonly TestKey Ann = new(1);
    public static readonly TestKey Bob = new(101);

    public static FakeTimeProvider Clock()
    {
        return new FakeTimeProvider(Start);
    }

    public static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string mailbox,
        byte[] blob,
        string? clientIp = null,
        string? forwardedFor = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/mailboxes/" + mailbox);
        request.Content = new ByteArrayContent(blob);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (clientIp is not null)
        {
            request.Headers.Add(RelayHost.ClientIpHeader, clientIp);
        }

        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await client.SendAsync(request);
    }

    /// <summary>Posts and returns the new message id (asserting 201).</summary>
    public static async Task<string> PostedIdAsync(HttpClient client, string mailbox, byte[] blob)
    {
        using HttpResponseMessage response = await PostAsync(client, mailbox, blob);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>A signed GET of the key's mailbox; asserts 200 and returns (id, receivedAt, blob) in order.</summary>
    public static async Task<List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)>> ListAsync(
        RelayHost host,
        TestKey key,
        int nonce)
    {
        string path = "/mailboxes/" + key.Mailbox;
        using HttpRequestMessage request = key.Signed(HttpMethod.Get, path, host.Clock.GetUtcNow(), Nonces.Of(nonce));
        using HttpResponseMessage response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.EnumerateArray()
            .Select(item => (
                item.GetProperty("id").GetString()!,
                item.GetProperty("receivedAt").GetDateTimeOffset(),
                Convert.FromBase64String(item.GetProperty("blob").GetString()!)))
            .ToList();
    }

    public static long CountMessages(string file)
    {
        return Scalar(file, "SELECT COUNT(*) FROM messages;");
    }

    public static long CountNonces(string file)
    {
        return Scalar(file, "SELECT COUNT(*) FROM nonces;");
    }

    public static long CountClaims(string file)
    {
        return Scalar(file, "SELECT COUNT(*) FROM claimed;");
    }

    /// <summary>The claim time of a mailbox, read straight from the SQLite file; null when it is not claimed.</summary>
    public static DateTimeOffset? ClaimedAt(string file, string mailbox)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT claimed_at FROM claimed WHERE mailbox = $mailbox;";
        command.Parameters.AddWithValue("$mailbox", mailbox);
        object? value = command.ExecuteScalar();
        return value is long milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
    }

    /// <summary>The sender column of the one stored invite, read straight from the SQLite file.</summary>
    public static string InviteSender(string file)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT sender FROM invites;";
        return (string)command.ExecuteScalar()!;
    }

    /// <summary>The sender column of the invite under this id, read straight from the SQLite file.</summary>
    public static string InviteSender(string file, string id)
    {
        return (string)InviteColumn(file, "sender", id)!;
    }

    /// <summary>The network column of the invite under this id, read straight from the SQLite file; null when the
    /// row holds none (an invite stored before the column).</summary>
    public static string? InviteNetwork(string file, string id)
    {
        return InviteColumn(file, "network", id) as string;
    }

    public static long CountIndexes(string file, string name)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name;";
        command.Parameters.AddWithValue("$name", name);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Runs one statement on the SQLite file with a writable connection (to set up an older schema).</summary>
    public static void Execute(string file, string sql)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        using SqliteConnection connection = new(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>The blob column of one message, read straight from the SQLite file.</summary>
    public static byte[] StoredBlob(string file, string id)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT blob FROM messages WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return (byte[])command.ExecuteScalar()!;
    }

    public static List<byte[]> AllBlobs(string file)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT blob FROM messages ORDER BY seq;";
        using SqliteDataReader reader = command.ExecuteReader();
        List<byte[]> blobs = [];
        while (reader.Read())
        {
            blobs.Add((byte[])reader.GetValue(0));
        }

        return blobs;
    }

    private static object? InviteColumn(string file, string column, string id)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT " + column + " FROM invites WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar();
    }

    private static long Scalar(string file, string sql)
    {
        using SqliteConnection connection = Open(file);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static SqliteConnection Open(string file)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        SqliteConnection connection = new(builder.ToString());
        connection.Open();
        return connection;
    }
}
