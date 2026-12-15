namespace Verdict.Core.Relay;

/// <summary>Where an outbox item stands.</summary>
public enum OutboxState
{
    /// <summary>Not yet delivered: waiting for its next attempt.</summary>
    NotYetDelivered,

    /// <summary>The relay stored it.</summary>
    Delivered,

    /// <summary>The relay refused it for good (400 or 413, or too large); never retried.</summary>
    Failed,
}

/// <summary>A sealed blob waiting for, or done with, delivery to one recipient's mailbox.</summary>
public sealed class OutboxItem
{
    public OutboxItem(string id, byte[] recipientKey, byte[] blob, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(recipientKey);
        ArgumentNullException.ThrowIfNull(blob);
        Id = id;
        RecipientKey = recipientKey;
        Blob = blob;
        CreatedAt = createdAt;
        NextAttemptAt = createdAt;
        State = OutboxState.NotYetDelivered;
    }

    public string Id { get; }

    public byte[] RecipientKey { get; }

    public byte[] Blob { get; }

    public DateTimeOffset CreatedAt { get; }

    public OutboxState State { get; internal set; }

    /// <summary>Failed attempts so far.</summary>
    public int Attempts { get; internal set; }

    /// <summary>When the next attempt is due (only for <see cref="OutboxState.NotYetDelivered"/>).</summary>
    public DateTimeOffset NextAttemptAt { get; internal set; }

    /// <summary>The HTTP status of the last attempt, or null when none came.</summary>
    public int? LastStatusCode { get; internal set; }

    /// <summary>The relay's id once delivered.</summary>
    public string? MessageId { get; internal set; }
}
