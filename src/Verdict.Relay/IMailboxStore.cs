namespace Verdict.Relay;

/// <summary>Where the relay keeps messages and used nonces. Blobs are opaque: a store never reads them.</summary>
internal interface IMailboxStore
{
    /// <summary>How many purges have finished since start (tests wait on it).</summary>
    public int PurgeCount { get; }

    /// <summary>How many backups have finished since start (tests wait on it).</summary>
    public int BackupCount { get; }

    /// <summary>Blob bytes of every stored message, expired or not (what the relay holds on disk).</summary>
    public long TotalBytes { get; }

    /// <summary>Messages and bytes of a mailbox received at or after <paramref name="notBefore"/>.</summary>
    public MailboxUsage Usage(string mailbox, DateTimeOffset notBefore);

    /// <summary>Stores the blob unless the mailbox would then exceed a quota (counted as in
    /// <see cref="Usage"/>) or the store would hold more than <paramref name="maxTotalBytes"/>
    /// (<paramref name="storeFull"/> is then true).</summary>
    public StoredMessage? TryAdd(
        string mailbox,
        byte[] blob,
        DateTimeOffset receivedAt,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        out bool storeFull);

    /// <summary>The oldest messages received at or after <paramref name="notBefore"/>, at most
    /// <paramref name="limit"/>.</summary>
    public IReadOnlyList<StoredMessage> List(string mailbox, DateTimeOffset notBefore, int limit);

    /// <summary>Deletes one message of this mailbox; false when it is missing or in another mailbox.</summary>
    public bool Delete(string mailbox, string id);

    /// <summary>Records a nonce for a mailbox; false when it was used before and is still kept.</summary>
    public bool TryUseNonce(string mailbox, string nonce, DateTimeOffset keepUntil);

    /// <summary>Deletes messages received before <paramref name="messagesBefore"/> and nonces kept until before
    /// <paramref name="now"/>.</summary>
    public PurgeResult Purge(DateTimeOffset messagesBefore, DateTimeOffset now);

    /// <summary>Writes a consistent copy of the whole store to <paramref name="file"/> (which must not
    /// exist).</summary>
    public void Backup(string file);
}

internal sealed class MailboxUsage
{
    public MailboxUsage(int messages, long bytes)
    {
        Messages = messages;
        Bytes = bytes;
    }

    public int Messages { get; }

    public long Bytes { get; }
}

internal sealed class StoredMessage
{
    public StoredMessage(string id, DateTimeOffset receivedAt, byte[] blob)
    {
        Id = id;
        ReceivedAt = receivedAt;
        Blob = blob;
    }

    public string Id { get; }

    public DateTimeOffset ReceivedAt { get; }

    public byte[] Blob { get; }
}

internal sealed class PurgeResult
{
    public PurgeResult(int messages, int nonces)
    {
        Messages = messages;
        Nonces = nonces;
    }

    public int Messages { get; }

    public int Nonces { get; }
}
