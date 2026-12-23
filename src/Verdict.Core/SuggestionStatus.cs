namespace Verdict.Core;

/// <summary>Where a <see cref="Suggestion"/> stands: waiting for the asker, accepted or rejected.</summary>
public enum SuggestionStatus
{
    Pending,
    Accepted,
    Rejected,
}
