namespace Verdict.Core;

/// <summary>Everything a <see cref="DecisionRequest"/> holds, as plain data: what
/// <see cref="DecisionRequest.ToRecord"/> gives and <see cref="DecisionRequest.FromRecord"/> takes, so a request
/// survives a restart (the desktop's <c>requests.json</c>) and a participant can hold a copy of a request it
/// received. Text is stored as given (untrusted).</summary>
public sealed class RequestRecord
{
    public required string Id { get; init; }

    public required ParticipantId Asker { get; init; }

    public required RequestStatus Status { get; init; }

    public required string Question { get; init; }

    public required string Context { get; init; }

    public required IReadOnlyList<DecisionOption> Options { get; init; }

    public required string? Recommendation { get; init; }

    public required IReadOnlyList<ParticipantId> Deciders { get; init; }

    public required IReadOnlyList<ParticipantId> Consulted { get; init; }

    public required DecisionRule Rule { get; init; }

    public required DateTimeOffset? Deadline { get; init; }

    public required DeadlineOutcome DeadlineOutcome { get; init; }

    public required IReadOnlyList<Comment> Comments { get; init; }

    public required IReadOnlyList<Verdict> Verdicts { get; init; }

    /// <summary>The id of the chosen option once decided, otherwise null.</summary>
    public required string? DecidedOptionId { get; init; }

    public required DateTimeOffset? DecidedAt { get; init; }

    /// <summary>When an <see cref="DeadlineOutcome.Escalate"/> deadline was found passed, otherwise null.</summary>
    public required DateTimeOffset? EscalatedAt { get; init; }

    /// <summary>True when the asker decided the escalated request.</summary>
    public required bool DecidedByAsker { get; init; }

    /// <summary>The current decision round: 1 for a new request, raised by each reopen.</summary>
    public int Round { get; init; } = 1;

    /// <summary>The decided rounds before <see cref="Round"/>, in strictly rising order, each from 1 to Round - 1 (a
    /// round that ended without a decision has none).</summary>
    public IReadOnlyList<DecisionRound> PastRounds { get; init; } = [];

    /// <summary>The earlier decision this request supersedes, or null.</summary>
    public DecisionRef? Supersedes { get; init; }

    /// <summary>The Context note and <c>?d</c> question the request came from, or null. Kept on this instance only:
    /// the <c>request</c> message to peers does not carry it.</summary>
    public ContextSource? ContextSource { get; init; }

    /// <summary>The suggestions taken for the request (job 826), oldest first; none in a draft.</summary>
    public IReadOnlyList<Suggestion> Suggestions { get; init; } = [];

    /// <summary>When the asker last accepted a pro or con change in the current round, or null.</summary>
    public DateTimeOffset? ArgumentsChangedAt { get; init; }
}
