# Messages

The payloads the desktop app (#5) seals in envelopes ([identity.md](identity.md)), in `src/Verdict.Core/Messages/`.
Every payload is UTF-8 JSON read strictly (`StrictJson`): exactly the listed properties, no duplicates, the right
types, enum values by their exact names, ids 1 to 64 base64url characters, depth at most 10. Any other payload throws
`IdentityException` with the reader's fixed text and nothing else; the model's refusals stay `DecisionException`.

| Kind | Sender to | Payload | Reader's text |
|------|-----------|---------|---------------|
| `request` | asker to each participant | `{"id","question","context","options":[{"id","title","pros":[],"cons":[]}],"recommendation","deciders":[ids],"consulted":[ids],"rule","deadline","outcome"}` | The request payload is not valid. |
| `comment` | participant to asker | `{"requestId","commentId","text"}` | The comment payload is not valid. |
| `update` | asker to each participant | `{"requestId","revision","status","decidedOption","decidedAt","comments":[{"author","at","text"}],"answered":[ids],"escalatedAt","decidedByAsker","round","deadline","pastRounds":[{"round","decidedOption","decidedAt"}]}` | The update payload is not valid. |
| `reminder` | asker to each decider without a verdict | `{"requestId"}` | The reminder payload is not valid. |
| `verdict` | decider to asker | `SignedVerdicts`: `{"requestId","round","optionId","reason"}` | see identity.md |
| `suggestion` | decider or consulted person to asker | `{"requestId","suggestionId","change","optionId","index","old","text","pros":[],"cons":[],"reason"}` | The suggestion payload is not valid. |
| `suggestion-answer` | asker to the suggestion's author | `{"requestId","suggestionId","accepted","note"}` | The suggestion answer payload is not valid. |
| `cap-refusal` | asker to a participant | `{"requestId","item","itemId"}` | The cap refusal payload is not valid. |
| `invite-reply` | invitee to inviter | `{"card","proof"}` | The invite reply payload is not valid. |

- `request`: `RequestMessages.Read(asker, payload, time)` gives the participant's copy: open, no comments or verdicts,
  the asker the envelope's sender. The model checks it as `Open` would (`DecisionRequest.FromRecord`).
- `comment`: the `commentId` is 16 random bytes, base64url; the asker takes each (author, commentId) once. The asker
  stamps the comment with its own clock.
- `verdict`: no id or counter, so the asker takes one verdict per decider and drops every later one. An identical
  repeat (same decider, round and option, a "Send again" or a replay) is dropped without counting; a changed one
  (another option) is counted as refused (see [desktop.md](desktop.md)).
- `update`: the revision starts at 1 and rises with every change the asker makes; a participant keeps only an
  update above the revision it holds. `answered` lists the deciders who gave a verdict, never their options; the
  status `Draft` and a revision below 1 are refused. `UpdatePayload.ApplyTo` replaces the copy's status, comments
  and decision ("The update is for another request." for another id), and `escalatedAt` and `decidedByAsker`
  (both required; refused when they could not come from the model: escalation without an `Escalate` deadline or
  before it, `decidedByAsker` without escalation or decision).
- `update` (job 709): `round` (1 or more), `deadline` (the request's deadline, so a reopened request's new deadline
  reaches the participants) and `pastRounds` (the decided rounds without their verdicts) are required. An update for
  an older round than the copy holds is refused ("The update is for an older round."). A participant that takes an
  update of a later round clears its own verdict choice and its reminder: it can give a verdict again.
- `verdict` (job 709): the round the decider answered; the asker drops a verdict for another round than the current
  one ("The verdict is for another round.", counted as refused).
- Upgrade (job 709): the verdict and update payloads now require `round` (and the update `deadline` and
  `pastRounds`), and older payloads are refused, so peers before and after job 709 refuse each other's verdicts and
  updates. Upgrade every peer of a group together.
- `invite-reply` (job 749, `InviteReplyMessages`): `card` is the invitee's own peer card text (1 to 512
  characters), `proof` the 43 base64url characters of `InviteCode.ReplyProof` over the card's UTF-8 bytes (32
  bytes, canonical). It is the only kind the desktop app reads from a sender outside its peer book, and only
  while an invite is open ([desktop.md](desktop.md), "Inbound rules"; [identity.md](identity.md), "Invite code").
- `suggestion` (job 826, `SuggestionMessages`): `change` is a `SuggestionChange` name; the other edit fields must fit
  it as `SuggestionEdit` requires ([model.md](model.md), "Suggestions"): for example `optionId` set on `AddOption`,
  `index` null on `DropPro`, a negative index, or `pros` on anything but `AddOption` is refused. `reason` is a string
  or null. The author is the envelope's sender, never a field; the asker takes each suggestion id once.
- `suggestion-answer` (job 826, `SuggestionAnswerMessages`): `accepted` is a boolean, `note` a string or null and
  null when `accepted` is true.
- `update` (job 826): once a suggestion of the request has been accepted, the asker adds `"options"` (as in
  `request`), `"recommendation"` and `"argumentsChangedAt"` after `pastRounds`; before that it writes the shape
  above, so peers without job 826 keep reading its updates. Both shapes are read strictly. An update of the
  first shape keeps the copy's options and recommendation; one of the second replaces them and
  `ArgumentsChangedAt`. An update in the copy's round whose option ids differ from the copy's is refused ("The
  update changes the options without a new round."); a later round may change them (an accepted option change).
- Upgrade (job 826): an instance before job 826 refuses `suggestion` and `suggestion-answer` as unknown kinds and
  the second `update` shape as not valid; upgrade the group before anyone accepts a suggestion.
- `cap-refusal` (job 996, `CapRefusalMessages`): the asker's notice that it dropped a participant's suggestion or
  comment over the cap ([desktop.md](desktop.md), "Inbound rules"). `item` is exactly `suggestion` or `comment`,
  `requestId` and `itemId` are ids (`StrictJson.Id`); every other shape (a missing, extra or duplicate property,
  another item name, a wrong type, a bad id) is refused with the payload error. `SuggestionStatus.Dropped` never goes
  on the wire: `update` and `suggestion-answer` are unchanged.
- Upgrade (job 996): an instance before job 996 refuses `cap-refusal` as an unknown kind (counted, nothing changes)
  and a `requests.json` of version 7 through its version check, so it never misreads `Dropped`.
- `reminder`: one per decider and request, sent by the asker at the reminder time; the decider only notes it
  ([desktop.md](desktop.md)).

## Records

`DecisionRequest.ToRecord()` gives a `RequestRecord` (every field, comments and verdicts included);
`DecisionRequest.FromRecord(record, time)` rebuilds the request and refuses an inconsistent record ("The request
record is not valid.", or `Open`'s own text for an open request that would not open). `RequestRecords` writes and
reads a record as JSON (`requests.json` uses it), with the same strict reader ("The request record is not valid.").
A record has `escalatedAt`, `decidedByAsker` and `contextSource` (`{"note","question"}` or null, strict like the
rest). Since job 709 a record ends with `"round"`, `"pastRounds":[{"round","decidedOption","decidedAt",
"verdicts":[{"decider","optionId","at","reason"}]}]` and `"supersedes"` (`{"id","round"}` or null).
Since job 826 it ends with `"suggestions":[{"id","author","at","change","optionId","index","old","text","pros",
"cons","reason","status","note"}]` (the edit fields as in the `suggestion` payload, `status` a `SuggestionStatus`
name; job 996 added `Dropped`, which takes no note) and `"argumentsChangedAt"` (a time or null); `RequestRecords.ReadVersion5` reads the shape before them (no
suggestions, null), for `requests.json` versions 4 and 5. `RequestRecords.ReadVersion3` reads the shape before the
rounds (round 1, no past rounds, null), for `requests.json`
version 3; `ReadVersion2` also without `contextSource` (no source), for version 2; `ReadVersion1` also without
`escalatedAt` and `decidedByAsker` (null and false), for version 1. A round below 1, a past round below 1 or with a
blank option, and a bad `supersedes` are refused. `StrictJson` allows a depth of 10 (a past round's verdict is 8 deep
in `requests.json`). The source stays in the record: the `request` payload to peers has no source field.
