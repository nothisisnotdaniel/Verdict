# Context status: how a question from Context stands

A question pushed from Context ([intake.md](intake.md)) becomes a draft and then a request. For each of them Verdict
keeps one small file that Context reads, so the note can show how its question stands. The decision itself goes back
through the `context` output channel ([outputs.md](outputs.md)). Core holds the format (`Verdict.Core.Intake`:
`QuestionStatus`, `QuestionStatuses`), `ContextStatusFolder` (`Verdict.Identity`) the files.

## The file

`<data>/context-status/<request id>.json`, at most 4096 bytes (`QuestionStatuses.MaxFileBytes`):

```json
{"version":1,"note":"Projects/Queue.md","questionKey":"q-12","request":"Zk3x_9aQ","round":1,"state":"open",
 "verdictsGiven":1,"verdictsNeeded":3,"due":"2027-01-05T12:00:00.0000000+00:00",
 "updated":"2027-01-02T08:30:00.0000000+00:00"}
```

Every property is always present, none unknown or repeated:

- `version` is 1.
- `note` and `questionKey`: the `ContextSource`, as Context sent it.
- `request`: the request id, 1 to 64 of `[A-Za-z0-9_-]`, the same as the file name without `.json`.
- `round`: 1 or more; a reopen or an accepted option change starts the next one.
- `state`: see below.
- `verdictsGiven`, `verdictsNeeded`: only for `open`, otherwise null. Given counts the current verdicts of this round;
  needed is the number of deciders. A majority can decide before all have answered, and a request where all must agree
  stays `open` with every verdict given while they differ.
- `due`: the deadline of an `open` request that has one, otherwise null.
- `updated`: when Verdict wrote this status. When one question was sent more than once, each request has its own file;
  the newest `updated` is the latest news. It does not always tell which request is the latest: it is the time of
  writing, so files written late break the order. The first start of a Verdict that writes these files gives every
  stored request the same `updated`, and a missing or broken file is written again with a new one. A reader must not
  rely on `updated` alone.

The file never holds the question, options, verdicts, reasons, comments or names or ids of people.

| `state` | Meaning |
|---|---|
| `draft` | Taken from `intake/`, not sent yet |
| `open` | Sent and waiting for verdicts; also after an escalated deadline, with its past due date |
| `decided` | Decided in this round |
| `undecided` | The deadline passed without a decision |
| `withdrawn` | The asker withdrew it |
| `superseded` | Decided, and a later request of this instance that supersedes this round has been decided too |
| `discarded` | The draft was discarded and never sent |

A request that supersedes a decision but is still open leaves the old one `decided`: until then it still holds.

## How Context reads it

- Read only names that pass `QuestionStatuses.IsFileName` (a request id plus `.json`), never the `.tmp` files.
- `QuestionStatuses.Read(bytes)` reads strictly (`StrictJson`). Broken, oversized or unknown-version bytes and every
  value outside the rules above throw `IdentityException` "The question status is not valid.".
- While Verdict is closed nothing is updated, so a file can still say `open` past its `due`.
- On Windows, open the file with delete sharing or only for a moment: an open file can block the rename, and Verdict
  then tries again later.

## How Verdict writes it

- Only for requests and drafts this instance asked that have a `ContextSource`. A peer's instance writes none.
- `RequestService` ([requests.md](requests.md)) updates the files after each successful save of `requests.json`, inside
  the app lock, so a file never shows a state that was not saved. It does so again when the app opens and in
  `CheckDeadlines` (every 60 s). A file that already says the right thing is not written, so it keeps its `updated`.
- When the app opens it reads the folder once: missing, broken or outdated files are written, and a `draft` file whose
  request is no longer stored becomes `discarded`. Afterwards it remembers what each file says, so a file deleted while
  Verdict runs comes back with the next change of its request or the next start.
- With two programs on the folder (job 1159) the one that saves a change writes its status files; the other one reads
  them again after it has taken over that change.
- A write that fails never fails the user's action or a received message, and is not shown; the next save,
  `CheckDeadlines` or start tries again.
- The first write creates a missing folder 0700. An existing folder that is a link, not a folder, another user's or
  open to group or others is refused as a whole, and its mode is not changed.
- Each file is written as `<request id>.tmp` (0600) and renamed over `<request id>.json`. A leftover `.tmp` is
  replaced; a link at either name is replaced and its target not touched.
- Verdict never deletes a status file: it cannot know whether Context has read it.
