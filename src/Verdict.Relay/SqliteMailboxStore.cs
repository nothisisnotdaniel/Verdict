using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>The SQLite store: one file (<c>relay.db</c>) with messages and nonces, one connection behind a
/// lock.</summary>
internal sealed class SqliteMailboxStore : IMailboxStore, IDisposable
{
    public const string FileName = "relay.db";

    private readonly SqliteConnection connection;
    private readonly Lock gate = new();
    private int purgeCount;
    private int backupCount;
    private long totalBytes;

    public SqliteMailboxStore(IOptions<RelayOptions> options)
    {
        string folder = options.Value.ResolvedDataFolder();
        Directory.CreateDirectory(folder);
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = Path.Combine(folder, FileName),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        connection = new SqliteConnection(builder.ToString());
        connection.Open();
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA busy_timeout=5000;");
        Execute(
            """
            CREATE TABLE IF NOT EXISTS messages (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                id TEXT NOT NULL UNIQUE,
                mailbox TEXT NOT NULL,
                received_at INTEGER NOT NULL,
                size INTEGER NOT NULL,
                blob BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS messages_mailbox ON messages (mailbox, received_at);
            CREATE TABLE IF NOT EXISTS nonces (
                mailbox TEXT NOT NULL,
                nonce TEXT NOT NULL,
                keep_until INTEGER NOT NULL,
                PRIMARY KEY (mailbox, nonce));
            """);
        totalBytes = SumSizes();
    }

    public int PurgeCount => Volatile.Read(ref purgeCount);

    public int BackupCount => Volatile.Read(ref backupCount);

    public long TotalBytes => Interlocked.Read(ref totalBytes);

    public MailboxUsage Usage(string mailbox, DateTimeOffset notBefore)
    {
        lock (gate)
        {
            return UsageLocked(mailbox, notBefore);
        }
    }

    public StoredMessage? TryAdd(
        string mailbox,
        byte[] blob,
        DateTimeOffset receivedAt,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        out bool storeFull)
    {
        lock (gate)
        {
            storeFull = totalBytes + blob.Length > maxTotalBytes;
            if (storeFull)
            {
                return null;
            }

            MailboxUsage usage = UsageLocked(mailbox, notBefore);
            if (usage.Messages >= maxMessages || usage.Bytes + blob.Length > maxBytes)
            {
                return null;
            }

            string id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO messages (id, mailbox, received_at, size, blob) "
                + "VALUES ($id, $mailbox, $at, $size, $blob);";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$at", receivedAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$size", blob.Length);
            command.Parameters.Add("$blob", SqliteType.Blob).Value = blob;
            command.ExecuteNonQuery();
            Interlocked.Add(ref totalBytes, blob.Length);
            return new StoredMessage(id, receivedAt, blob);
        }
    }

    public IReadOnlyList<StoredMessage> List(string mailbox, DateTimeOffset notBefore, int limit)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT id, received_at, blob FROM messages
                WHERE mailbox = $mailbox AND received_at >= $notBefore
                ORDER BY received_at, seq LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$notBefore", notBefore.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$limit", limit);
            List<StoredMessage> messages = [];
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                messages.Add(new StoredMessage(
                    reader.GetString(0),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                    (byte[])reader.GetValue(2)));
            }

            return messages;
        }
    }

    public bool Delete(string mailbox, string id)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM messages WHERE mailbox = $mailbox AND id = $id RETURNING size;";
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$id", id);
            object? size = command.ExecuteScalar();
            if (size is null)
            {
                return false;
            }

            Interlocked.Add(ref totalBytes, -(long)size);
            return true;
        }
    }

    public bool TryUseNonce(string mailbox, string nonce, DateTimeOffset keepUntil)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT OR IGNORE INTO nonces (mailbox, nonce, keep_until) VALUES ($mailbox, $nonce, $until);";
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$nonce", nonce);
            command.Parameters.AddWithValue("$until", keepUntil.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 1;
        }
    }

    public PurgeResult Purge(DateTimeOffset messagesBefore, DateTimeOffset now)
    {
        lock (gate)
        {
            using SqliteCommand messages = connection.CreateCommand();
            messages.CommandText = "DELETE FROM messages WHERE received_at < $before;";
            messages.Parameters.AddWithValue("$before", messagesBefore.ToUnixTimeMilliseconds());
            int deletedMessages = messages.ExecuteNonQuery();

            using SqliteCommand nonces = connection.CreateCommand();
            nonces.CommandText = "DELETE FROM nonces WHERE keep_until < $now;";
            nonces.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            int deletedNonces = nonces.ExecuteNonQuery();
            Interlocked.Exchange(ref totalBytes, SumSizes());

            Interlocked.Increment(ref purgeCount);
            return new PurgeResult(deletedMessages, deletedNonces);
        }
    }

    public void Backup(string file)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO $file;";
            command.Parameters.AddWithValue("$file", file);
            command.ExecuteNonQuery();
            Interlocked.Increment(ref backupCount);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            connection.Dispose();
        }
    }

    private long SumSizes()
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(size), 0) FROM messages;";
        return (long)command.ExecuteScalar()!;
    }

    private MailboxUsage UsageLocked(string mailbox, DateTimeOffset notBefore)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*), COALESCE(SUM(size), 0) FROM messages "
            + "WHERE mailbox = $mailbox AND received_at >= $notBefore;";
        command.Parameters.AddWithValue("$mailbox", mailbox);
        command.Parameters.AddWithValue("$notBefore", notBefore.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new MailboxUsage(reader.GetInt32(0), reader.GetInt64(1));
    }

    private void Execute(string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
