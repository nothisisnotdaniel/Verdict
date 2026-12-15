namespace Verdict.Core;

/// <summary>Where a decision request is in its lifecycle: draft, open, then decided, undecided or withdrawn.</summary>
public enum RequestStatus
{
    Draft,
    Open,
    Decided,
    Undecided,
    Withdrawn,
}
