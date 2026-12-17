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

    /// <summary>Blob bytes of every stored message in a mailbox that is not claimed, expired or not.</summary>
    public long UnclaimedBytes { get; }

    /// <summary>Messages and bytes of a mailbox received at or after <paramref name="notBefore"/>.</summary>
    public MailboxUsage Usage(string mailbox, DateTimeOffset notBefore);

    /// <summary>Blob bytes of every stored message of this sender, expired or not (rows without a sender count for
    /// no one).</summary>
    public long SenderBytes(string sender);

    /// <summary>Marks the mailbox as claimed by its owner (a signed request passed) and sets its claim time to
    /// <paramref name="now"/>, also when it was claimed before. Only a new claim takes the mailbox's bytes out of
    /// <see cref="UnclaimedBytes"/>.</summary>
    public void Claim(string mailbox, DateTimeOffset now);

    public bool IsClaimed(string mailbox);

    /// <summary>The first limit a blob of <paramref name="size"/> bytes would break, checked as in
    /// <see cref="TryAdd"/> in one pass under the store lock, without storing anything.</summary>
    public AddRefusal Check(
        string mailbox,
        long size,
        string? sender,
        DateTimeOffset notBefore,
        int maxMessages,
        long maxBytes,
        long maxTotalBytes,
        long maxUnclaimedBytes,
        long maxClientBytes);

    /// <summary>Stores the blob unless a limit refuses it, checked in this order under the store lock: the store
    /// would hold more than <paramref name="maxTotalBytes"/>, the unclaimed mailboxes (for an unclaimed mailbox) more
    /// than <paramref name="maxUnclaimedBytes"/>, the sender (when not null) more than
    /// <paramref name="maxClientBytes"/>, or the mailbox would exceed a quota (counted as in <see cref="Usage"/>).
    /// <paramref name="refusal"/> names the first limit that refused, or <see cref="AddRefusal.None"/>.</summary>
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
        out AddRefusal refusal);

    /// <summary>The oldest messages received at or after <paramref name="notBefore"/>, at most
    /// <paramref name="limit"/>.</summary>
    public IReadOnlyList<StoredMessage> List(string mailbox, DateTimeOffset notBefore, int limit);

    /// <summary>Deletes one message of this mailbox; false when it is missing or in another mailbox.</summary>
    public bool Delete(string mailbox, string id);

    /// <summary>The invite rows held, expired ones included until the sweep deletes them.</summary>
    public int InviteCount { get; }

    /// <summary>Stores an invite's card under <paramref name="id"/> until <paramref name="expiresAt"/>, unless the
    /// store holds <paramref name="maxInvites"/> invites, the sender <paramref name="maxClientInvites"/>, the
    /// network <paramref name="maxNetworkInvites"/>, or the id exists (checked in this order; an invite that expired
    /// at or before <paramref name="now"/> counts for no limit and frees its id; a row without a network counts for
    /// no network). A refused add changes nothing.</summary>
    public InviteRefusal TryAddInvite(
        string id,
        byte[] card,
        string sender,
        string network,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        int maxInvites,
        int maxClientInvites,
        int maxNetworkInvites);

    /// <summary>Returns the card of an invite that expires after <paramref name="now"/> and deletes its row in one
    /// step, so of several takes one gets it; null when there is none.</summary>
    public byte[]? TakeInvite(string id, DateTimeOffset now);

    /// <summary>Deletes the invites that expired at or before <paramref name="now"/>; returns how many.</summary>
    public int SweepInvites(DateTimeOffset now);

    /// <summary>Records a nonce for a mailbox; false when it was used before and is still kept.</summary>
    public bool TryUseNonce(string mailbox, string nonce, DateTimeOffset keepUntil);

    /// <summary>Deletes messages received before <paramref name="messagesBefore"/>, messages of unclaimed mailboxes
    /// received before <paramref name="unclaimedBefore"/> and nonces kept until before <paramref name="now"/>; then
    /// the claims last refreshed before <paramref name="messagesBefore"/> whose mailbox holds no message any more;
    /// then reads <see cref="TotalBytes"/> and <see cref="UnclaimedBytes"/> back from the file.</summary>
    public PurgeResult Purge(DateTimeOffset messagesBefore, DateTimeOffset unclaimedBefore, DateTimeOffset now);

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
    public PurgeResult(int messages, int nonces, int claims)
    {
        Messages = messages;
        Nonces = nonces;
        Claims = claims;
    }

    public int Messages { get; }

    public int Nonces { get; }

    /// <summary>Claim rows deleted (mailboxes with no signed request for the retention and no message).</summary>
    public int Claims { get; }
}

/// <summary>Why <see cref="IMailboxStore.TryAddInvite"/> stored nothing.</summary>
internal enum InviteRefusal
{
    None,
    StoreFull,
    ClientFull,
    NetworkFull,
    Exists,
}

/// <summary>Why <see cref="IMailboxStore.TryAdd"/> stored nothing.</summary>
internal enum AddRefusal
{
    None,
    StoreFull,
    UnclaimedFull,
    ClientFull,
    MailboxFull,
}
