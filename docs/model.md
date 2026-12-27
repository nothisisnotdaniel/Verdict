# Decision model

The core model of Verdict lives in `src/Verdict.Core/` (namespace `Verdict.Core`). It has no UI, no host code and no
packages, because Context references it. Signing, keys, wire format, relay, reminders, escalation, outputs and
reopen/supersede come with later backlog items; this page covers only what the model does today.

## Types

| Type | What it is |
|------|------------|
| `DecisionRequest` | A question that needs deciding and its lifecycle. Constructed with a non-blank request id, the asker's `ParticipantId` and a `System.TimeProvider`. The asker is fixed (no setter). |
| `ParticipantId` | A participant (asker, decider, consulted person): a non-blank string, compared ordinally (case matters). For a peer it is `ParticipantId.FromSigningKey(key)`: the canonical base64url (no padding) of the 32-byte Ed25519 signing key, the same text as the relay mailbox ([identity.md](identity.md)). |
| `DecisionOption` | An option: a non-blank `Id` (what verdicts name), a `Title`, and lists of `Pros` and `Cons`. |
| `Comment` | `Author`, `At` (from the request's `TimeProvider`) and `Text`. |
| `Verdict` | `Decider`, `OptionId`, `At` (from the `TimeProvider`) and an optional `Reason`. |
| `DecisionRule` | `SingleOwner`, `AllAgree`, `Majority`, `ConsultThenOwner` (below). |
| `DeadlineOutcome` | `CloseUndecided` (default) or `Escalate` (below). |
| `RequestStatus` | `Draft`, `Open`, `Decided`, `Undecided`, `Withdrawn`. |
| `ContextSource` | Where a question came from in Context: the `Note` (1 to 255 characters, no control characters) and the `QuestionKey` of its open `?d` question (`[A-Za-z0-9._:-]{1,100}`); other values throw `ArgumentException`. Output channels hand it back ([outputs.md](outputs.md)). |
| `DecisionRound` | One decided round of a reopened request: `Round` (from 1), `DecidedOptionId`, `DecidedAt` and the `Verdicts` of that round. |
| `DecisionRef` | A decision of a request: `RequestId` (non-blank) and `Round` (1 or more). A record type: two refs with the same id and round are equal. |
| `DecisionException` | The one exception for a refused action. Its message is a fixed text naming the failed condition and never contains participant text. A refused action leaves the request unchanged. |

All text (question, context, option titles, pros, cons, comments, reasons) is stored exactly as given and never
interpreted: it is untrusted peer text, cleaned where it is shown. Bad arguments (null, a blank id, an undefined enum
value) throw the usual `ArgumentException` family; refused actions throw `DecisionException`.

`DecisionRequest` exposes `Id`, `Asker`, `Status`, `Question` and `Context` (both `""` at first), `Options`,
`Recommendation` (an option id or null), `Deciders`, `Consulted`, `Rule` (default `SingleOwner`), `Deadline`
(or null), `DeadlineOutcome`, `Comments` (in the order added), `Verdicts` (the current verdict of each decider who
gave one), `ContextSource` (null unless the question came from Context), once decided `DecidedOption` and
`DecidedAt`, `EscalatedAt` (when an `Escalate` deadline passed, else null) and `DecidedByAsker` (true when the asker
decided after escalation), `Round` (1 until reopened), `PastRounds` (the decided rounds before the current one, oldest
first) and `Supersedes` (the `DecisionRef` of an earlier decision this request replaces, or null).

## Rounds, reopen and supersede (job 709)

- `Reopen(now, deadline)` works only on a `Decided` request ("Only a decided request can be reopened."); a deadline
  at or before `now` is refused ("The deadline must be in the future."); null means no deadline. It adds the decided
  round (round, option id, decided at, verdicts) to `PastRounds`, raises `Round` by 1, clears `Verdicts`,
  `DecidedOption`, `DecidedAt`, `EscalatedAt` and `DecidedByAsker`, sets `Deadline` and returns to `Open`. Comments,
  options, participants, the rule and the deadline outcome stay. The new round is decided under the usual rules.
- `SetSupersedes(DecisionRef?)` is a draft edit; a ref with the request's own id is refused ("A request cannot
  supersede itself."). Only the asker's own decided requests are offered ([desktop.md](desktop.md)).
- `FromRecord` refuses ("The request record is not valid.") a round below 1, `PastRounds` that are not strictly
  rising, start below 1 or reach `Round` (since job 826 a round may end without a decision, so round 4 with past
  rounds 1 and 2 loads), a past round naming an unknown option, a past verdict by a non-decider, for an unknown option
  or a second one by the same decider, a draft with past rounds, and `Supersedes` naming the request itself.

`ToRecord()` gives a `RequestRecord` with every field, `ContextSource` included, and `FromRecord` carries it back,
so a pushed draft keeps its source through a restart and the send ([intake.md](intake.md)); the source is never
sent to peers.

## Suggestions (job 826)

A decider or consulted person can suggest a change of an open request's options and arguments; the asker accepts
or rejects it. `Suggestion` holds the id (16 random bytes, base64url, from the author), the author, the time, a
`SuggestionEdit`, an optional reason, the `SuggestionStatus` (`Pending`, `Accepted`, `Rejected`, and since job 996
`Dropped`) and the asker's optional note (only on a reject). `SuggestionEdit` is one of nine `SuggestionChange`s:

| Change | `OptionId` | `Index` | `Old` | `Text` | `Pros`, `Cons` |
|--------|-----------|---------|-------|--------|----------------|
| `AddOption` | null | null | null | the title | the new option's arguments |
| `DropOption` | the option | null | its title | null | empty |
| `RenameOption` | the option | null | its title | the new title | empty |
| `AddPro`, `AddCon` | the option | null | null | the argument | empty |
| `DropPro`, `DropCon` | the option | the argument's index | its text | null | empty |
| `ChangePro`, `ChangeCon` | the option | the argument's index | its text | the new text | empty |

Any other combination throws `ArgumentException`.

- `Suggest(author, id, edit, reason)` works only on an `Open` request ("The request is not open."), from a decider or
  consulted person other than the asker ("Only a decider or a consulted person can suggest a change."), with an id
  no suggestion of the request has yet ("The suggestion was already taken."), a title or argument that is not blank
  ("A suggestion needs text.") and an option and argument that exist and still hold `Old` ("The suggestion names an
  unknown option or argument."). It is stored as `Pending`. Each refusal is a `DecisionException` and changes
  nothing.
- `AcceptSuggestion(asker, id)` and `RejectSuggestion(asker, id, note)`: only the asker ("Only the asker can answer a
  suggestion."), on an open request, for a known ("The suggestion is not known.") and pending ("The suggestion was
  already answered.") suggestion. Accept is refused, and nothing changes, when the option or argument no longer holds
  `Old` ("The suggestion no longer matches the request."), when it would drop an option a past round decided ("The
  option was decided in an earlier round."), or when the options would break `Open`'s rules (at least two options,
  a title each, titles unique as `Open` compares them). `CheckSuggestion(asker, id)` returns that text or null and
  changes nothing.
- Accepting `AddOption` adds the option with the next free id `o<n>` (one above the highest `o<n>` in use, else
  `o1`); `DropOption` also clears a recommendation of that option. `AddOption`, `DropOption` and `RenameOption`
  start a new round: `Round` rises by 1 and `Verdicts` are cleared, but the round ended without a decision, so no past
  round is added; pending suggestions, comments, the deadline and escalation stay. A pro or con change keeps `Round`
  and `Verdicts` and sets `ArgumentsChangedAt` to the clock's now; every new round (and `Reopen`) clears it.
- `RecordAnswer(id, accepted, note)` keeps the asker's answer on a participant's copy: only for a known, pending
  suggestion ("The suggestion is not known.", "The suggestion was already answered.").
- `RecordDropped(id)` (job 996) marks a participant's own suggestion `Dropped`, with no note, when the asker dropped it
  over the cap: only for a known, pending suggestion (the same two texts). A dropped suggestion counts as answered:
  `AcceptSuggestion`, `RejectSuggestion`, `RecordAnswer` and `RecordDropped` refuse it ("The suggestion was already
  answered.").
- `FromRecord` refuses suggestions with a duplicate id, an author who is not a decider or consulted person, a note
  on a pending, accepted or dropped one, or any suggestion on a draft.
- `DecisionRecord.From` of a round 2 or later supersedes the request's last past round; with no past round (a
  new round after an accepted option change) it takes the request's own `Supersedes`.

## Draft edits

While `Draft`: `SetQuestion`, `SetContext`, `SetOptions` (replaces all options; option ids must be unique, ordinal,
or it throws), `SetRecommendation` (null clears), `SetDeciders`, `SetConsulted`, `SetRule`, `SetDeadline` (null
clears), `SetDeadlineOutcome` and `SetContextSource` (null clears). In any other status each of them throws
"The request can be changed only while it is a draft."

## Opening

`Open(now)` moves `Draft` to `Open`. It checks, in this order, and throws on the first failure:

| Condition | Message |
|-----------|---------|
| The question is not blank (whitespace only counts as blank). | The question is blank. |
| At least two options. | A request needs at least two options. |
| Every option title is non-blank. | Every option needs a title. |
| Titles are unique, compared trimmed and case-insensitively (ordinal ignore case). | Option titles must be unique. |
| The recommendation, if set, is the id of one of the options. | The recommendation is not one of the options. |
| At least one decider. | A request needs at least one decider. |
| Deciders are unique. | Deciders must be unique. |
| No one is both decider and consulted. | No one can be both decider and consulted. |
| `SingleOwner` and `ConsultThenOwner` have exactly one decider. | This rule needs exactly one decider. |
| `ConsultThenOwner` has at least one consulted person. | Consult-then-owner needs at least one consulted person. |
| The deadline, if set, is after `now` (a deadline equal to `now` fails). | The deadline must be in the future. |

The asker may also be a decider or consulted person; consulted people are not checked for duplicates.

## Comments and verdicts

- `AddComment(author, text)` while `Open`: the author must be the asker, a decider or a consulted person
  ("Only the asker, a decider or a consulted person can comment."), and the text must not be blank
  ("A comment needs text."). The time comes from the `TimeProvider`.
- `GiveVerdict(decider, optionId, reason = null)` while `Open`: only a named decider ("Only a decider can give a
  verdict."), only for an existing option id, matched ordinally ("The verdict names an unknown option."). A decider's
  later verdict replaces their earlier one, so there is one current verdict per decider. After recording it, the rule
  is evaluated over the current verdicts.

## Decision rules

| Rule | Decided when |
|------|--------------|
| `SingleOwner` | The one decider (the owner) gives a verdict: it decides at once with that option. |
| `AllAgree` | Every decider has a current verdict and all of them name the same option. A missing or differing verdict keeps it `Open`. |
| `Majority` | One option has the current verdicts of more than half of **all** deciders (not of those who voted): 2 of 3, 3 of 4, 3 of 5; 2 of 4 is not enough. Otherwise it stays `Open`. |
| `ConsultThenOwner` | The owner's verdict is accepted only once every consulted person has written at least one comment, or the deadline has passed (deadline at or before the `TimeProvider`'s now, even if `CheckDeadline` has not run). Until then it is refused ("The owner can decide only after every consulted person has commented or the deadline has passed.") and nothing is recorded. An accepted verdict decides at once. Comments from the asker or the owner do not count. |

The `ConsultThenOwner` meaning (the owner waits for every consulted comment or the deadline) is a design choice of
this job. On deciding, the request records `Status = Decided`, `DecidedOption` and `DecidedAt`, the time from the
`TimeProvider` when the deciding verdict was given.

## Deadline

`CheckDeadline(now)` on an `Open` request: when a deadline is set, it is at or before `now`, and the outcome is
`CloseUndecided`, the request moves to `Undecided`. With `Escalate` it stays `Open` and `EscalatedAt` is set to
`now` (once; a later check keeps the first time). No deadline or a future deadline changes nothing. An escalated
request still takes comments and verdicts, and a verdict that meets the rule still decides it.

`DecideAsAsker(asker, optionId)` on an escalated `Open` request: the asker picks any option; the request moves to
`Decided` with `DecidedOption`, `DecidedAt` (the `TimeProvider`'s now) and `DecidedByAsker` true. Refused: a request
that is not open ("The request is not open."), anyone but the asker ("Only the asker can decide after
escalation."), a request not escalated ("The request is not escalated."), an unknown option ("The verdict names an
unknown option.").

`DeadlineSchedule.ReminderAt(openedAt, deadline)` is the reminder time: the later of 24 hours before the deadline
and halfway between opening and the deadline (opened 72 h before: 48 h after opening; 10 h before: 5 h after).
The desktop app sends one reminder then ([desktop.md](desktop.md)).

## Transitions

| From | Action | To |
|------|--------|----|
| `Draft` | edits | `Draft` |
| `Draft` | `Open(now)` with every condition met | `Open` |
| `Draft` | `Withdraw()` | `Withdrawn` |
| `Open` | `AddComment`, a verdict that does not meet the rule | `Open` |
| `Open` | a verdict that meets the rule | `Decided` |
| `Open` | `CheckDeadline(now)` at or after a `CloseUndecided` deadline | `Undecided` |
| `Open` | `CheckDeadline(now)` at or after an `Escalate` deadline | `Open`, escalated |
| `Open`, escalated | `DecideAsAsker` | `Decided` |
| `Decided` | `Reopen(now, deadline)` | `Open`, next round |
| `Open` | `Withdraw()` | `Withdrawn` |

## Refused actions

Every refused action throws `DecisionException` and changes nothing.

| Status | Refused |
|--------|---------|
| `Draft` | `AddComment`, `GiveVerdict`, `CheckDeadline` ("The request is not open."); `Open` with a failed condition. |
| `Open` | Every edit; `Open` again; comments and verdicts that break the rules above; `DecideAsAsker` by anyone but the asker or before escalation. |
| `Decided` | As below, except `Reopen`. |
| `Undecided`, `Withdrawn` | `Reopen` ("Only a decided request can be reopened."), and as below. |
| `Decided`, `Undecided`, `Withdrawn` | Everything: `Open`, `Withdraw` ("Only a draft or open request can be withdrawn."), `AddComment`, `GiveVerdict`, `CheckDeadline`, `DecideAsAsker`, every edit. |
