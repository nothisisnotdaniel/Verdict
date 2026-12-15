namespace Verdict.Core;

/// <summary>What happens when an open request's deadline passes.</summary>
public enum DeadlineOutcome
{
    /// <summary>The request closes as <see cref="RequestStatus.Undecided"/>.</summary>
    CloseUndecided,

    /// <summary>The request stays open; escalation itself arrives with a later job.</summary>
    Escalate,
}
