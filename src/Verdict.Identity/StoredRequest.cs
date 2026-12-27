using Verdict.Core;

namespace Verdict.Identity;

/// <summary>One request as the desktop keeps it in <c>requests.json</c>: the request itself plus what the instance
/// knows around it (docs/desktop.md). For a request this instance asked, <see cref="Record"/> is the authority
/// (comments, every verdict); for one it received, it is the copy the asker's latest update gave (no verdicts),
/// <see cref="Answered"/> names the deciders who answered and <see cref="OwnVerdict"/> the option this instance
/// sent.</summary>
public sealed class StoredRequest
{
    /// <summary>The request.</summary>
    public required RequestRecord Record { get; init; }

    /// <summary>When this instance sent (asker) or first received (participant) the request.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>The asker's revision: raised by every change the asker sends as an update; a participant holds the
    /// revision of the last update it kept (0 before the first).</summary>
    public required long Revision { get; init; }

    /// <summary>Asker: the comment ids taken so far, per author, to drop a replayed comment. Participant: the ids of
    /// the comments this instance sent (job 996), so a <c>cap-refusal</c> can name one.</summary>
    public required IReadOnlyList<CommentKey> CommentIds { get; init; }

    /// <summary>Participant only: the deciders who gave a verdict, from the latest update.</summary>
    public required IReadOnlyList<ParticipantId> Answered { get; init; }

    /// <summary>Participant only: the option id of the verdict this instance sent, or null.</summary>
    public required string? OwnVerdict { get; init; }

    /// <summary>Asker only: the outbox item that carries the request to each participant.</summary>
    public required IReadOnlyList<Delivery> Deliveries { get; init; }

    /// <summary>The reminder: when the asker sent it to the deciders who had not answered (asker), or when this
    /// instance took the asker's reminder (decider); null before.</summary>
    public required DateTimeOffset? Reminded { get; init; }

    /// <summary>Asker only: when the asker reopened the request into its current round; null for round 1, for a
    /// request loaded from a file saved before version 5, and on a participant's copy.</summary>
    public required DateTimeOffset? Reopened { get; init; }

    /// <summary>Participant only: this instance's comments the asker dropped over the comment cap (job 996), each
    /// with the time the asker's <c>cap-refusal</c> was taken; empty on the asker's entries and for a file saved
    /// before version 7.</summary>
    public IReadOnlyList<DroppedComment> DroppedComments { get; init; } = [];
}

/// <summary>One of this instance's comments the asker dropped over the cap: its id and when the notice was
/// taken.</summary>
public sealed class DroppedComment
{
    public DroppedComment(string commentId, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrEmpty(commentId);
        CommentId = commentId;
        At = at;
    }

    public string CommentId { get; }

    public DateTimeOffset At { get; }
}

/// <summary>A comment id the asker took from one author; on a participant's copy, an id of a comment this instance
/// sent (job 996).</summary>
public sealed class CommentKey
{
    public CommentKey(ParticipantId author, string commentId)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentException.ThrowIfNullOrEmpty(commentId);
        Author = author;
        CommentId = commentId;
    }

    public ParticipantId Author { get; }

    public string CommentId { get; }
}

/// <summary>The outbox item that carries a request to one participant.</summary>
public sealed class Delivery
{
    public Delivery(ParticipantId participant, string outboxId)
    {
        ArgumentNullException.ThrowIfNull(participant);
        ArgumentException.ThrowIfNullOrEmpty(outboxId);
        Participant = participant;
        OutboxId = outboxId;
    }

    public ParticipantId Participant { get; }

    public string OutboxId { get; }
}
