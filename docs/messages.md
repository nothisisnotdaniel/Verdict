# Messages

The payloads the desktop app (#5) seals in envelopes ([identity.md](identity.md)), in `src/Verdict.Core/Messages/`.
Every payload is UTF-8 JSON read strictly (`StrictJson`): exactly the listed properties, no duplicates, the right
types, enum values by their exact names, ids 1 to 64 base64url characters, depth at most 8. Any other payload throws
`IdentityException` with the reader's fixed text and nothing else; the model's refusals stay `DecisionException`.

| Kind | Sender to | Payload | Reader's text |
|------|-----------|---------|---------------|
| `request` | asker to each participant | `{"id","question","context","options":[{"id","title","pros":[],"cons":[]}],"recommendation","deciders":[ids],"consulted":[ids],"rule","deadline","outcome"}` | The request payload is not valid. |
| `comment` | participant to asker | `{"requestId","commentId","text"}` | The comment payload is not valid. |
| `update` | asker to each participant | `{"requestId","revision","status","decidedOption","decidedAt","comments":[{"author","at","text"}],"answered":[ids],"escalatedAt","decidedByAsker"}` | The update payload is not valid. |
| `reminder` | asker to each decider without a verdict | `{"requestId"}` | The reminder payload is not valid. |
| `verdict` | decider to asker | `SignedVerdicts` (unchanged): `{"requestId","optionId","reason"}` | see identity.md |

- `request`: `RequestMessages.Read(asker, payload, time)` gives the participant's copy: open, no comments or verdicts,
  the asker the envelope's sender. The model checks it as `Open` would (`DecisionRequest.FromRecord`).
- `comment`: the `commentId` is 16 random bytes, base64url; the asker takes each (author, commentId) once. The asker
  stamps the comment with its own clock.
- `verdict`: no id or counter, so the asker takes one verdict per decider and drops every later one (a replay or
  a changed verdict alike, see [desktop.md](desktop.md)).
- `update`: the revision starts at 1 and rises with every change the asker makes; a participant keeps only an
  update above the revision it holds. `answered` lists the deciders who gave a verdict, never their options; the
  status `Draft` and a revision below 1 are refused. `UpdatePayload.ApplyTo` replaces the copy's status, comments
  and decision ("The update is for another request." for another id), and `escalatedAt` and `decidedByAsker`
  (both required; refused when they could not come from the model: escalation without an `Escalate` deadline or
  before it, `decidedByAsker` without escalation or decision).
- `reminder`: one per decider and request, sent by the asker at the reminder time; the decider only notes it
  ([desktop.md](desktop.md)).

## Records

`DecisionRequest.ToRecord()` gives a `RequestRecord` (every field, comments and verdicts included);
`DecisionRequest.FromRecord(record, time)` rebuilds the request and refuses an inconsistent record ("The request
record is not valid.", or `Open`'s own text for an open request that would not open). `RequestRecords` writes and
reads a record as JSON (`requests.json` uses it), with the same strict reader ("The request record is not valid.").
A record has `escalatedAt`, `decidedByAsker` and `contextSource` (`{"note","question"}` or null, strict like the
rest); `RequestRecords.ReadVersion1` reads the oldest shape without them (null, false and no source), for
`requests.json` version 1, and `ReadVersion2` the shape without `contextSource`, for version 2. The source stays
in the record: the `request` payload to peers has no source field.
