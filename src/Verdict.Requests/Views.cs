using Verdict.Core;

namespace Verdict.Requests;

/// <summary>A peer as the Peers page lists it. <see cref="Name"/> is peer text (shown through
/// <see cref="SafeText.OneLine"/>).</summary>
public sealed class PeerView
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The fingerprint of the peer's signing and sealing key
    /// (<see cref="Core.Identity.Fingerprint.Of(Core.Identity.PublicIdentity)"/>).</summary>
    public required string Fingerprint { get; init; }

    /// <summary>True when the user marked the peer Verified (advisory).</summary>
    public required bool Verified { get; init; }
}

/// <summary>The invite made last, as the Peers page shows it (memory only), until it expires or is used.</summary>
public sealed class InviteView
{
    /// <summary>The code the user shares: <c>verdict-invite-v2.&lt;secret&gt;.&lt;check&gt;</c>.</summary>
    public required string Code { get; init; }

    /// <summary>When the invite stops working, on the app's clock.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>One option of a shown request. Title, pros and cons are peer text.</summary>
public sealed class OptionView
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<string> Pros { get; init; }

    public required IReadOnlyList<string> Cons { get; init; }

    public required bool Recommended { get; init; }
}

/// <summary>One comment of a shown request. Author name and text are peer text.</summary>
public sealed class CommentView
{
    public required string AuthorName { get; init; }

    /// <summary>True when the author is a peer marked Verified.</summary>
    public required bool AuthorVerified { get; init; }

    /// <summary>True when the author is a peer that was removed (and not added again): the name is the last one
    /// known.</summary>
    public bool AuthorRemoved { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Text { get; init; }
}

/// <summary>Where the request message to one participant stands.</summary>
public enum DeliveryState
{
    /// <summary>The proposer itself: nothing to deliver.</summary>
    None,
    NotYetDelivered,
    Delivered,
    Failed,
}

/// <summary>One participant of a shown request: name (peer text), role, delivery of the request (proposer only),
/// comment count and, for a decider, the answer: for the proposer "Waiting" or the option title of the current
/// verdict; for a participant only "Answered" or "Waiting".</summary>
public sealed class ParticipantView
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>"Decider" or "Consulted".</summary>
    public required string Role { get; init; }

    public required bool IsMe { get; init; }

    /// <summary>True when the participant is a peer marked Verified (never this instance).</summary>
    public required bool Verified { get; init; }

    /// <summary>True when the participant is a peer that was removed (and not added again): the name is the last one
    /// known.</summary>
    public bool Removed { get; init; }

    public required DeliveryState Delivery { get; init; }

    public required int CommentCount { get; init; }

    /// <summary>For a decider: "Waiting", "Answered" (participant view) or the chosen option's title (proposer view,
    /// peer text); null for a consulted person and for a decider of a withdrawn request who has not
    /// answered.</summary>
    public required string? Answer { get; init; }

    /// <summary>True for a decider whose verdict the proposer holds (proposer view) or whom the proposer's latest
    /// update lists as answered (participant view); false for a consulted person.</summary>
    public required bool HasAnswered { get; init; }
}

/// <summary>A request as the pages show it.</summary>
public sealed class RequestView
{
    /// <summary>Unique per instance: the proposer's id and the request id.</summary>
    public required string Key { get; init; }

    public required string Id { get; init; }

    public required bool IsMine { get; init; }

    public required string AskerName { get; init; }

    /// <summary>True when the proposer is a peer marked Verified (never this instance).</summary>
    public required bool AskerVerified { get; init; }

    /// <summary>True when the proposer is a peer that was removed (and not added again): the name is the last one
    /// known.</summary>
    public bool AskerRemoved { get; init; }

    /// <summary>True when the received open request ended here: its proposer was removed, or came back after the
    /// deadline closed it (docs/requests.md, "Removing a peer"). <see cref="VerdictBlocked"/> says why.</summary>
    public bool Ended { get; init; }

    public required RequestStatus Status { get; init; }

    public required string Question { get; init; }

    public required string Context { get; init; }

    public required DecisionRule Rule { get; init; }

    /// <summary>The deadline to show, or null when there is none or the request is withdrawn.</summary>
    public required DateTimeOffset? Deadline { get; init; }

    public required DateTimeOffset At { get; init; }

    public required long Revision { get; init; }

    public required IReadOnlyList<OptionView> Options { get; init; }

    public required IReadOnlyList<CommentView> Comments { get; init; }

    public required IReadOnlyList<ParticipantView> Participants { get; init; }

    /// <summary>The decided option's title (peer text), or null.</summary>
    public required string? DecidedTitle { get; init; }

    /// <summary>The id of the decided option, to mark its card; null while the request is open.</summary>
    public required string? DecidedId { get; init; }

    /// <summary>True when this instance is a decider of the request.</summary>
    public required bool IsDecider { get; init; }

    /// <summary>True when this instance may comment now (open and a participant).</summary>
    public required bool CanComment { get; init; }

    /// <summary>Why the verdict control is disabled, or null when a verdict can be given now.</summary>
    public required string? VerdictBlocked { get; init; }

    /// <summary>The title of the option this instance chose, or null.</summary>
    public required string? OwnVerdictTitle { get; init; }

    /// <summary>The id of the option this instance chose, or null.</summary>
    public required string? OwnVerdictId { get; init; }

    /// <summary>True when this instance sent its verdict, the proposer's latest update does not list it as answered
    /// and the rule allows a verdict now: it may send the same verdict again (for example after the proposer dropped
    /// it because its clock had not yet passed the deadline).</summary>
    public required bool CanResend { get; init; }

    /// <summary>True when the proposer escalated the open request at its deadline.</summary>
    public required bool Escalated { get; init; }

    /// <summary>True when this instance is a decider of the open request with no verdict sent and a reminder is due:
    /// the proposer's reminder came (participant), or the reminder time has come (the proposer as decider).</summary>
    public required bool ReminderDue { get; init; }

    /// <summary>True when this instance proposed the request, it is open and escalated: the proposer decides.</summary>
    public required bool CanDecideAsAsker { get; init; }

    /// <summary>The Context note the request was pushed from (untrusted text), or null.</summary>
    public required string? ContextNote { get; init; }

    /// <summary>The key of the <c>?d</c> question in that note, or null.</summary>
    public required string? ContextKey { get; init; }

    /// <summary>The request's decision round (1 until it is reopened).</summary>
    public required int Round { get; init; }

    /// <summary>The decided rounds before the current one, oldest first.</summary>
    public required IReadOnlyList<PastRoundView> PastRounds { get; init; }

    /// <summary>True when this instance proposed the request and it is decided: the proposer may reopen it.</summary>
    public required bool CanReopen { get; init; }

    /// <summary>True when this instance proposed the request and it is open: the proposer may withdraw it.</summary>
    public required bool CanWithdraw { get; init; }

    /// <summary>When the request was decided, or null while it is not.</summary>
    public required DateTimeOffset? DecidedAt { get; init; }

    /// <summary>True when the proposer decided it after escalation.</summary>
    public required bool DecidedByAsker { get; init; }

    /// <summary>Who decided, where this instance holds the verdicts (the proposer): the deciders whose current verdict
    /// names the decided option, or the proposer when it decided as proposer. Empty for a participant (the update does
    /// not carry the verdicts) and while the request is not decided.</summary>
    public required IReadOnlyList<DecidedByView> DecidedBy { get; init; }

    /// <summary>The suggestions (job 826): every one on the proposer's instance, only this instance's own on a
    /// participant's copy; oldest first.</summary>
    public required IReadOnlyList<SuggestionView> Suggestions { get; init; }

    /// <summary>True when this instance decides or is consulted (not the proposer) and the request is open: the page
    /// shows the suggest controls.</summary>
    public required bool CanSuggest { get; init; }

    /// <summary>True when this instance proposed the request and it is open: the page offers Accept and Reject on
    /// each pending suggestion.</summary>
    public required bool CanAnswerSuggestions { get; init; }

    /// <summary>When the proposer last accepted a pro or con change in this round, or null.</summary>
    public required DateTimeOffset? ArgumentsChangedAt { get; init; }

    /// <summary>Participant only: when the proposer's <c>cap-refusal</c> for each of this instance's dropped comments
    /// was taken (job 996), oldest first; empty on the proposer's instance.</summary>
    public IReadOnlyList<DateTimeOffset> DroppedComments { get; init; } = [];
}

/// <summary>One suggestion of a shown request (job 826). Titles, arguments, reason and note are peer text.</summary>
public sealed class SuggestionView
{
    public required string Id { get; init; }

    public required string AuthorName { get; init; }

    /// <summary>True when the author is a peer marked Verified (never this instance).</summary>
    public required bool AuthorVerified { get; init; }

    /// <summary>True when the author is a peer that was removed (and not added again): the name is the last one
    /// known.</summary>
    public bool AuthorRemoved { get; init; }

    public required DateTimeOffset At { get; init; }

    public required SuggestionChange Change { get; init; }

    /// <summary>The current title of the option the change is about, else <see cref="SuggestionEdit.Old"/> for a
    /// drop or rename, else null (a new option, or an option that is gone).</summary>
    public required string? OptionTitle { get; init; }

    /// <summary>The option title, pro or con the participant saw (drop, rename, change), or null.</summary>
    public required string? Old { get; init; }

    /// <summary>The new title, pro or con, or null for a drop.</summary>
    public required string? Text { get; init; }

    public required IReadOnlyList<string> Pros { get; init; }

    public required IReadOnlyList<string> Cons { get; init; }

    public required string? Reason { get; init; }

    public required SuggestionStatus Status { get; init; }

    /// <summary>The proposer's note on a rejection, or null.</summary>
    public required string? Note { get; init; }

    /// <summary>On the proposer's instance, why Accept is refused for this pending suggestion
    /// (<see cref="DecisionRequest.CheckSuggestion"/>), or null when it can be accepted.</summary>
    public required string? Refusal { get; init; }
}

/// <summary>One person who decided a request, as the proposer sees it. Name and reason are peer text.</summary>
public sealed class DecidedByView
{
    public required string Name { get; init; }

    /// <summary>True when the person is a peer marked Verified (never this instance).</summary>
    public required bool Verified { get; init; }

    /// <summary>True when the person is a peer that was removed (and not added again): the name is the last one
    /// known.</summary>
    public bool Removed { get; init; }

    /// <summary>The reason given with the verdict, or null (none given, or the proposer decided).</summary>
    public required string? Reason { get; init; }
}

/// <summary>One decided round of a reopened request.</summary>
public sealed class PastRoundView
{
    public required int Round { get; init; }

    /// <summary>The title of the option decided in that round.</summary>
    public required string Title { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }
}

/// <summary>What the Propose page sends: the form's fields as typed.</summary>
public sealed class ProposeDraft
{
    /// <summary>The key of the stored draft (a question pushed from Context) this form completes, or null for a new
    /// request.</summary>
    public string? DraftKey { get; set; }

    public string Question { get; set; } = "";

    public string Context { get; set; } = "";

    public List<OptionDraft> Options { get; } = [new OptionDraft(), new OptionDraft()];

    /// <summary>The index of the recommended option, or null.</summary>
    public int? Recommended { get; set; }

    /// <summary>Participant ids (peers' ids or the own id), in the order chosen.</summary>
    public List<string> Deciders { get; } = [];

    public List<string> Consulted { get; } = [];

    public DecisionRule Rule { get; set; } = DecisionRule.SingleOwner;

    public DateTimeOffset? Deadline { get; set; }

    public DeadlineOutcome Outcome { get; set; } = DeadlineOutcome.CloseUndecided;

    /// <summary>The key of the decided request (proposed by this instance) this one supersedes, or null.</summary>
    public string? Supersedes { get; set; }

    /// <summary>The round of <see cref="Supersedes"/> that was chosen; <see cref="RequestService.Send"/> refuses when
    /// that request is no longer decided in this round.</summary>
    public int SupersedesRound { get; set; }

    /// <summary>The Propose form filled from a stored draft: its question, context, options (pros and cons one per
    /// line; at least two rows, blank ones added), recommendation, people, rule and deadline. The texts are pushed, so
    /// untrusted: they come cleaned (<see cref="SafeText"/>), and the form sends what it shows.</summary>
    public static ProposeDraft From(RequestView draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ProposeDraft form = new()
        {
            DraftKey = draft.Key,
            Question = SafeText.Clean(draft.Question),
            Context = SafeText.Clean(draft.Context),
            Rule = draft.Rule,
            Deadline = draft.Deadline,
        };
        form.Options.Clear();
        foreach (OptionView option in draft.Options)
        {
            form.Options.Add(new OptionDraft
            {
                Title = SafeText.OneLine(option.Title),
                Pros = string.Join("\n", option.Pros.Select(SafeText.OneLine)),
                Cons = string.Join("\n", option.Cons.Select(SafeText.OneLine)),
            });
        }

        while (form.Options.Count < 2)
        {
            form.Options.Add(new OptionDraft());
        }

        int recommended = draft.Options.ToList().FindIndex(option => option.Recommended);
        form.Recommended = recommended >= 0 ? recommended : null;
        foreach (ParticipantView participant in draft.Participants)
        {
            (participant.Role == "Decider" ? form.Deciders : form.Consulted).Add(participant.Id);
        }

        return form;
    }
}

/// <summary>One option on the Propose page; pros and cons one per line.</summary>
public sealed class OptionDraft
{
    public string Title { get; set; } = "";

    public string Pros { get; set; } = "";

    public string Cons { get; set; } = "";
}

/// <summary>What the suggest form of the Request page sends (job 826): the change, the option and pro or con it is
/// about (with the text shown, so a stale suggestion is refused), the new text, a new option's pros and cons one per
/// line, and an optional reason. Fields the change does not use are left as they are and ignored.</summary>
public sealed class SuggestionDraft
{
    public SuggestionChange Change { get; set; }

    public string? OptionId { get; set; }

    public int? Index { get; set; }

    public string? Old { get; set; }

    public string Text { get; set; } = "";

    public string Pros { get; set; } = "";

    public string Cons { get; set; } = "";

    public string Reason { get; set; } = "";
}
