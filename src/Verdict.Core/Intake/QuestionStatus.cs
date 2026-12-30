using Verdict.Core.Messages;

namespace Verdict.Core.Intake;

/// <summary>How a question that came from Context stands in Verdict (docs/context-status.md).</summary>
public enum QuestionState
{
    /// <summary>Taken from the intake folder, not sent yet.</summary>
    Draft,

    /// <summary>Sent; the deciders can answer (also after an escalated deadline).</summary>
    Open,

    Decided,

    /// <summary>The deadline passed without a decision.</summary>
    Undecided,

    Withdrawn,

    /// <summary>Decided, and a later request that supersedes this decision has been decided too.</summary>
    Superseded,

    /// <summary>The draft was discarded in Verdict and never sent.</summary>
    Discarded,
}

/// <summary>The status of one request or draft that came from Context: its source, id, round and state, and for an
/// open one the counts and the due date. It holds no text of the request and no names. The constructor refuses, with an
/// <see cref="ArgumentException"/>, everything <see cref="QuestionStatuses.Read"/> refuses.</summary>
public sealed class QuestionStatus
{
    /// <param name="request">The request id (<see cref="StrictJson.IsId"/>).</param>
    /// <param name="verdictsGiven">Open only: the current verdicts of this round; otherwise null.</param>
    /// <param name="verdictsNeeded">Open only: the number of deciders; otherwise null.</param>
    /// <param name="due">Open only: the deadline, or null for none.</param>
    public QuestionStatus(
        ContextSource source,
        string request,
        int round,
        QuestionState state,
        int? verdictsGiven,
        int? verdictsNeeded,
        DateTimeOffset? due,
        DateTimeOffset updated)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(round);
        if (!StrictJson.IsId(request))
        {
            throw new ArgumentException("The request id is not valid.", nameof(request));
        }

        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (state == QuestionState.Open)
        {
            if (verdictsGiven is not { } given || verdictsNeeded is not { } needed
                || needed < 1 || given < 0 || given > needed)
            {
                throw new ArgumentException("The verdict counts are not valid.", nameof(verdictsGiven));
            }
        }
        else if (verdictsGiven is not null || verdictsNeeded is not null || due is not null)
        {
            throw new ArgumentException("Only an open question has verdict counts and a due date.", nameof(state));
        }

        Source = source;
        Request = request;
        Round = round;
        State = state;
        VerdictsGiven = verdictsGiven;
        VerdictsNeeded = verdictsNeeded;
        Due = due;
        Updated = updated;
    }

    /// <summary>The Context note and the key of its open <c>?d</c> question.</summary>
    public ContextSource Source { get; }

    /// <summary>The request's id in Verdict; also the stem of the file name.</summary>
    public string Request { get; }

    public int Round { get; }

    public QuestionState State { get; }

    public int? VerdictsGiven { get; }

    public int? VerdictsNeeded { get; }

    public DateTimeOffset? Due { get; }

    /// <summary>When Verdict wrote this status.</summary>
    public DateTimeOffset Updated { get; }

    /// <summary>True when <paramref name="other"/> says the same; <see cref="Updated"/> is not compared.</summary>
    public bool SaysTheSameAs(QuestionStatus other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(Source.Note, other.Source.Note, StringComparison.Ordinal)
            && string.Equals(Source.QuestionKey, other.Source.QuestionKey, StringComparison.Ordinal)
            && string.Equals(Request, other.Request, StringComparison.Ordinal)
            && Round == other.Round
            && State == other.State
            && VerdictsGiven == other.VerdictsGiven
            && VerdictsNeeded == other.VerdictsNeeded
            && Due == other.Due;
    }
}
