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
`RequestRecords.ReadVersion3` reads the shape before the rounds (round 1, no past rounds, null), for `requests.json`
version 3; `ReadVersion2` also without `contextSource` (no source), for version 2; `ReadVersion1` also without
`escalatedAt` and `decidedByAsker` (null and false), for version 1. A round below 1, a past round below 1 or with a
blank option, and a bad `supersedes` are refused. `StrictJson` allows a depth of 10 (a past round's verdict is 8 deep
in `requests.json`). The source stays in the record: the `request` payload to peers has no source field.
