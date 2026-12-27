using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>The SQLite store: one file (<c>relay.db</c>) with messages, nonces, claimed mailboxes and invites, one
/// connection behind a lock.</summary>
internal sealed class SqliteMailboxStore : IMailboxStore, IDisposable
{
    public const string FileName = "relay.db";

    private readonly SqliteConnection connection;
    private readonly Lock gate = new();
    private int purgeCount;
    private int backupCount;
    private long totalBytes;
    private long unclaimedBytes;
    // Bytes per sender (rows with a sender only), kept under the lock so a post never scans the sender's rows.
    private Dictionary<string, long> senderBytes;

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
                blob BLOB NOT NULL,
                sender TEXT);
            CREATE INDEX IF NOT EXISTS messages_mailbox ON messages (mailbox, received_at);
            CREATE TABLE IF NOT EXISTS nonces (
                mailbox TEXT NOT NULL,
                nonce TEXT NOT NULL,
                keep_until INTEGER NOT NULL,
                PRIMARY KEY (mailbox, nonce));
            CREATE TABLE IF NOT EXISTS claimed (
                mailbox TEXT PRIMARY KEY,
                claimed_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS invites (
                id TEXT PRIMARY KEY,
                card BLOB NOT NULL,
                expires_at INTEGER NOT NULL,
                sender TEXT NOT NULL,
                network TEXT);
            CREATE INDEX IF NOT EXISTS invites_sender ON invites (sender);
            CREATE INDEX IF NOT EXISTS invites_expiry ON invites (expires_at);
            """);
        if (!HasColumn("messages", "sender"))
        {
            // A relay.db from before the sender column: its rows keep NULL and count for no client.
            Execute("ALTER TABLE messages ADD COLUMN sender TEXT;");
        }

        Execute("CREATE INDEX IF NOT EXISTS messages_sender ON messages (sender);");
        if (!HasColumn("invites", "network"))
        {
            // A relay.db from before the network column: its invites keep NULL and count for no network.
            Execute("ALTER TABLE invites ADD COLUMN network TEXT;");
        }

        Execute("CREATE INDEX IF NOT EXISTS invites_network ON invites (network);");
        // The purge prunes claims by time; IF NOT EXISTS adds the index to a relay.db from before it, no migration.
        Execute("CREATE INDEX IF NOT EXISTS claimed_time ON claimed (claimed_at);");
        totalBytes = SumSizes();
        unclaimedBytes = SumUnclaimedSizes();
        senderBytes = SumSenderSizes();
    }

    public int PurgeCount => Volatile.Read(ref purgeCount);

    public int BackupCount => Volatile.Read(ref backupCount);

    public long TotalBytes => Interlocked.Read(ref totalBytes);

    public long UnclaimedBytes => Interlocked.Read(ref unclaimedBytes);

    public MailboxUsage Usage(string mailbox, DateTimeOffset notBefore)
    {
        lock (gate)
        {
            return UsageLocked(mailbox, notBefore);
        }
    }

    public long SenderBytes(string sender)
    {
        lock (gate)
        {
            return SenderBytesLocked(sender);
        }
    }

    public void Claim(string mailbox, DateTimeOffset now)
    {
        lock (gate)
        {
            // An upsert reports one row both for an insert and for an update, so a new claim is told apart first.
            bool isNew = !IsClaimedLocked(mailbox);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO claimed (mailbox, claimed_at) VALUES ($mailbox, $at) "
                + "ON CONFLICT (mailbox) DO UPDATE SET claimed_at = excluded.claimed_at;";
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
            if (isNew)
            {
                Interlocked.Add(ref unclaimedBytes, -MailboxBytesLocked(mailbox));
            }
        }
    }

    public bool IsClaimed(string mailbox)
    {
        lock (gate)
        {
            return IsClaimedLocked(mailbox);
        }
    }

    public AddRefusal Check(
        string mailbox,
        long size,
        string? sender,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        long maxUnclaimedBytes,
        long maxClientBytes)
    {
        lock (gate)
        {
            return RefusalLocked(
                mailbox,
                size,
                sender,
                IsClaimedLocked(mailbox),
                notBefore,
                maxMessages,
                maxBytes,
                maxTotalBytes,
                maxUnclaimedBytes,
                maxClientBytes);
        }
    }

    public StoredMessage? TryAdd(
        string mailbox,
        byte[] blob,
        string? sender,
        DateTimeOffset receivedAt,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        long maxUnclaimedBytes,
        long maxClientBytes,
        out AddRefusal refusal)
    {
        lock (gate)
        {
            bool claimed = IsClaimedLocked(mailbox);
            refusal = RefusalLocked(
                mailbox,
                blob.Length,
                sender,
                claimed,
                notBefore,
                maxMessages,
                maxBytes,
                maxTotalBytes,
                maxUnclaimedBytes,
                maxClientBytes);
            if (refusal != AddRefusal.None)
            {
                return null;
            }

            string id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO messages (id, mailbox, received_at, size, blob, sender) "
                + "VALUES ($id, $mailbox, $at, $size, $blob, $sender);";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$at", receivedAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$size", blob.Length);
            command.Parameters.Add("$blob", SqliteType.Blob).Value = blob;
            command.Parameters.AddWithValue("$sender", (object?)sender ?? DBNull.Value);
            command.ExecuteNonQuery();
            Interlocked.Add(ref totalBytes, blob.Length);
            if (sender is not null)
            {
                senderBytes[sender] = SenderBytesLocked(sender) + blob.Length;
            }
            if (!claimed)
            {
                Interlocked.Add(ref unclaimedBytes, blob.Length);
            }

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
            command.CommandText =
                "DELETE FROM messages WHERE mailbox = $mailbox AND id = $id RETURNING size, sender;";
            command.Parameters.AddWithValue("$mailbox", mailbox);
            command.Parameters.AddWithValue("$id", id);
            long size;
            string? sender;
            using (SqliteDataReader reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return false;
                }

                size = reader.GetInt64(0);
                sender = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            Interlocked.Add(ref totalBytes, -size);
            if (!IsClaimedLocked(mailbox))
            {
                Interlocked.Add(ref unclaimedBytes, -size);
            }

            if (sender is not null)
            {
                long left = SenderBytesLocked(sender) - size;
                if (left > 0)
                {
                    senderBytes[sender] = left;
                }
                else
                {
                    senderBytes.Remove(sender);
                }
            }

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

    public int InviteCount
    {
        get
        {
            lock (gate)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM invites;";
                return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    public InviteRefusal TryAddInvite(
        string id,
        byte[] card,
        string sender,
        string network,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        int maxInvites,
        int maxClientInvites,
        int maxNetworkInvites)
    {
        long nowMs = now.ToUnixTimeMilliseconds();
        lock (gate)
        {
            if (InvitesLocked("SELECT COUNT(*) FROM invites WHERE expires_at > $now;", nowMs, null) >= maxInvites)
            {
                return InviteRefusal.StoreFull;
            }

            const string OfSender = "SELECT COUNT(*) FROM invites WHERE expires_at > $now AND sender = $value;";
            if (InvitesLocked(OfSender, nowMs, sender) >= maxClientInvites)
            {
                return InviteRefusal.ClientFull;
            }

            const string OfNetwork = "SELECT COUNT(*) FROM invites WHERE expires_at > $now AND network = $value;";
            if (InvitesLocked(OfNetwork, nowMs, network) >= maxNetworkInvites)
            {
                return InviteRefusal.NetworkFull;
            }

            const string WithId = "SELECT COUNT(*) FROM invites WHERE expires_at > $now AND id = $value;";
            if (InvitesLocked(WithId, nowMs, id) > 0)
            {
                return InviteRefusal.Exists;
            }

            // OR REPLACE only ever replaces an expired row the sweep has not deleted yet.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT OR REPLACE INTO invites (id, card, expires_at, sender, network)
                VALUES ($id, $card, $expires, $sender, $network);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$card", card);
            command.Parameters.AddWithValue("$expires", expiresAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$sender", sender);
            command.Parameters.AddWithValue("$network", network);
            command.ExecuteNonQuery();
            return InviteRefusal.None;
        }
    }

    public byte[]? TakeInvite(string id, DateTimeOffset now)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM invites WHERE id = $id AND expires_at > $now RETURNING card;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            return command.ExecuteScalar() as byte[];
        }
    }

    public int SweepInvites(DateTimeOffset now)
    {
        lock (gate)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM invites WHERE expires_at <= $now;";
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        }
    }

    public PurgeResult Purge(DateTimeOffset messagesBefore, DateTimeOffset unclaimedBefore, DateTimeOffset now)
    {
        lock (gate)
        {
            using SqliteCommand messages = connection.CreateCommand();
            messages.CommandText =
                """
                DELETE FROM messages WHERE received_at < $before
                OR (received_at < $unclaimedBefore AND mailbox NOT IN (SELECT mailbox FROM claimed));
                """;
            messages.Parameters.AddWithValue("$before", messagesBefore.ToUnixTimeMilliseconds());
            messages.Parameters.AddWithValue("$unclaimedBefore", unclaimedBefore.ToUnixTimeMilliseconds());
            int deletedMessages = messages.ExecuteNonQuery();

            using SqliteCommand nonces = connection.CreateCommand();
            nonces.CommandText = "DELETE FROM nonces WHERE keep_until < $now;";
            nonces.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            int deletedNonces = nonces.ExecuteNonQuery();

            // After the message deletions: a claim with no signed request since the cut-off and no message left.
            using SqliteCommand claims = connection.CreateCommand();
            claims.CommandText =
                """
                DELETE FROM claimed WHERE claimed_at < $before
                AND NOT EXISTS (SELECT 1 FROM messages WHERE messages.mailbox = claimed.mailbox);
                """;
            claims.Parameters.AddWithValue("$before", messagesBefore.ToUnixTimeMilliseconds());
            int deletedClaims = claims.ExecuteNonQuery();
            Interlocked.Exchange(ref totalBytes, SumSizes());
            Interlocked.Exchange(ref unclaimedBytes, SumUnclaimedSizes());
            senderBytes = SumSenderSizes();

            Interlocked.Increment(ref purgeCount);
            return new PurgeResult(deletedMessages, deletedNonces, deletedClaims);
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

    private long SumUnclaimedSizes()
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT COALESCE(SUM(size), 0) FROM messages WHERE mailbox NOT IN (SELECT mailbox FROM claimed);";
        return (long)command.ExecuteScalar()!;
    }

    private bool HasColumn(string table, string column)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info($table) WHERE name = $column;";
        command.Parameters.AddWithValue("$table", table);
        command.Parameters.AddWithValue("$column", column);
        return (long)command.ExecuteScalar()! == 1;
    }

    /// <summary>The first limit the blob would break, in the order of docs/relay.md ("Quotas").</summary>
    private AddRefusal RefusalLocked(
        string mailbox,
        long size,
        string? sender,
        bool claimed,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        long maxUnclaimedBytes,
        long maxClientBytes)
    {
        if (totalBytes + size > maxTotalBytes)
        {
            return AddRefusal.StoreFull;
        }

        if (!claimed && unclaimedBytes + size > maxUnclaimedBytes)
        {
            return AddRefusal.UnclaimedFull;
        }

        if (sender is not null && SenderBytesLocked(sender) + size > maxClientBytes)
        {
            return AddRefusal.ClientFull;
        }

        MailboxUsage usage = UsageLocked(mailbox, notBefore);
        if (usage.Messages >= maxMessages || usage.Bytes + size > maxBytes)
        {
            return AddRefusal.MailboxFull;
        }

        return AddRefusal.None;
    }

    private bool IsClaimedLocked(string mailbox)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM claimed WHERE mailbox = $mailbox;";
        command.Parameters.AddWithValue("$mailbox", mailbox);
        return (long)command.ExecuteScalar()! > 0;
    }

    private long SenderBytesLocked(string sender)
    {
        return senderBytes.GetValueOrDefault(sender);
    }

    /// <summary>The bytes of each sender in <c>relay.db</c> (rows without a sender count for no one).</summary>
    private Dictionary<string, long> SumSenderSizes()
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT sender, SUM(size) FROM messages WHERE sender IS NOT NULL GROUP BY sender;";
        using SqliteDataReader reader = command.ExecuteReader();
        Dictionary<string, long> sums = new(StringComparer.Ordinal);
        while (reader.Read())
        {
            sums[reader.GetString(0)] = reader.GetInt64(1);
        }

        return sums;
    }

    private long MailboxBytesLocked(string mailbox)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(size), 0) FROM messages WHERE mailbox = $mailbox;";
        command.Parameters.AddWithValue("$mailbox", mailbox);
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

    private int InvitesLocked(string sql, long now, string? value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$now", now);
        if (value is not null)
        {
            command.Parameters.AddWithValue("$value", value);
        }

        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Execute(string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
