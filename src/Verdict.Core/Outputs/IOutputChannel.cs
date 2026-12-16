namespace Verdict.Core.Outputs;

/// <summary>
/// Publishes decision records somewhere (an ADR in git, Context, a webhook). A channel never throws for an expected
/// failure: it returns <see cref="PublishResult.RetryLater"/> or <see cref="PublishResult.Failed"/> with a fixed
/// error text. Publishing the same record again must not publish it twice.
/// </summary>
public interface IOutputChannel
{
    /// <summary>The configured channel name; unique within one queue.</summary>
    public string Name { get; }

    public Task<PublishResult> PublishAsync(DecisionRecord record, CancellationToken cancel);
}

/// <summary>How a publish attempt ended.</summary>
public enum PublishOutcome
{
    /// <summary>Published (or found already published).</summary>
    Published,

    /// <summary>Not published this time; the queue tries again after its back-off.</summary>
    RetryLater,

    /// <summary>Never publishable on this channel; the queue does not try again.</summary>
    Failed,
}

/// <summary>The result of one publish attempt. Errors are fixed texts and never contain peer text.</summary>
public sealed class PublishResult
{
    private PublishResult(PublishOutcome outcome, string? error)
    {
        Outcome = outcome;
        Error = error;
    }

    public static PublishResult Published { get; } = new(PublishOutcome.Published, null);

    public PublishOutcome Outcome { get; }

    /// <summary>The fixed error text, or null when published.</summary>
    public string? Error { get; }

    public static PublishResult RetryLater(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new PublishResult(PublishOutcome.RetryLater, error);
    }

    public static PublishResult Failed(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new PublishResult(PublishOutcome.Failed, error);
    }
}
