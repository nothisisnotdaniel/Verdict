namespace Verdict.Core.Relay;

/// <summary>What a post did: delivered, worth retrying later, or refused for good.</summary>
public enum RelayPostOutcome
{
    /// <summary>The relay stored the blob (201).</summary>
    Delivered,

    /// <summary>Network error, timeout, 5xx, 429 or another answer that may change: try again later.</summary>
    Retry,

    /// <summary>The relay refused the blob itself (400, 413, or too large to send): never retry.</summary>
    Rejected,
}

/// <summary>The result of <see cref="RelayClient.PostAsync"/>.</summary>
public sealed class RelayPostResult
{
    public RelayPostResult(RelayPostOutcome outcome, int? statusCode, string? messageId)
    {
        Outcome = outcome;
        StatusCode = statusCode;
        MessageId = messageId;
    }

    public RelayPostOutcome Outcome { get; }

    /// <summary>The HTTP status, or null when no answer came (network error, timeout, refused before
    /// sending).</summary>
    public int? StatusCode { get; }

    /// <summary>The relay's id of the stored message, when delivered.</summary>
    public string? MessageId { get; }
}
