namespace Verdict.Core.Outputs;

/// <summary>Where an output item stands.</summary>
public enum OutputState
{
    /// <summary>Not published yet: waiting for its next attempt.</summary>
    Pending,

    /// <summary>The channel published it.</summary>
    Published,

    /// <summary>The channel refused it for good; never retried.</summary>
    Failed,
}

/// <summary>One decision record waiting for, or done with, publishing on one channel.</summary>
public sealed class OutputItem
{
    public OutputItem(string channelName, DecisionRecord record, DateTimeOffset createdAt)
        : this(channelName, record, createdAt, OutputState.Pending, 0, createdAt, null, null)
    {
    }

    /// <summary>Restores an item with its saved state (used by durable stores).</summary>
    public OutputItem(
        string channelName,
        DecisionRecord record,
        DateTimeOffset createdAt,
        OutputState state,
        int attempts,
        DateTimeOffset nextAttemptAt,
        string? lastError,
        DateTimeOffset? lastAttemptAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfNegative(attempts);
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        ChannelName = channelName;
        Record = record;
        CreatedAt = createdAt;
        State = state;
        Attempts = attempts;
        NextAttemptAt = nextAttemptAt;
        LastError = lastError;
        LastAttemptAt = lastAttemptAt;
    }

    public string ChannelName { get; }

    public DecisionRecord Record { get; }

    public DateTimeOffset CreatedAt { get; }

    public OutputState State { get; internal set; }

    /// <summary>Failed attempts so far.</summary>
    public int Attempts { get; internal set; }

    /// <summary>When the next attempt is due (only for <see cref="OutputState.Pending"/>).</summary>
    public DateTimeOffset NextAttemptAt { get; internal set; }

    /// <summary>The fixed error text of the last failed attempt, or null.</summary>
    public string? LastError { get; internal set; }

    /// <summary>When the last attempt ran, or null before the first.</summary>
    public DateTimeOffset? LastAttemptAt { get; internal set; }

    /// <summary>True when the last attempt failed (retry pending, or failed for good).</summary>
    public bool LastAttemptFailed => State == OutputState.Failed || (State == OutputState.Pending && Attempts > 0);
}
