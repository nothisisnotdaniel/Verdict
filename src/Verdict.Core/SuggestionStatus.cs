namespace Verdict.Core;

/// <summary>Where a <see cref="Suggestion"/> stands: waiting for the asker, accepted or rejected, or (on the author's
/// copy only) dropped by the asker because the author was at the cap of pending suggestions (job 996).</summary>
public enum SuggestionStatus
{
    Pending,
    Accepted,
    Rejected,
    Dropped,
}
