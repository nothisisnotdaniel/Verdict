namespace Verdict.Core;

/// <summary>
/// A change to the options, pros or cons of an open request that a decider or consulted person suggested to the
/// asker (job 826): its id (unique within the request), author, when it was taken, the <see cref="Edit"/>, an
/// optional reason, and whether the asker accepted or rejected it (with an optional note on a rejection). Text is
/// stored as given (untrusted; cleaned where shown).
/// </summary>
public sealed class Suggestion
{
    public Suggestion(
        string id,
        ParticipantId author,
        DateTimeOffset at,
        SuggestionEdit edit,
        string? reason,
        SuggestionStatus status = SuggestionStatus.Pending,
        string? note = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(edit);
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        if (note is not null && status != SuggestionStatus.Rejected)
        {
            throw new ArgumentException("Only a rejected suggestion has a note.", nameof(note));
        }

        Id = id;
        Author = author;
        At = at;
        Edit = edit;
        Reason = reason;
        Status = status;
        Note = note;
    }

    public string Id { get; }

    public ParticipantId Author { get; }

    /// <summary>When the suggestion was made or taken (from the <see cref="TimeProvider"/>).</summary>
    public DateTimeOffset At { get; }

    public SuggestionEdit Edit { get; }

    public SuggestionChange Change => Edit.Change;

    public string? OptionId => Edit.OptionId;

    public int? Index => Edit.Index;

    public string? Old => Edit.Old;

    public string? Text => Edit.Text;

    public IReadOnlyList<string> Pros => Edit.Pros;

    public IReadOnlyList<string> Cons => Edit.Cons;

    /// <summary>Why the participant suggests it, or null.</summary>
    public string? Reason { get; }

    public SuggestionStatus Status { get; }

    /// <summary>The asker's note on a rejection, or null.</summary>
    public string? Note { get; }

    /// <summary>This suggestion, answered.</summary>
    public Suggestion Answered(bool accepted, string? note)
    {
        return new Suggestion(
            Id,
            Author,
            At,
            Edit,
            Reason,
            accepted ? SuggestionStatus.Accepted : SuggestionStatus.Rejected,
            accepted ? null : note);
    }

    /// <summary>This suggestion, dropped by the asker over the cap (no note).</summary>
    public Suggestion Dropped()
    {
        return new Suggestion(Id, Author, At, Edit, Reason, SuggestionStatus.Dropped);
    }
}
