using Verdict.Core;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>Suggestions (job 826, docs/desktop.md, "Suggestions"): a decider or consulted person sends the proposer a
/// signed <c>suggestion</c> to change an option, pro or con; the proposer accepts it (the change is applied, saved and
/// sent to every participant as an update) or rejects it, and either way sends a <c>suggestion-answer</c> to the
/// author.</summary>
public sealed partial class RequestService
{
    public const string SuggestionTooLarge = "The suggestion is too large to send.";
    public const string SuggestionNotProposed = "The suggestion is for a request this instance did not propose.";
    public const string SuggestionAnswerUnknown = "The suggestion answer is for an unknown request.";

    /// <summary>A participant suggests a change of the open request: the model checks it on the copy
    /// (<see cref="DecisionRequest.Suggest"/>), one sealed <c>suggestion</c> goes to the proposer and the copy keeps it
    /// as pending. The model's refusals come back as their text; at <see cref="MaxPendingSuggestions"/> own pending
    /// suggestions it is <see cref="SuggestionCapSender"/> (job 996).</summary>
    public string? Suggest(string key, SuggestionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        using (FolderChange change = BeginChange())
        {
            if (change.Refusal is not null)
            {
                return change.Refusal;
            }

            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            if (EndedText(stored) is { } ended)
            {
                return ended;
            }

            // The participant's cap counts what its copy holds: its own pending suggestions (job 996).
            if (stored.Record.Suggestions.Count(
                suggestion => suggestion.Author == own && suggestion.Status == SuggestionStatus.Pending)
                >= MaxPendingSuggestions)
            {
                return SuggestionCapSender;
            }

            SuggestionEdit edit;
            try
            {
                edit = EditOf(draft);
            }
            catch (ArgumentException)
            {
                return "The suggestion names an unknown option or argument.";
            }

            string? reason = string.IsNullOrWhiteSpace(draft.Reason) ? null : draft.Reason;
            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            string id = NewId();
            try
            {
                request.Suggest(own, id, edit, reason);
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            byte[] payload = SuggestionMessages.Payload(request.Id, id, edit, reason);
            OutboxItem? item = Seal(request.Asker, SuggestionMessages.Kind, payload, time.GetUtcNow());
            if (item is null)
            {
                return SuggestionTooLarge;
            }

            StoredRequest next = With(stored, request.ToRecord(), stored.Revision, stored.Answered, stored.OwnVerdict);
            string? failed = Commit(Replace(stored, next), [item]);
            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>Why the proposer cannot accept the suggestion <paramref name="id"/> of the request under
    /// <paramref name="key"/> (<see cref="DecisionRequest.CheckSuggestion"/>), or null when it can. Changes
    /// nothing.</summary>
    public string? CheckSuggestion(string key, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            return stored is null
                ? "The request is not known."
                : DecisionRequest.FromRecord(stored.Record, time).CheckSuggestion(own, id);
        }
    }

    /// <summary>The proposer accepts a pending suggestion: a due deadline is applied first; the change is saved and
    /// sent as an update to every participant, and a <c>suggestion-answer</c> goes to the author. An option change
    /// starts a new round, so it stores the accept time as the reopen time and the earlier round's reminder counts no
    /// more. The model's refusals come back as their text.</summary>
    public string? AcceptSuggestion(string key, string id)
    {
        return Answer(key, id, true, null);
    }

    /// <summary>The proposer rejects a pending suggestion with an optional note: it is saved and only the
    /// <c>suggestion-answer</c> goes to the author (the request itself does not change, so no update is
    /// sent).</summary>
    public string? RejectSuggestion(string key, string id, string? note)
    {
        return Answer(key, id, false, string.IsNullOrWhiteSpace(note) ? null : note);
    }

    private static SuggestionEdit EditOf(SuggestionDraft draft)
    {
        SuggestionChange change = draft.Change;
        bool option = change == SuggestionChange.AddOption;
        bool drop = change is SuggestionChange.DropOption or SuggestionChange.DropPro or SuggestionChange.DropCon;
        bool indexed = change is SuggestionChange.DropPro or SuggestionChange.DropCon
            or SuggestionChange.ChangePro or SuggestionChange.ChangeCon;
        bool add = change is SuggestionChange.AddPro or SuggestionChange.AddCon;
        return new SuggestionEdit(
            change,
            option ? null : draft.OptionId,
            indexed ? draft.Index : null,
            option || add ? null : draft.Old,
            drop ? null : draft.Text,
            option ? Lines(draft.Pros) : null,
            option ? Lines(draft.Cons) : null);
    }

    private string? Answer(string key, string id, bool accepted, string? note)
    {
        ArgumentNullException.ThrowIfNull(id);
        using (FolderChange change = BeginChange())
        {
            if (change.Refusal is not null)
            {
                return change.Refusal;
            }

            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            string? due = ApplyDueDeadline(stored, out StoredRequest current);
            if (due is not null)
            {
                return due;
            }

            stored = current;
            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            try
            {
                if (accepted)
                {
                    request.AcceptSuggestion(own, id);
                }
                else
                {
                    request.RejectSuggestion(own, id, note);
                }
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            Suggestion answered = request.Suggestions.First(
                suggestion => string.Equals(suggestion.Id, id, StringComparison.Ordinal));
            DateTimeOffset now = time.GetUtcNow();
            byte[] payload = SuggestionAnswerMessages.Payload(request.Id, id, accepted, note);
            OutboxItem? item = Seal(answered.Author, SuggestionAnswerMessages.Kind, payload, now);
            if (item is null)
            {
                return TooLarge;
            }

            string? failed;
            if (accepted)
            {
                DateTimeOffset? reopened = answered.Edit.ChangesOptions ? now : null;
                failed = CommitChange(stored, request, null, reopened, extra: [item]);
            }
            else
            {
                StoredRequest next = With(
                    stored, request.ToRecord(), stored.Revision, stored.Answered, stored.OwnVerdict);
                failed = Commit(Replace(stored, next), [item]);
            }

            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>A suggestion for a request this instance proposed, taken once per id: a due deadline is applied
    /// first, then the model takes it (<see cref="DecisionRequest.Suggest"/>: open request, a decider or consulted
    /// author, a new id, known options and arguments) and it is saved within the inbound byte budget. Nothing is sent
    /// until the proposer answers. A sender that already has <see cref="MaxPendingSuggestions"/> pending suggestions
    /// on the request is refused with <see cref="SuggestionCapReceived"/> and sent one <c>cap-refusal</c> (job
    /// 996).</summary>
    private string? ReceiveSuggestion(ParticipantId sender, byte[] payload)
    {
        SuggestionPayload suggestion = SuggestionMessages.Read(payload);
        StoredRequest? stored = Find(own, suggestion.RequestId);
        if (stored is null)
        {
            return SuggestionNotProposed;
        }

        if (stored.Record.Suggestions.Any(
            taken => string.Equals(taken.Id, suggestion.SuggestionId, StringComparison.Ordinal)))
        {
            return "The suggestion was already taken.";
        }

        // Counted by the verified sender; an answered (or dropped) suggestion frees its slot (job 996).
        if (stored.Record.Suggestions.Count(
            taken => taken.Author == sender && taken.Status == SuggestionStatus.Pending) >= MaxPendingSuggestions)
        {
            NoticeCap(sender, stored.Record.Id, CapRefusalMessages.Suggestion, suggestion.SuggestionId);
            return SuggestionCapReceived;
        }

        stored = ApplyDueDeadlineOrThrow(stored);

        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        request.Suggest(sender, suggestion.SuggestionId, suggestion.Edit, suggestion.Reason);
        StoredRequest next = With(stored, request.ToRecord(), stored.Revision, stored.Answered, stored.OwnVerdict);
        CommitOrThrow(Replace(stored, next), [], inboundStoreBytes);
        return null;
    }

    /// <summary>The proposer's answer to one of this instance's pending suggestions of a known request; it is kept on
    /// the copy (<see cref="DecisionRequest.RecordAnswer"/>) within the proposer's share.</summary>
    private string? ReceiveSuggestionAnswer(ParticipantId sender, byte[] payload)
    {
        SuggestionAnswerPayload answer = SuggestionAnswerMessages.Read(payload);
        StoredRequest? stored = Find(sender, answer.RequestId);
        if (stored is null || sender == own)
        {
            return SuggestionAnswerUnknown;
        }

        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        request.RecordAnswer(answer.SuggestionId, answer.Accepted, answer.Note);
        StoredRequest next = With(stored, request.ToRecord(), stored.Revision, stored.Answered, stored.OwnVerdict);
        if (OverShare(sender, stored, next))
        {
            return AskerShareFull;
        }

        CommitOrThrow(Replace(stored, next), [], inboundStoreBytes);
        return null;
    }

    private SuggestionView SuggestionViewOf(DecisionRequest request, Suggestion suggestion)
    {
        DecisionOption? option = suggestion.OptionId is null
            ? null
            : request.Options.FirstOrDefault(
                item => string.Equals(item.Id, suggestion.OptionId, StringComparison.Ordinal));
        bool pending = suggestion.Status == SuggestionStatus.Pending;
        return new SuggestionView
        {
            Id = suggestion.Id,
            AuthorName = NameOf(suggestion.Author),
            AuthorVerified = IsVerified(suggestion.Author),
            AuthorRemoved = IsRemoved(suggestion.Author),
            At = suggestion.At,
            Change = suggestion.Change,
            OptionTitle = option?.Title
                ?? (suggestion.Change is SuggestionChange.DropOption or SuggestionChange.RenameOption
                    ? suggestion.Old
                    : null),
            Old = suggestion.Old,
            Text = suggestion.Text,
            Pros = suggestion.Pros,
            Cons = suggestion.Cons,
            Reason = suggestion.Reason,
            Status = suggestion.Status,
            Note = suggestion.Note,
            Refusal = request.Asker == own && pending ? request.CheckSuggestion(own, suggestion.Id) : null,
        };
    }
}
