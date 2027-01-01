# Intake: questions pushed from Context

A Context user marks an open `?d` question and pushes it to the local Verdict instance. Verdict turns it into a
**draft** request that keeps the Context note and question key (`ContextSource`), so the `context` output channel
can hand the decision back to that question later ([outputs.md](outputs.md)).

## Transport: a drop folder

The push is a file in `<data>/intake/`, inside the owner-only data folder (see [desktop.md](desktop.md)), not a
socket or port: only the local user can write there, nothing listens on the network, and a push works while
Verdict is closed. Core holds the file format (`Verdict.Core.Intake`); Context writes the files itself.

## The file

`PushedQuestions.Write(PushedQuestion)` gives the bytes, `PushedQuestions.Read(bytes)` reads them strictly
(`StrictJson`):

```json
{"version":1,"question":"Which database?","note":"Projects/Queue.md","questionKey":"q-12",
 "options":[{"title":"SQLite","pros":["fast"],"cons":["new"]}]}
```

- `version` is 1; every property is required, none unknown or repeated.
- `question`: not blank. `note` and `questionKey`: as `ContextSource` takes them (note 1 to 255 characters without
  control characters; key `[A-Za-z0-9._:-]{1,100}`), see [model.md](model.md).
- `options`: 0 to 10 (`MaxOptions`); each `title` not blank; `pros` and `cons` at most 20 each (`MaxLines`), each
  not blank, at most 500 characters (`MaxLineLength`) and without control characters, so each stays one line when
  the Propose form joins them.
- At most 65536 bytes (`MaxFileBytes`).

Anything else throws `IdentityException` "The pushed question is not valid.".

## How Context writes a file

1. Create `<data>/intake/` as 0700 if it is missing (Verdict does the same at its first scan).
2. Write `<id>.tmp` (created 0600) in that folder, where `<id>` matches `[A-Za-z0-9_-]{1,64}`.
3. Rename it to `<id>.json`. Verdict only reads names that pass `PushedQuestions.IsFileName`
   (`[A-Za-z0-9_-]{1,64}\.json`, ordinal), so a half-written `.tmp` is never read.

Each pushed file becomes a new draft; Verdict never matches it against an existing request.

## The scan

`IntakeFolder.Scan()` (`Verdict.Identity`), run by `RequestService.TakeIntake()`
([requests.md](requests.md)):

- A missing folder is created 0700. An existing one is checked with `OwnerOnlyFile.CheckFolder`, which never changes
  its mode: a link, not a folder, owned by another user, or with group or other bits on Unix is refused as a whole
  ("The intake folder is not owner-only."), and no file in it is read.
- The listing stops after 1000 entries (`IntakeFolder.MaxEntriesPerScan`) of any kind: files, folders, links,
  `.tmp` files and names `IsFileName` refuses all count. The enumeration is lazy and breaks there, so a flooded folder
  costs at most that much per scan. When the folder lists one more, the scan counts one refusal ("The intake folder
  holds too many entries."), then not again while every later scan also hits the cap; a memory-only flag clears once
  a scan lists the folder without hitting it. The entries listed are still handled as below; the order of a partial
  listing is the file system's, so entries past the cap wait until the folder shrinks.
- Names are listed in ordinal order; names that fail `IsFileName` are ignored and kept.
- Each file is read with `OwnerOnlyFile.Read` (a regular file opened without following links, owned by the user, no
  group or other bits on Unix, at most 65536 bytes: "The pushed file is too large."). A file refused by those checks
  is left in place; a file whose content `Read` refuses is deleted. A taken file is deleted once its draft is saved.
  A file that cannot be deleted (a 0500 folder, a file another program holds open) counts as a refusal ("The pushed
  file could not be deleted.") and is remembered like a kept refusal below, so it makes no second draft.
- At most 100 files are looked at per scan (`IntakeFolder.MaxFilesPerScan`); the rest wait for the next one.
- Kept refusals are remembered in memory since start, never on disk: (name, length, last write time) per file left
  in place, and one flag for a refused folder. A remembered file is skipped without opening it, is not counted again
  and does not count towards the 100; once its length or write time changes, or it is gone, it is looked at anew.
  The folder flag clears when a scan finds the folder owner-only again.
  Under a capped listing, a remembered file is forgotten when its name is listed with a changed length or write
  time, or when nothing is at that name any more. A name missing from a capped listing that is still on disk stays
  remembered (it may simply not have been listed), so it is never counted again or made into a second draft; one
  that is gone is dropped, so names that come and go cannot grow the memory.

## Drafts

`TakeIntake()` stores every taken file as a `Draft` request asked by this instance (id: 16 bytes from
`IRandomSource`, options `o1`, `o2`, ..., the source) in one save, then deletes the files, and returns the number
taken. Refusals raise `IntakeRefusedCount` (since start) and set `LastIntakeRefusal` (a fixed text); Settings shows
both. `Start` runs the intake loop at once and then every `RequestServiceOptions.IntakeInterval` (5 s) on the clock,
with or without a relay URL.

One call runs in four steps, so the pages and actions never wait for the folder (job 753):

1. `IntakeFolder.Scan()` lists, reads and checks the files, outside the app lock.
2. Inside the app lock: the scan's refusals are counted and, when files were taken, their drafts are built (in the
   scan's ordinal file-name order) and saved in one `Commit`. When the save fails, the call returns 0 and the taken
   files stay for the next scan; the refusals stay counted.
3. After a successful save the taken files are deleted, outside the app lock.
4. Only when a delete failed, the app lock is taken once more to count it ("The pushed file could not be deleted.").

Since job 1159 another program may work on the same folder. A call first tries `intake.lock` once
([identity.md](identity.md), "Two apps, one folder"); when another program holds it, the call returns 0 and the next
scan tries again. The lock is held over steps 1 to 4, and step 2 also takes the identity lock, so a file becomes one
draft, whichever program takes it.

Two locks in memory are involved. The **intake lock** (private to `RequestService`) is held over steps 1 to 4, so two
`TakeIntake()` calls never overlap and one file never becomes two drafts. The **app lock** is taken only in steps 2
and 4. The order is always intake lock, then app lock; no code takes the intake lock while it holds the app lock.
`Changed` is raised once, after both are released, by a call that took a file or counted a refusal.

`RequestServiceOptions.Intake` lets a test pass its own `IntakeFolder` (null: one on the data folder). `IntakeFolder`
has two internal test hooks, `BeforeRead` and `BeforeDelete` (`Action<string>?`, given the file name only, null in
production): the first is called before a scan reads a file, the second before `Delete` deletes one, also for the
delete of a file whose content the scan refuses. Tests use them to hold a scan or a delete (`IntakeLockTests`).

The Drafts page lists drafts; Open fills the Propose form (`ProposeDraft.From`, texts cleaned with `SafeText`), and Send
with `ProposeDraft.DraftKey` opens that draft in place (same id and source) instead of creating a request; Discard
(`DiscardDraft`) removes it. When the Propose page is opened for a draft that has since been sent or discarded, or
the draft goes while the page shows it, the page says so in a status notice (`DraftGone`, `DraftGoneWhileOpen`)
and Send starts a new request that is not linked to Context (docs/desktop.md). The source stays on this
instance: the `request` message to peers has no source field.
