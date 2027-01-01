# Desktop app

`src/Verdict.Desktop/` (backlog #5): a Photino.Blazor window (`Photino.Blazor` 4.0.13, the one package it adds) to
ask, read and answer decision requests with peers over the relay. `OutputType` is `WinExe`; the runtime identifiers
stay `osx-arm64;win-x64` (the release builds both).

## Start and data folder

`Program.Main` opens `<ApplicationData>/Verdict` (`Environment.SpecialFolder.ApplicationData`: `~/.config/Verdict`
on macOS and Linux, `%APPDATA%\Verdict` on Windows) through `VerdictApp`, registers it and shows the window
(1100 x 750, browser permissions not granted). A data file the stores refuse shows its fixed message instead of the
pages; nothing is overwritten. Once settings name a relay URL, `RequestService.Start` runs `RelayPoller.RunAsync` in the
background (every 60 s); saving another relay URL restarts it. `Start` also runs the deadline loop, with or
without a relay URL: `CheckDeadlines` at once and then every `VerdictAppOptions.DeadlineInterval` (60 s) on the
clock; a check that fails is tried again at the next one. Likewise it runs the intake loop: `TakeIntake` at once
and then every `VerdictAppOptions.IntakeInterval` (5 s) ([intake.md](intake.md)). `Stop` ends the loops.

The folder holds, all owner-only (0600 files in a 0700 folder on Unix, checked like the keys, see
[identity.md](identity.md)):

| File | Store | Content |
|------|-------|---------|
| `signing.key`, `sealing.key` | `KeyStore` | the instance keys |
| `peers.json` | `PeerStore` | the peer book with each peer's Verified flag, and the id and last name of each removed peer; version 3, empty on a new folder (Verdict converts version 1 or 2 at its start and first keeps the old file as `peers.v1.json` or `peers.v2.json`, owner-only, never overwriting an existing copy) ([identity.md](identity.md)) |
| `settings.json` | `SettingsStore` | `{"version":4,"name","relayUrl","updates":{"enabled","channel","intervalHours"},"appearance":{"theme"},"language"}`; `language` is `system`, `en` or `de` (any other value refuses the file as not valid); no file: no name, no relay, update defaults, theme `verdict`, language `system`; version 3 (without `language`) loads with language `system`, version 2 (also without `appearance`) with theme `verdict`, version 1 (also without `updates`) with the update defaults as well, and the next save first keeps the older file as `settings.v3.json`, `settings.v2.json` or `settings.v1.json`, byte for byte, owner-only, never overwriting an existing copy ([update.md](update.md), [themes.md](themes.md), [Language](#language)) |
| `themes/` | `ThemeStore` | custom themes, one `<slug>.json` each, in Context's format ([themes.md](themes.md)) |
| `update.log` | `UpdateLog` | one line per update check, the newest 100 ([update.md](update.md)) |
| `requests.json` | `RequestStore` | every request this instance asked or received, as a `RequestRecord` plus the revision, comment ids taken, deciders who answered, its own verdict, the outbox item per participant `reminded` (when the reminder was sent or taken, else null) and `reopened` (asker only: when the asker reopened the request into its current round, else null; job 724; also set when an accepted suggestion starts a new round, job 826) and `droppedComments` (job 996: `[{"commentId","at"}]`, a participant's own comments the asker dropped over the cap, with the time the notice came; empty on the asker); version 7 (version 6, without `droppedComments`, loads with none; version 5, without the record's `suggestions` and `argumentsChangedAt`, loads with no suggestions; version 4, also without `reopened`, loads with no reopen time as well; version 3, without the record's `round`, `pastRounds` and `supersedes`, loads as round 1; version 2, also without `contextSource`, loads with no source as well; version 1, also without `reminded`, `escalatedAt` and `decidedByAsker`, loads with no reminder as well; the next save writes version 7, after it first keeps the older file as it is in `requests.v6.json`, `requests.v5.json`, `requests.v4.json`, `requests.v3.json`, `requests.v2.json` or `requests.v1.json`, owner-only, never overwriting an existing copy; when that copy cannot be written the save stops with `RequestCopyException` before `requests.json` is touched, and the copy is tried again on the next save; a `requests.json` that cannot be read for the copy keeps its own error); at most 64 MiB, and a received change is saved only while the file stays within the inbound byte budget (`Save(requests, maxBytes)` refuses a larger file with `RequestFileFullException` before writing anything) |
| `intake/` | `IntakeFolder` | questions pushed from Context, one `<id>.json` each, taken and deleted by `TakeIntake` ([intake.md](intake.md)) |
| `context-status/` | `ContextStatusFolder` | how each question from Context stands, one `<request id>.json` each, for Context to read ([context-status.md](context-status.md)) |
| `outbox.json` | `FileOutboxStore` | the relay outbox (`IOutboxStore`): blobs until delivered, then state only |
| `commit.json` | `RequestCommit` | only while a request and its messages are saved, or after a crash in between; the next program that changes something finishes it ([identity.md](identity.md)) |
| `invites.json` | `InviteMarkers` | a random id and the expiry of each open invite, never the code ([identity.md](identity.md)) |
| `identity.lock`, `relay.lock`, `intake.lock` | `IdentityLock`, `FolderLock` | empty; who writes, polls the relay or takes intake files ([identity.md](identity.md)) |

Another program, for example Context, may use the folder at the same time (job 1159). So the keys, `peers.json`,
`requests.json`, `outbox.json`, `settings.json`, `commit.json` and `invites.json` are written under the identity lock
(`identity.lock` in the same folder), through a temp file with a random name that is renamed over the old one
([identity.md](identity.md), "Two apps, one folder"). A file that is a link, not a
regular file, owned by another user, open to group or others, over its size limit (settings 64 KiB, requests
64 MiB, outbox 96 MiB) or of another shape or version is refused with a fixed `IdentityException` ("The request
file is not valid.", "The outbox file is a link.", ...) and left as it is.

## VerdictApp

Receiving and answering requests is in `RequestService` of `Verdict.Requests` ([requests.md](requests.md)), which other
apps use as a package. `VerdictApp` (internal) is the desktop's thin layer on it: it creates the one `RequestService`
(`VerdictApp.Service`), gives it the texts of the current language, starts and stops it, and adds the themes, the
language, the update settings and the update loop. The service writes `settings.json`; the desktop changes its part of
it through `SaveHostSettings`. The pages use both; tests drive them directly.

`RequestService` takes the folder, the clock
(`TimeProvider`), `IRandomSource`, `INonceSource`, the curve and the `HttpClient`. One lock guards its state. Every
change takes the identity lock, reads again what another program saved, is made on a copy
(`DecisionRequest.FromRecord`) and is saved to `requests.json` together with its new items in `outbox.json`: both or
neither, also after a crash. When a save fails nothing changes and the action returns "The change could not be
saved."; when another program holds the folder for more than 2 s it returns `FolderInUse` and the page keeps the typed
text. What another program saved shows after at most 2 s ([requests.md](requests.md), "Two programs, one folder").
When the save stopped because the one-time copy of an older `requests.json` (`requests.v<n>.json`) could not be
written, the action returns `CopyFailed` instead: "The backup copy of the request file could not be written, so the
change was not saved." (German: "Die Sicherungskopie der Anfragedatei konnte nicht geschrieben werden, daher wurde die
Änderung nicht gespeichert."), shown where the action shows its error. A received message whose save hits this is
not taken (it stays on the relay, no refusal), as for any failed save.
`Changed` fires after every change, poll and delivery state; the pages render again on it.

Actions return null or a fixed text (never peer text):

- `SaveSettings(name, relayUrl)`: refuses a blank name ("The name is blank."), a name over 100 UTF-8 bytes, and a
  relay URL that is not `https://`, or `http://` to a loopback host (`localhost`, `127.0.0.1`, `::1`), or holds user
  info ("The relay URL must use https://, or http:// to this computer."). A blank relay URL means none.
- `AddPeer(card)`: `PeerCard.Parse` then `PeerBook.Add`; their refusal text is shown and nothing changes.
- `CreateInviteAsync()` (job 743, [identity.md](identity.md) "Invite code"): uploads the UTF-8 bytes of `OwnCard`
  to the relay under a new random id (`RelayClient.PutInviteAsync`) and sets `Invite` (an `InviteView`: the code
  and its expiry, now + 60 minutes on the app clock). Refusals: "Set your name before you make an invite." and
  "Set a relay before you use invites." (nothing is uploaded), "The relay takes no more invites right now."
  (`Full`), "The relay does not offer invites." (`NotOffered`), "The relay could not be reached." (`Failed`).
  `Invite` lives in memory only (no file in the data folder holds the code; a restart drops it) and reads null once
  the clock reaches the expiry or its reply was taken. A new invite replaces the shown one; the earlier code still
  works until it is used or expires: the app holds up to 16 open invites (`MaxOpenInvites`, memory only, expired
  ones are dropped first, then the oldest), each for one reply (job 749). `InviteAcceptedBy` is the stored name of
  the peer whose reply was taken last, null before that and again once a new invite is made or that peer is removed.
- `AcceptInviteAsync(code)`: `InviteCode.Parse`, `RelayClient.TakeInviteAsync`, `InviteCode.Matches` on the bytes,
  `PeerCard.Parse`, then the inviter is added to the peer book and marked Verified in one change of the
  `peers.json` on disk (`PeerStore.Change`, as `AddPeer` since job 745: under the identity lock, and a peer
  another program added there is kept), and `Changed` fires. A peer already known with the same signing and sealing key is only marked Verified and keeps its
  stored name. Refusals, with the book and `peers.json` unchanged: "The invite code is not valid." (no request is
  sent), "Set a relay before you use invites.", "The invite was not found: it is used up or has expired." (`404`),
  "The invite does not match its code." (the card fails `Matches` or `PeerCard.Parse`: the relay handed out other
  bytes), the `PeerBook.Add` text for the own card or a known signing key with another sealing key, "The relay
  could not be reached." only for a network error or a timeout of the take (the invite stays on the relay),
  "The relay refused the invite. Try again later." for any other error status of the take (for example `429`,
  `5xx`; job 815; the invite stays), and
  "The change could not be saved." (or "The data folder is in use by another program.", see below) with book and
  file unchanged. A card that was taken and then refused is gone
  from the relay: the inviter makes a new code. Neither action holds the state lock during its HTTP call.
  Since job 749 the invitee needs a name before any request is sent ("Set your name before you accept an
  invite.", the invite stays on the relay), and in the same step as the peer change it queues an `invite-reply`
  to the inviter in the outbox ([messages.md](messages.md)): its own card and `InviteCode.ReplyProof` over the
  card's UTF-8 bytes. The reply is sent and retried like every other message. When it cannot be queued, the
  inviter stays added and Verified and the action returns "The inviter was added, but your card could not be sent
  back." (the user then sends the card by hand).
  Invite reply keys (job 824, [identity.md](identity.md) "Invite code", `InviteCode.Clear`): the invitee clears
  the code it parsed in a `finally` over the whole accept, so every return and exception after `Parse` clears it.
  The inviter clears an open invite's code once it can take no more replies: when its reply is taken, when it is
  dropped at its expiry or evicted as the 17th open one, when `CreateInviteAsync` ends without storing it (a
  refusal, a failed upload, an exception; in a `finally`), and for every open invite on `Dispose` (under the state
  lock). A refused reply clears nothing, so the invite still takes its one valid reply. An upload that finishes
  after `Dispose` (job 987: a `disposed` flag, set in `Dispose` and read before the code is stored, both under the
  state lock) stores nothing: the call returns null, keeps `Invite` as it was, fires no `Changed` and clears the
  code; the flag is not checked before the upload. `InviteCodeMade` is the test seam that sees each code made or
  parsed.
- `MarkPeerVerified(compared)` (job 822): marks Verified the peer of the compared `PeerView` (the card the user
  saw in the compare box) and saves `peers.json`, but only when the card saved there, read under the identity lock,
  still has the compared name (ordinal) and `Fingerprint.Of`. Otherwise it writes nothing and returns
  `PeerCardChanged`, "The peer's card changed while you compared. Compare the fingerprints again." (German: "Die
  Kontaktkarte hat sich geändert, während Sie verglichen haben. Vergleichen Sie die Fingerabdrücke noch einmal."),
  takes the book on disk into memory (as `Receive` does) and fires `Changed`. "The peer is not known." for an id
  that is no peer (also the own one). `RemovePeerVerification(id)` clears the flag and saves; so no path but the
  invite flows marks a peer Verified without a compared card. `Changed` fires on success. `OwnFingerprint` is the
  `Fingerprint.Of` of the own signing key and sealing key ([identity.md](identity.md)), also before a name is set;
  each peer's `PeerView.Fingerprint` is that of both keys of its card.
- `RemovePeer(id)` and `RemovePeerAsync(id)` (job 1164) remove a peer, and `Ended` lists the received requests that
  ended here because of it; the rules are in [requests.md](requests.md), "Removing a peer".
- Marking and clearing Verified go through `PeerStore.Change` (job 745): the change is applied to the `peers.json` of
  that moment, under the identity lock, and the saved book becomes the one in memory. So a peer Context added since
  the start is kept, listed by `Peers` afterwards, and can be verified here. When the lock is held by another program
  past the wait limit (10 s), the answer is `FolderInUse`, "The data folder is in use by another program." (German:
  "Der Datenordner wird von einem anderen Programm verwendet.", job 814); when the file cannot be read or written, or
  is gone, it is "The change could not be saved.". Neither changes the book in memory or the file.
- **The wait for the identity lock** (job 814) never holds the state lock: the app first waits for the identity
  lock (`PeerStore.LockForChange`), then, holding it, takes the state lock for the short read, change, write and
  take of the saved book (`PeerStore.Change(held, …)`). Every other call of the peer store (`LoadIfChanged` in
  `Receive`) runs under the state lock too, so the store never sees two calls at once and the book in memory is
  never replaced by an older one. Two peer changes at once are serialised by the identity lock itself. The pages
  call `AddPeerAsync(card)`, `MarkPeerVerifiedAsync(compared)` and `RemovePeerVerificationAsync(id)`: one try for the lock on the caller's thread
  (with the lock free the task is completed on return, so the page shows the result within the click); while
  another program holds it, the rest of the wait and the change run on the thread pool, the window stays
  responsive and the state lock stays free (polls, other pages), and `Changed` fires there on success. The sync
  `AddPeer`, `MarkPeerVerified` and `RemovePeerVerification` keep the same rules and wait on the caller's thread, still outside the state
  lock. `AcceptInviteAsync` adds the inviter the same way (`AddPeerAsync`'s path) and queues the `invite-reply`
  under the state lock afterwards. A received `invite-reply` (the poller, under the state lock) first tries the
  lock once without waiting. When that try finds it busy (a UI peer change or another program holds it; job 965),
  `Receive` releases the state lock, waits up to `RequestService.InviteReplyLockWait` (2 s, a constant, no setting)
  for the identity lock on the poller's thread, then takes the state lock again and handles the same blob anew
  holding both, identity lock first as every peer change does (peers.json is read again and the invite looked up
  again, so nothing is applied twice). Since job 1159 every other kind waits for the lock in the same way, because its
  result is saved under it. UI peer changes that take the lock around every poll so no longer delay the
  reply for ever, and the UI never waits for the poller. When the lock stays held past the wait, `Receive` returns
  false: the blob stays on the relay, the invite stays open and the next poll tries again.
- `TakeIntake()`, `DiscardDraft(key)`: drafts pushed from Context ([intake.md](intake.md)); `Send` with
  `ProposeDraft.DraftKey` opens that draft (same id and source) instead of a new request ("The draft is not known.").
- `Send(draft)`: builds the request (id: 16 bytes from `IRandomSource`, base64url; option ids `o1`, `o2`, ...;
  pros and cons one per line), `Open`s it (a `DecisionException` text is shown and nothing is sent), seals one
  `request` message per participant other than this instance (every participant must be a peer), stores the request
  and enqueues the blobs. A sealed message over 65536 bytes refuses the whole request: "The request is too large to
  send.".
- `CheckDraft(draft)` (job 723): the text `Send` would refuse the draft with, or null. It runs the same checks as
  `Send` up to sealing (an unknown draft, the model's `Open` checks, the superseded request, every participant a peer:
  "Every participant must be a peer or this instance.") on a throw-away model with the id "check": it draws no
  random id, writes no file and enqueues nothing. "Too large" is known only when `Send` seals, so it stays a `Send`
  refusal. The Propose page calls it on every render to disable Send.
- `Comment(key, text)` and `GiveVerdict(key, option, reason)`: the model checks them on a copy first. The asker
  applies them at once and sends an update; any other participant sends a `comment` or signed `verdict` message to
  the asker (and keeps its own verdict choice to show; since job 996 it also keeps its own sent comment ids in
  `CommentIds`, so a `cap-refusal` can name one). The asker is the authority: participants see comments and
  the decision once the asker's update arrives. A verdict is final: once the asker has it (its own record, or the
  asker's latest update lists the decider in `answered`) `GiveVerdict` refuses ("Your verdict is already given.").
  Until then the control shows "Your verdict is sent; the proposer has not taken it yet." and, while the rule allows a
  verdict on the decider's clock, a "Send again" button (`ResendVerdict(key)`) that sends the saved option again,
  without its reason. `GiveVerdict` itself never sends again. When another program on the folder answered first it
  returns `AnsweredElsewhere` and saves nothing (job 1159). So a verdict the asker dropped, for example because its
  clock had not yet passed the deadline, is not stuck; a copy the asker already took is dropped there as an identical
  repeat (job 729): deleted from the relay, nothing changed or answered, and not counted as refused, so a good-faith
  resend does not look like a forged one. It counts in Repeated verdicts instead (job 866, see "Every other blob is
  dropped" below).

- Comment cap (job 996): a participant that already holds `MaxComments` (200) comments of its own on the request, in
  every round of the asker's latest update, gets "You already have 200 comments on this request." from `Comment`;
  nothing is stored or sent. The asker's own comments are never capped.

- `Reopen(key, deadline)` (job 709): only the asker ("Only the proposer can reopen a request."; an unknown key: "The
  request is not known."); the model's refusals as text ("Only a decided request can be reopened.", "The deadline
  must be in the future."). It reopens the request for the next round, saves it and sends an update (round,
  deadline and past rounds) to every participant, and stores the reopen time as `reopened` (job 724; a refused
  reopen leaves it as it was). A participant taking an update of a later round clears its own verdict choice and its
  reminder; its copy never holds a reopen time.
- `Withdraw(key, reason)` (job 1112): only the asker ("Only the proposer can withdraw a request."; an unknown key: "The
  request is not known."), and only an open request, escalated ones included; a draft or a closed request gets "The
  request is not open.". A reason that is not blank is added as the asker's comment first; comment and status
  `Withdrawn` are one change: one revision and one ordinary `update` per participant. There is no reopening.
- `Send(draft)` with `draft.Supersedes` (a request key) and `SupersedesRound`: the request must be one this instance
  asked, `Decided`, still in that round, else "The superseded decision has changed; choose it again." and nothing is
  sent. The ref stays on this instance (for the outputs); participants do not get it.

### Suggestions (job 826)

- `Suggest(key, SuggestionDraft)` on a participant (decider or consulted person, request open): the model checks the
  suggestion on the copy ([model.md](model.md), "Suggestions"; its refusals come back as their text), one sealed
  `suggestion` goes to the asker, and the copy stores the suggestion as pending. A sealed suggestion over 65536
  bytes is refused ("The suggestion is too large to send.") and nothing is stored or sent. The draft's `Pros` and
  `Cons` (for `AddOption`) are one argument per line; a blank reason is none.
- A copy holds only this instance's own suggestions, and they are kept across updates (an update never carries
  suggestions); the asker's copy holds every suggestion it took.
- Suggestion cap (job 996): a participant with `MaxPendingSuggestions` (20) own suggestions still `Pending` on the
  request gets "You already have 20 pending suggestions on this request." from `Suggest`; nothing is stored or sent.
  An answered (accepted, rejected or dropped) suggestion frees its slot.
- `CheckSuggestion(key, id)` on the asker: the model's `CheckSuggestion`, null when Accept would succeed.
- `AcceptSuggestion(key, id)`: a due deadline is applied first, as for comments. The change is saved and sent as an
  update (with the options, [messages.md](messages.md)) to every participant, and a `suggestion-answer` goes to the
  author. An option change (`AddOption`, `DropOption`, `RenameOption`) starts a new round, so it also stores the
  accept time as `reopened` and clears `reminded`; a participant taking that update clears its own verdict choice
  and its reminder and can give a verdict again, and a verdict for the old round is dropped ("The verdict is for
  another round."). A pro or con change keeps the round and the verdicts and sets `argumentsChangedAt`.
- `RejectSuggestion(key, id, note)`: a due deadline is applied first; the answer (with the optional note) is saved
  and only the `suggestion-answer` is sent; the request does not change, so no update goes out.
- `RequestView` adds `Suggestions` (`SuggestionView`: author name and verified flag, time, change, option title,
  old and new text, the new option's arguments, reason, status, note and, on the asker for a pending one, the
  `CheckSuggestion` refusal), `CanSuggest` (a decider or consulted person on an open request), `CanAnswerSuggestions`
  (the asker on an open request) and `ArgumentsChangedAt`; job 996 adds `DroppedComments` (the times of the own
  comments the asker dropped).

## Deadlines and reminders

`CheckDeadlines()` (the deadline loop calls it; tests call it directly) looks at every open request this instance
asked that has a deadline:

- at or after the deadline it applies the outcome (`CheckDeadline`): `Undecided` or escalated, a new revision and an
  update to every participant. No reminder is sent then, even if none was sent before;
- before it, once the clock reaches `DeadlineSchedule.ReminderAt` (from the start of the round: the time the request
  was stored, or for a reopened request the stored reopen time `reopened`; only a request reopened in a file saved
  before version 5, which has no reopen time, falls back to the last past round's decided time) and no reminder was
  sent, it seals one `reminder` to each decider without a verdict who is not this instance and stores
  `reminded`. Later checks send nothing; consulted people never get one.

A due deadline the loop has not applied yet is applied first whenever the asker takes a comment, verdict or
suggestion (received or its own), answers a suggestion, decides or withdraws: so after a `CloseUndecided` deadline
they are refused ("The request is not open.") and the update still goes out; after an `Escalate` deadline they are
taken on the escalated request.
`DecideAsAsker(key, option)` decides an escalated request the asker holds and sends the update.

## Inbound rules

`MessageInbox` (the poller's `IRelayInbox`) hands each blob to `RequestService.Receive`. Before it opens a blob,
`Receive` reads `peers.json` again when its bytes changed (`PeerStore.LoadIfChanged`, job 745): a peer that Context
added is accepted without a restart, and one it removed is refused from then on. When the file cannot be read
safely, `Receive` returns false: nothing changes, nothing is counted as refused and the blob stays on the relay
for the next poll; the old book is never used in its place. The same holds when `peers.json` is gone although
the app has read or written one (job 746; "The peer file is gone."): it is not an empty book, so the waiting mail
is not refused and deleted, and `AddPeer`, `MarkPeerVerified` and `RemovePeerVerification` (and their async
forms) return `SaveFailed` and
write no new file. Verdict
takes no mail and changes no peer until the file is put back or Verdict is restarted, which starts with an empty
book as on a first start ([identity.md](identity.md), "Two apps, one folder"). Such a stop also sets
`RequestService.PeerFileUnreadable` (job 819, in memory only, false at start), which shows the peer file banner (see
"Pages"); while it is set, every finished poll reads `peers.json` again the same way (`LoadIfChanged`, under the
state lock), and the first read that succeeds, there or in `Receive`, clears it, also when no mail is waiting.
`Changed` is raised each time it flips. `requests.json` and `outbox.json` are treated the same way (job 1159,
`RequestFileUnreadable` and `OutboxFileUnreadable`), and so is a left `commit.json` that cannot be read
(`CommitFileUnreadable`): while one of them cannot be read or is gone, no action saves
anything, nothing creates the file again and all mail stays on the relay. Nothing else about `Receive` changes. A blob
is taken only when:

- it opens (`Envelope.Open`: addressed to this instance, signed by a peer);
- `invite-reply` (job 749, [identity.md](identity.md) "Invite code"): the one kind taken from a sender that is not
  in the peer book. When `Open` refuses a blob for its unknown key and at least one invite is open,
  `Envelope.OpenUnknown` reads it; any other kind, a failed check or no open invite leaves the refusal as it was
  ("The message is signed by an unknown key."). The payload must read ("The invite reply payload is not valid."),
  its card must parse and name the envelope's signing key (the same text), and its proof must pass
  `InviteCode.ProvesReply` for an invite that is open, not expired and not used ("The invite reply matches no
  open invite."; a known peer's reply needs that proof as well). Then, in one change of `peers.json`: an unknown
  sender is added and marked Verified; a peer known with the same keys is marked Verified and keeps its stored
  name, unless that stored name reads as the own name or another peer's: then its flag stays as it is, and
  `InviteAcceptedWarning` is `InviteAcceptedUnverified` when it is not Verified; a signing key known with another
  sealing key gets the `PeerBook.Add` text; a card whose name reads as
  the own name or as the name of a known peer with other keys is added Unverified (the lookalike rule, here on
  a compare key for this decision only: `SafeText.OneLine`, without every invisible code point, normalised to
  NFKC, every Unicode white space as one space, runs collapsed, trimmed; so a name that differs only in a line
  break, a tab, spaces, an invisible character or the way a letter is written gives no Verified lookalike.
  Letters of another script that look the same, homoglyphs, are the one group not covered: such a sender is
  still marked Verified, and they stay with the fingerprint compare ([identity.md](identity.md), "Invite
  code"). With the exact same name
  `PeerBook.Add` also clears the known peer's flag). A reply that is taken uses its invite up (one
  reply per invite; `Invite` reads null when it was the shown one), sets `InviteAcceptedBy` (and
  `InviteAcceptedWarning` for a peer added Unverified for its name) and fires `Changed`.
  A refused reply is counted and deleted like every refused blob, uses up no invite, changes no peer and is
  never answered. A reply that matches no invite of this program stays on the relay, uncounted, while `invites.json`
  lists an open invite of another program (job 1159, [identity.md](identity.md)). When `peers.json` cannot be saved,
  `Receive` returns false: the blob stays on the relay and the invite stays open for the next poll. When the identity
  lock is busy, the reply waits for it up to `InviteReplyLockWait` (2 s) with the state lock released, then is handled
  again holding it; when the lock stays held past that, it is the same as a failed save (see "The wait for the identity
  lock" above);
- `request`: it names this instance as decider or consulted, and its (asker, id) is new;
- `update`: it comes from the asker of a known request and its revision is above the stored one;
- `comment`: it is for a request this instance asked, from a participant, with a comment id not taken from that
  author before, and (job 996) from a sender with fewer than 200 comments on the request (see the caps below);
- `verdict`: it is for a request this instance asked, for its current round ("The verdict is for another round."),
  from a decider who has no verdict on it yet: a verdict is final, because its payload has no id or counter and a
  replayed older verdict must not replace a newer one. When the decider already has one (job 729), an identical
  repeat (same decider, current round, same option, any reason; options compared ordinally) is dropped quietly: it
  is deleted from the relay, changes nothing, is never answered and is not counted as refused, even when the request
  is decided by then; it raises `RepeatedVerdictCount` instead and its sender becomes `LastRepeatPeer` (job 866).
  A verdict with another option is a changed verdict, refused ("The decider has already given a verdict.")
  and counted;
- `reminder`: it comes from the asker of a known request ("The reminder is for an unknown request."), this instance
  decides it ("The reminder is for a request this instance does not decide."), the request is open ("The reminder
  is for a request that is not open."), this instance has not sent its verdict ("The reminder is for a request this
  instance already gave a verdict on.") and no reminder was taken before ("The reminder was already taken."). It
  sets only `reminded`; a reminder taken before the verdict stays stored;
- `suggestion` (job 826): it is for a request this instance asked ("The suggestion is for a request this instance did
  not propose."), its id is new ("The suggestion was already taken.", so a replay is dropped), the request is open
  and the sender a decider or consulted person, with an option and argument that exist (the model's texts), and the
  file has room in the inbound byte budget, and (job 996) the sender has fewer than 20 pending suggestions on it. It
  is stored as pending; nothing is sent until the asker answers;
- `suggestion-answer` (job 826): it comes from the asker of a known request ("The suggestion answer is for an
  unknown request."), for a suggestion of this instance's copy ("The suggestion is not known.") that is still pending
  ("The suggestion was already answered."), within the asker's share. It records the status and note on the copy;
- `cap-refusal` (job 996): it comes from the asker of a known request, never from this instance itself ("The cap
  refusal is for an unknown request."), and names a pending own suggestion or an own comment id of the copy ("The
  cap refusal names an unknown item."). The suggestion becomes `Dropped` (no note); the comment id moves from
  `CommentIds` to `droppedComments` with the clock's time. It is saved within the asker's share and the inbound byte
  budget, so a replay is refused as an unknown item. A taken notice raises `Changed`;
- any other kind is refused.

Every other blob is dropped: it changes nothing, is never answered, is deleted from the relay (accepted, so 100
dropped blobs cannot hide newer ones) and raises the refused count; the one exception is an identical repeat of a
verdict already held, dropped the same way without counting as refused (see `verdict` above). Settings shows the
count (since start) and the last fixed reason ("The update is not newer than the one held.", "The message kind is not known.",
the envelope's own texts, ...). Only a failed save leaves a blob on the relay for the next poll.

Identical verdict repeats have their own count (job 866), so a peer flooding them is not invisible:
`RepeatedVerdictCount` (repeats since start, raised under the state lock like the refused count) and
`LastRepeatPeer` (the name of the peer that sent the last one, resolved from the peer book of now with the same
lookup as every other view, so a removed peer keeps its last known name; null before the first repeat). Both are in
memory only: 0 and null on every start, nothing written to any file. A quiet repeat raises `Changed`, so an open Settings
page updates. Other verdict refusals (another round, a payload that does not parse, a changed option) leave both as
they were.

Peers cannot fill the request store (jobs 725 and 738). Four internal options set the limits; the counts use the asker
of the verified envelope, never a payload field:

- `InboundOpenPerAsker` (default 50): a new `request` from an asker who already has that many stored requests with
  status `Open` is dropped with "The proposer has too many open requests here.";
- `InboundOpenTotal` (default 500): a new `request` while that many stored requests asked by other instances are
  `Open` is dropped with "Too many open requests are waiting here."; requests this instance asked count toward
  neither cap, and a request that is decided, undecided or withdrawn frees its place; one that ended here because its
  asker was removed (job 1164) does not count toward this total, but still toward its asker's own cap above;
- `InboundStoreBytes` (default 48 MiB): every change `Receive` takes (`request`, `update`, `comment`, `verdict`,
  `reminder`, `suggestion`, `suggestion-answer`) is saved only while `requests.json` stays within it; a larger one
  is dropped with "The request file has no room for received messages." and the file is left byte-for-byte as it
  was. The rest of the 64 MiB file cap stays free for the user's own Send, Comment and Verdict, which save up to
  64 MiB;
- `InboundBytesPerAsker` (default 8 MiB, job 738): an asker's share is the saved bytes of every stored request that
  asker proposed, open or closed, each entry measured exactly as `requests.json` writes it
  (`RequestStore.EntryBytes`). A new `request` that would make the share larger than the limit is dropped with "The
  proposer has no room left here for more requests."; so is an `update` or `reminder` that would make the share
  larger than the limit and larger than it was. Closing a request does not free its share (only a later archive job
  will). An update that does not grow the share is taken even over the limit, and an update that closes an open
  request (decided, undecided or withdrawn, same round) is never refused by the share, so a peer at its share can
  still close its requests; it can push the share over the limit by at most one closing update per open request,
  and reopening is checked again. Requests this instance proposed never count, and `comment` and `verdict` (which
  change only those) are not checked against the share. The open caps are checked first; the share is checked
  before the byte budget, so when both would be exceeded the text is the share's.

Per participant and request (job 996; `RequestService.MaxPendingSuggestions` and `RequestService.MaxComments`, fixed,
not options), counted for the verified envelope's sender after the "already taken" replay check:

- a `suggestion` from a sender who already has 20 suggestions with status `Pending` on the request is dropped with
  "The participant already has 20 pending suggestions on this request."; accepted, rejected and dropped ones do not
  count;
- a `comment` from a sender who already has 200 comments on the request (all rounds) is dropped with "The
  participant already has 200 comments on this request."; the asker's own comments are never capped.

Such a drop leaves `requests.json` byte-for-byte unchanged and enqueues one sealed `cap-refusal` to the sender
(`{"requestId","item","itemId"}`, [messages.md](messages.md)), at most once per (sender, request, item, id) since
start and at most `RequestService.MaxCapNotices` (20) per (sender, request, item) since start (kept in memory, at
most 20 ids per (sender, request, item)); once 20 notices have gone out for one, every further over-cap blob for it
is dropped and counted the same way with no notice, so a participant posting fresh ids cannot fill the asker's
`outbox.json`. When the outbox cannot be saved the blob stays on the relay. A participant checks the caps
against its own copy only, so comments sent before the asker's update arrives can still be dropped there; the
notice tells it so. The inbound byte budget and the asker's share are unchanged.

These drops behave like every other: deleted from the relay, counted, the last reason shown in Settings. An update
that reopens a request is not checked against the open caps (only against the byte budget).

## Pages

A left sidebar (`Sidebar.razor`) holds the brand "Verdict" with an "E2EE" tag (`title="End-to-end encrypted"`), six
nav buttons Inbox, Sent, Drafts, Propose, Peers and Settings (each with an inline SVG icon, `aria-hidden="true"`; the
current one has `aria-current="page"`) and a footer. A nav button shows a count badge (`span.nav-badge`) only above
0: Inbox = open Inbox requests where this instance is a decider without a sent verdict; Sent = open Sent requests;
Drafts = drafts; Peers = peers. The sidebar is a `LiveComponent`, so badges follow `Changed` without a reload. The
footer shows an avatar with the first letter of the own name (uppercase, "?" without a name), the name (one line,
cut by CSS, full text in `title`) or "No name set", and below it the relay state (see "Relay state"). A request
opens from Inbox or Sent, and its Back button returns there. Errors have `role="alert"`, notes ("Saved.",
"Copied.", why the verdict is disabled, why Send is disabled) `role="status"`; form fields without a visible label
have an `aria-label` ("Option 2 title", "Role for <name>", "Choose <option>", ...).

- **Inbox / Sent**: one entry per request, newest first: the question, a details line and one status pill
  (`span.status-pill status-<kind>`, text and colour, see "Look"). The Inbox is one bordered list
  (`div.inbox-list`) of rows (`.inbox-row`; the whole row opens the request, the question is the button for the
  keyboard) with the pill and the time on the right; a dot (`span.unread-dot`, `aria-label` "Awaits your verdict")
  marks an open request where this instance is a decider without a sent verdict (the Inbox badge rule; there is no
  read state). Sent shows one card per request (`article.sent-item`) with the participant table below its head. Inbox pill: Decided → "Decided: <option>",
  Undecided → "Undecided", ended here → "Ended", open and escalated → "Escalated", open with the reminder note → "Reminder", open and this
  instance a decider without a sent verdict → "Open", any other open request → "Waiting". Sent pill: Decided,
  Undecided, Ended and Escalated as above, else "Open". Inbox details: asker (with the verified mark) · rule · "due
  <deadline>" when one is set and the request is not withdrawn;
  Sent details: rule · "N of M deciders answered" (always this plural wording). Sent
  adds per participant a row: role (Decider or Consulted), delivery state of the request message (not yet
  delivered, delivered with a tick, failed), comment count, and for a decider "Waiting" (as a pill; "—" once the
  request is withdrawn) or the option title. A withdrawn request has the pill "Withdrawn" in both lists.
  Under the Inbox list, a section "Ended" (`section.ended-section`, the same rows without the dot) holds the requests
  that ended here because their proposer was removed. It shows only when there are any, and the Inbox badge does not
  count them.
  Empty lists show an
  empty state: Inbox "No requests yet. You are all caught up." (without a relay URL it adds the hint pointing to
  Settings), Sent "You have not proposed anything yet.". An Inbox that holds only ended requests shows no empty
  state, only the hint without a relay URL and the "Ended" section.
- **Request**: a header with the question and the status pill (the Sent pill), then a meta line: asker, rule chip,
  "Round N" (from round 2), deadline; context below. A Decided request shows a banner: "Decided: <option>", the
  decided time, and "Decided by <names>": on the asker the deciders whose current verdict names the decided option
  (with the verified mark), or the asker's own name when it decided as asker, each such verdict's reason quoted
  below; on a participant "Decided by the proposer" when the asker decided after escalation, else no "by" part and no
  reasons. The asker's Reopen (optional new deadline, local time) sits in the banner; others never see it. The "New
  deadline" field is on one row with the Reopen button (`.reopen-row`: the label text, the field, then the button at
  the right; job 761). The label ("New deadline" / "Neue Frist", no hint, no tooltip) is one line in the form-label look (text-sm,
  weight 500, primary text colour; job 808), in `span.reopen-label-text` with `white-space: nowrap`, and the field
  is 150 px wide, so the row is as tall as its 32 px button and 340.47 px wide (361.34 px in German; measured in
  WKWebView, macOS, 1100 x 760 view, job 829). Each reason reads "<author>: <quote>", and the author and the quote
  share one line where the width allows (`li.decided-reason` has `white-space: normal`, more specific than
  `.wrap-text`; `q.reason-text` has `white-space: pre-line`, so a line break inside the reason still shows; job 829).
  A banner without a reason is as tall as the mockup's (78.58 px, measured in WKWebView, macOS, 1100 x 760 view).
  With the mockup's reason the banner is 124.27 px
  tall at the default window (measured in WKWebView, macOS, 1100 x 760 view; the mockup's 105.42 px, 143.11 px
  before job 829): the quote takes two lines beside the row where the mockup's takes one. When the banner is
  narrower than 640 px the Reopen row stacks under the decision text, at the left (`.decided-banner` becomes a
  column, `.reopen-section` is `align-items: flex-start`), with any refusal under it; the row itself stays one line
  (job 988). The threshold is the banner's own width, not the window's: `.request-detail` (the page's `<article>`)
  is `container: request-detail / inline-size`, and `@container request-detail (width < 640px)` holds the two rules;
  the banner has no horizontal margin and the article no padding, so the container's width is the banner's
  border-box width, and the sidebar and page layout do not matter. That is a window of about 912 px (estimated, not
  measured: the measured content box of window less 306 px plus the banner's 34 px of padding and border), so
  between about 912 px and 761 px the banner now stacks where it stayed side by side under the old 760 px window
  breakpoint, and nothing changes at the 1100 px default. Stacked, with the mockup's reason, the banner was 172.27 px
  tall at windows from 760 px down to 640 px (126.58 px without a reason; measured in WKWebView, macOS, light and
  dark alike, under the old 760 px breakpoint; the stacked layout is the same). An engine without container
  queries (before Safari/WKWebView 16, WebView2 105, WebKitGTK 2.40) ignores the block and keeps two columns at
  every width. The row does not wrap or shrink, so below about 647 px window width (about 668 px in German) the
  stacked row is wider than the banner (measured in WKWebView, macOS: the banner's content box is the window width
  less 306 px below the 1100 px default); there is no minimum window size.
  Windows (WebView2) and Linux (WebKitGTK) are not measured.
  A refusal shows under that row (`role="alert"`). Earlier rounds show as "Round N: <option title>, <date>".
  A request that ended here (job 1164) shows `div.ended-banner` (`role="status"`) with the reason and, when there is
  one, the own answer; the verdict controls, the comment form and the suggestion forms are gone, also when the proposer
  is removed while the page is open.
  The question, the cards, Add option and the verdict controls are the shared `DecisionScreen`
  ([decision-ui.md](decision-ui.md)); `RequestPage.razor` gives it the texts and the state, answers its callbacks and
  fills its slots (Back and the banner, the status pill, the facts and context, the suggestions, the chips and
  comments, "Send again"). "Decide as proposer" is a `DecideBox` of its own. `DecisionScreenHtmlTests` compares the
  page's HTML in six scenes with `tests/Verdict.Desktop.Tests/Fixtures/RequestPage/`; after a wanted change of the
  markup, run that class with `VERDICT_RECORD_HTML=1` to write the files again, and read their diff.
  Options are cards:
  title, then one list (`ProConList`) with each pro as "+" and each con as "−" (the marker has `aria-label`
  "Pro"/"Con"), "Recommended" on the recommended one. On a Decided request the decided option's card has the class
  `option-card-chosen` and a "Chosen" pill (`RequestView.DecidedId`). A request keeps the nav button it was
  opened from (Inbox or Sent) marked as the current page. A decider of an open request, and the asker of an escalated one, choose by clicking a card: every
  card holds a native radio (`name="verdict-choice"`, `aria-label` "Choose <title>") in one `role="radiogroup"`, so
  the keyboard reaches them; the chosen card gets class `selected` and a check, and "Your verdict: <title>" names
  it. The page has no `<select>`. The verdict panel has the optional reason and "Give verdict"; once the verdict is
  sent, or while the rule does not allow one yet (consult then owner, before every consulted person commented and
  before the deadline), the radios and the controls are disabled and the panel shows why (`role="status"`). A sent
  verdict that the asker has not taken yet has "Send again". When the answer was given in another program on the data
  folder (job 1159; found at a click, or by the sync while a card is chosen or a reason or comment typed but not sent),
  the page shows that answer and a notice (`section.answered-elsewhere`, for the asker's own decision where "Decide as
  proposer" was, for a decider, also an asker who is one, above the verdict panel) with "This request was already answered in another app on this computer. Your
  answer was not sent." (`role="status"`; German: "Diese Anfrage wurde bereits in einer anderen App auf diesem Computer
  beantwortet. Ihre Antwort wurde nicht gesendet.") and, as text to select, the typed reason (`.unsent-reason`) and
  comment (`.unsent-comment`). It also shows when that answer closed the request, and never for an answer given on
  this page or on a page with nothing unsent. Its `role="status"` paragraph is always in the DOM, empty and visually
  hidden without a notice, so a screen reader announces the text. A decider without a verdict on an open request sees
  "Reminder: your verdict is due by <deadline>." once it took a reminder (the asker as decider: from the reminder
  time). An escalated request says "The deadline passed; you decide." to the asker, with "Decide as proposer" for the
  chosen card, and "The deadline passed; the proposer decides." to everyone else. Participants show as chips (initial,
  name with the verified mark, role, and for a decider "Answered" or "Waiting"; for a consulted person "N comments",
  "1 comment", to the asker only) under "N of M deciders answered" and a native `<progress>` (value N, max M; no
  width style, the CSP forbids inline styles). Comments and the comment box follow.
- **Request, withdraw** (job 1112): the asker of an open request (`CanWithdraw`) has "Withdraw" (`button.withdraw`)
  above the question. It opens an inline confirm step in its place (`div.withdraw-step`, `role="group"`): "Withdraw
  this request? It cannot be reopened.", "Reason (optional)", Withdraw and Cancel; focus moves to Cancel. Cancel closes
  the step and drops the reason, and so does the request closing meanwhile. A refusal or a failed save shows in
  `p.withdraw-error` (`role="alert"`); the step and the reason stay while the request is open, and the message also
  shows when the request turned out to be closed (a due deadline applied first). A withdrawn request shows the banner
  "The proposer withdrew this request." (`p.withdrawn-banner`, `role="status"`, the undecided status tokens) to
  everyone, with the reason as the last comment. It shows no deadline (`RequestView.Deadline` is null) and no
  "Waiting": not on the chip of a decider who has not answered (`ParticipantView.Answer` is null) nor on a suggestion
  still pending. Answers already given still show.
- **Request, suggestions** (job 826): on a participant (`CanSuggest`) every option card sits in an `.option-slot` with
  a `.suggest-tools` group below it: "Rename", "Drop", "Add pro" and "Add con" (each with an `aria-label` naming
  the option, for example "Suggest renaming SQLite"), then each pro and con with "Change" and "Drop". Below the
  cards, "Suggest an option" opens a form with the title and the pros and cons, one per line. Every control opens one
  inline form (`div.suggest-form`, `role="group"`): the text field its change needs (Rename and Change start with the
  old text; a drop has none), an optional reason, "Send suggestion" and "Cancel"; a refusal shows in
  `p.suggest-error` (`role="alert"`) and the form stays. Opening a form moves focus to its first field (the text
  field, or the reason for a drop; `ElementReference.FocusAsync`, job 968). The page has no `<select>`. "Your suggestions" lists this
  instance's own suggestions: a line describing the change, the status pill "Waiting", "Accepted" or "Rejected" and
  the asker's note; a dropped one (job 996) shows "Dropped" and below it "The proposer dropped this suggestion: you
  already had 20 pending suggestions on this request." (`p.cap-dropped-suggestion`, `role="status"`). Each entry of
  `DroppedComments` shows in the comments section as "The proposer dropped your comment of <date>: you already had
  200 comments on this request." (`p.cap-dropped`, `role="status"`). While `ArgumentsChangedAt` is set a participant sees "The proposer changed the arguments on
  <date>." (`p.arguments-changed`, `role="status"`) above the options. On the asker a "Suggestions" section lists
  each suggestion (`article.suggestion`): the author with the verified mark, the time, the change line, the new
  option's arguments and "Reason: …"; a pending one has an optional note, "Accept" and "Reject". Accept is disabled
  while `CheckSuggestion` refuses, with that text below (`p.suggestion-refusal`, `role="status"`); a refused answer
  shows in `p.suggestion-error` (`role="alert"`) and announces nothing; an answered one shows its status pill and
  note. A successful Accept or Reject is announced in a visually hidden region that is always in the DOM
  (`div.suggestion-live`, `aria-live="polite"`, job 968): "Suggestion accepted: <change line>" or "Suggestion
  rejected: <change line>" (German "Vorschlag angenommen: …", "Vorschlag abgelehnt: …"). Every peer text
  (titles, arguments, reasons, notes, names) goes through `SafeText.Clean` or `OneLine` ("Peer text").
- **Drafts**: drafts pushed from Context, newest first: the question, "From Context: <note>", Open (the Propose page
  filled from the draft, showing "From Context: <note> (?d <key>)"; Send opens that draft) and Discard. Inbox and
  Sent list no drafts. The Request page of a request with a source shows the same "From Context" line. No drafts:
  an empty state.
- **Propose** (`ProposePage`, job 735; users see "Propose" and "proposer", while the model, the stored files and
  the wire keep the term `asker`; comments in `src/Verdict.Desktop/` say "proposer" in prose and name the model term
  only through identifiers such as `DecideAsAsker`, job 757, checked by `RenameTests`): four numbered sections.
  1 Question: question and context. 2 Options: two or more options (title, pros
  and cons one per line, add and remove) and the recommendation. 3 People: "me" and every peer, each with a
  segmented control (`role="radiogroup"`, `aria-label` "Role for <name>") Decides / Consulted / — (none); choosing
  one replaces the person's earlier role; a peer removed while the form is open leaves it, the rest stays (job 1164).
  4 Rules: a segmented control of the four rules with a one-line
  explanation of the chosen one (as [model.md](model.md) defines them), an optional deadline (local time of the
  clock's time zone) and what happens at it, "Supersedes" (none, or a decided request this instance asked, shown as
  "<question> (round N: <decided option>)"), with the note "Deciders who have not answered get one reminder a day
  before the deadline (or halfway there, if sooner)." Beside the form a "Decider preview" shows the question,
  "Proposed by <own name, or "me"> · <rule>" and the options with the Recommended badge, each with its pros on one
  line ("+ small, no server") and its cons on one line ("− one writer"): the entries are trimmed, blank lines are left
  out, each entry passes `SafeText.OneLine` and they are joined with ", " (an option without a pro or con has no such
  line; a long line wraps). Under the preview surface, inside the `aside`, the note `DeciderPreviewNote` is always
  shown (`p.helper-note.preview-note`, 11px): "Deciders get this request end-to-end encrypted and can comment before
  recording a verdict." (job 760). The preview follows every field on each keystroke (text fields update on input;
  below the form in a window narrower than 900px). Send is disabled while the page's check returns a text, shown next
  to it (`role="status"`): "The deadline is not a time." for a deadline field that does not parse, else `CheckDraft`.
  A refusal from `Send` itself (too large) shows with `role="alert"` and the form stays filled in. Opened with the key
  of a draft that is gone (sent or discarded; `FindDraft` finds only this instance's drafts), it shows the status
  notice `DraftGone` ("This draft is gone: ...") above an empty form, with no error and no "From Context" line. When
  the shown draft goes while the page is open, `Refresh` shows `DraftGoneWhileOpen`, hides the "From Context" line and
  keeps what was typed; either way Send then starts a new request without a Context source. The page's own send of the
  draft shows no notice.
- **Peers**: card sections. "Your card": the own name, the own fingerprint (`code.own-fingerprint`, `title` and
  `aria-label` "Your fingerprint", also before a name is set), a Copy button (`verdict.js` writes the clipboard; the
  only script besides Blazor's) and the card text. Below it (job 743, hidden with the hint until a name is set) the
  "Create invite code" button (`button.create-invite`, disabled and `aria-busy="true"` while the upload runs, so two
  clicks make one invite); after a click the code shows in a read-only field labelled "Invite code"
  (`textarea#invite-code.invite-code`, a text area as the card above it, so the code wraps in a narrow window) with its
  own Copy button (`button.copy-invite`, `aria-label` "Copy invite code", note in `role="status"`) and the note "Valid
  until <time>. Works once." (`.invite-note`); a refusal shows in `p.invite-error` (`role="alert"`). The page reads
  `App.Invite` on every render, so the first render after the expiry shows no code. Once the invitee's reply is taken
  (job 749) the used code is gone and the note "<name> accepted your invite and is now in your peers." shows in its
  place (`p.invite-accepted`, `role="status"`, the name through `SafeText.OneLine`) until a new invite is made; the peer
  list on the same page shows the new peer as Verified. When the peer was added Unverified because its name reads as the
  own name or a known peer's (`App.InviteAcceptedWarning`), a fixed line follows the note (`p.invite-accepted-warning`,
  `role="alert"`): "This peer is not verified, because its name reads like your own or like a peer you know. Compare
  fingerprints before you trust it.", or, when a peer verified under the exact same name lost its flag by it, "This peer
  is not verified, and a peer you had verified under the same name is no longer verified either. Compare both
  fingerprints before you trust them.". "Add a peer": under the heading a muted hint line
  (`p#add-peer-hint.hint.helper-note`, "Paste a peer card or an invite code.") that the box points to with
  `aria-describedby`; one box to paste a peer's card or an invite code (the placeholder names both). Text that starts
  with `verdict-invite-` after trimming goes to `AcceptInviteAsync` (an old v1 code and an unknown version so get "The
  invite code is not valid."), anything else to `AddPeerAsync`; while the fetch or the wait for the identity lock runs
  (job 814) the Add button is disabled and `aria-busy="true"`; on success the box is cleared and the inviter is listed
  as Verified, on a refusal the text stays and the alert shows it. "Your peers": each peer's name, its fingerprint
  (`<code class="fingerprint">`, monospace) and its status as text, "Verified" or "Unverified", or an empty state
  without peers. An Unverified peer has Verify, which opens the compare step inline under that peer (one at a time):
  "Your fingerprint" and "<name>'s fingerprint" side by side, with "Cancel" (changes and saves nothing) and then "They
  match: mark verified" (marks the peer Verified and saves), in the mockup's order. Verify captures the peer's
  `PeerView`; the box shows that captured name and fingerprint (also when a refresh arrives while it is open), and "They
  match" calls `MarkPeerVerifiedAsync(captured)` (job 822). When the saved card changed meanwhile, the peer stays
  Unverified, `p.verify-error` shows `PeerCardChanged`, and the box stays open for that peer with the new card captured,
  so a second "They match" marks the card now shown; any other outcome closes the box. The compare box is a labelled
  group ("Compare fingerprints", `tabindex="-1"`): Verify moves focus into it and Cancel puts focus back on that peer's
  Verify button; Confirm moves none (job 736). A Verified peer has "Remove verification", which calls
  `RemovePeerVerificationAsync`; while another program holds the identity lock the clicked button is disabled and
  `aria-busy="true"` until the change ends (job 814), and every other peer's Verify, Remove verification and They
  match button is disabled meanwhile (job 968), so a click on it cannot be lost; a
  refusal shows in `p.verify-error` (`role="alert"`), for a lock held past the wait "The data folder is in use by
  another program.". The user compares the two fingerprints with the peer out of band (in person or on a call); the flag
  is advisory and changes no inbound rule. Busy texts (job 968): one visually hidden region that is always in the DOM
  (`div.peers-busy`, `role="status"`, `aria-live="polite"`) holds "Creating invite code…" while Create invite code
  runs, "Adding peer…" while Add runs and "Saving verification…" while a peer's Verified flag changes (German
  "Einladungscode wird erstellt…", "Kontakt wird hinzugefügt…", "Bestätigung wird gespeichert…"; texts of actions
  that run at once are joined with a space), and is empty otherwise.
  Every peer has Remove (job 1164), which opens a confirm step under that peer (`div.remove-step`, the look of Withdraw:
  "Remove <name> from your peers?", a note, Remove and Cancel, focus on Cancel). Confirming calls `RemovePeerAsync`;
  meanwhile the button is busy, the list's other buttons are disabled and the busy region holds "Removing the peer…"
  ("Der Kontakt wird entfernt…"). Afterwards focus goes to the "Your peers" heading. A refusal shows under the peer
  (`div.remove-error`, `role="alert"`) with a button per blocking request that opens it; Back on that page returns to
  Peers. A request that closes meanwhile leaves the refusal, which goes with its last one. When another program removed
  the peer first, the page treats it as done.
- **Verified mark**: `VerifiedMark` puts `<span class="verified verified-icon" role="img" title="Verified peer"
  aria-label="Verified peer">` with the tick icon after a Verified peer's name on the Peers list, the Inbox asker, the Request page asker ("Proposed by …"), the
  participant chips (Request page) and rows (Sent), the "Decided by" names and comment authors; outside the
  ellipsis-cut name, so a long name cannot hide it. Unverified peers, the own instance and "Unknown peer" never
  carry it.
- **Removed mark** (job 1164): `RemovedMark` puts `<span class="removed-mark">removed</span>` ("entfernt") after the
  name of a person who was removed, wherever `VerifiedMark` follows a name in a request. It is an element of its own
  beside the ellipsis-cut name, so a peer named "Anna (removed)" does not look removed.
- **Peer file banner** (job 819): while `PeerFileUnreadable` is set (see "Inbound rules"), `PeerFileBanner` (a
  `LiveComponent` that `App` renders first in `main .page-body`, above the page) shows on every page one
  `p.notice.peer-file-banner` with `role="alert"` (a fault the user must act on, as the errors): "Your peer list
  can't be read, so new mail isn't received. Check the data folder or restore peers.json." (German: "Ihre
  Kontaktliste kann nicht gelesen werden, daher wird keine neue Post empfangen. Prüfen Sie den Datenordner oder
  stellen Sie peers.json wieder her."). A fixed text only: no path, no exception text, no peer text. Its CSS rule
  takes the escalated notice's tokens (`--status-escalated-bg/-border/-fg`). It goes by itself after the next poll
  once the file can be read again; it is not shown for the start error, for `AddPeer`/`MarkPeerVerified`/`RemovePeerVerification` failures
  or for `settings.json`. While `RequestFileUnreadable` or `OutboxFileUnreadable` is set, a second line of the same look
  (`.request-file-banner`, `.outbox-file-banner`) names `requests.json` or `outbox.json`: "Your requests can't be read,
  so nothing is saved and new mail isn't received. Check the data folder or restore requests.json." and "Your unsent
  messages can't be read, ..." (job 1159). `CommitFileUnreadable` shows `.commit-file-banner`: "An interrupted save
  can't be read, so nothing is saved and new mail isn't received. Check the file commit.json in the data folder."
- **Settings**: groups in the mockup's order (job 741). Profile (`section.profile`, `aria-label` "Profile"): name
  and relay URL with the one-line relay state below it (`.relay-inline-status`, see "Relay state"), saved by one
  Save; three metric cards side by side (`.metrics-grid`, three columns): Refused messages (count and last reason),
  Refused pushed questions (count since start and last fixed reason) and Repeated verdicts
  (`section.repeated-verdicts`: the count since start and, once there is one, "Last from <name>" with the peer's name
  through `SafeText.OneLine`; job 866); Updates: on/off, channel, interval, its own Save, the version and the
  last update outcome ([update.md](update.md)); then the parts the mockup does not have: Appearance (theme
  buttons, custom theme rows, New theme… and the theme editor, [themes.md](themes.md)) and Language.

## Look

The look follows the approved mockup `docs/design/mockup.html` (job 723); its demo controls (theme toggle, variant
switch, "Simulate rule lock", DEMO labels) are not part of the app. Since job 741 the component rules of `app.css`
are the mockup's own (same selectors and declarations, in its order, between the tokens and the app-only rules at
the end), and the pages render the mockup's markup and class names; the hooks tests and `aria-*` rely on stay as
extra classes. The rules for the shared decision screen are also in `decision.css`, for other hosts
([decision-ui.md](decision-ui.md)): change both together. See "Screenshots" for the check and the listed differences.

- **Tokens**: every colour is a CSS custom property in `:root` of `wwwroot/app.css` (light theme), and every one is
  redefined in `@media (prefers-color-scheme: dark)`; the default theme, Verdict, follows the system setting. Other
  themes override the tokens through a constructed stylesheet ([themes.md](themes.md)). No rule
  outside the token declarations names a colour (no `#hex`, `rgb(`, `hsl(` or named colour); alpha colours are
  8-digit hex tokens. Fonts are system stacks (`--font-sans`, `--font-mono`); spacing and radii are tokens too.
- **Contrast**: each status pill (fg on bg), every text token on every background and the other pairs in
  [themes.md](themes.md) reach their limit (4.5:1, 3:1 for borders) in both modes; the mockup's translucent backgrounds and borders are stored as opaque blends
  ([themes.md](themes.md), "Opaque blends"). A blend cannot darken with what is under it, so the badge of the
  active nav row uses `--border-default` (`.nav-item.active .nav-badge`).
  The hovered primary button (`--text-on-accent` on `--accent-primary-hover`) is held to 4.5:1 too.
- **Pills**: kinds open (blue), waiting (amber), decided (green), undecided (grey), escalated (red), reminder
  (violet); the text always names the state, the colour only repeats it.
- **CSP**: `index.html` (with its CSP) is unchanged; `verdict.js` adds only `verdictTheme` (job 728). `app.css` loads nothing (no `url(`,
  `@import` or `@font-face`); no Razor source has a `style=` attribute, `<img`, `<link`, a URL with a host or
  `MarkupString`; icons are inline SVG (`Icon.razor` in `src/Verdict.DecisionUi/`, no `xmlns`).
  The answered bar is a native `<progress>`.
  Option cards and segmented controls hide the native radio visually but keep it focusable; the focus ring shows on
  the card or segment (`:focus-within`, `:has(input:focus-visible)`).

## Relay state

`RequestService.RelayState` (job 721) says whether the app reaches its relay; `RelayHost` is the `Uri.Host` of the relay
URL and `LastContact` the clock's time at the end of the last poll that reached the relay (in memory only, never
saved; a restart starts without one). The state comes from `RelayPoller.PollFinished` ([relay.md](relay.md)), for
the background loop and `PollOnceAsync` alike; a poll of a poller for an earlier URL is ignored. Retrying is
unchanged: the next poll runs at its interval and outbox items keep their retry times.

| State | When | Sidebar (label / sub-line) | Settings line |
|-------|------|----------------------------|---------------|
| `NotSet` | no relay URL | "No relay — set one in Settings" (a button that opens Settings) | "No relay — enter a URL above" |
| `Checking` | a URL, no finished poll since start or since the URL changed | "Connecting to relay…" / host | "Connecting to relay… · host" |
| `Connected` | the last poll reached the relay (fetch succeeded, or a post was delivered) | "Relay connected" / host | "Relay connected · host" |
| `Offline` | the last poll did not reach the relay | "Relay offline · retrying" / last contact | "Relay offline · retrying (last contact)" |

The last contact reads "Last contact N min ago" with N the whole minutes from `LastContact` to the clock's now,
rounded down; under one minute "Last contact just now"; without a contact since start (or since the URL changed)
"No contact since start". It is computed on each render, so it moves on every `Changed` (at least every poll), not
on a timer of its own.

Saving another relay URL sets `Checking` and clears `LastContact`; saving a blank URL gives `NotSet`; the same URL
again keeps the state. Every change raises `Changed`, so the sidebar and Settings render it without a reload.

Only the fixed texts above and the host of the own relay URL (through `SafeText.OneLine`, Razor-encoded) are shown,
never an exception, a status code, a relay answer or peer text. The coloured dot (`RelayStatus.razor`, tokens
`--conn-connected`, `--conn-offline`, `--conn-missing`, `--conn-checking`: green, red, amber, grey) is
`aria-hidden="true"`; the text alone carries the state. The sidebar block has no `role="status"` so screen readers
are not interrupted on every poll; the Settings line has
`role="status"`.

## Language

The UI shows English or German. Settings has a Language section after Appearance: a radiogroup System / English /
Deutsch (the names `English` and `Deutsch` are never translated). A choice is saved at once
(`VerdictApp.SetLanguage`, `language` in `settings.json`) and every page and the sidebar re-render in it without a
restart; a value other than `system`, `en` or `de` is refused with `VerdictApp.LanguageRefused`.

- **Resolution** (`VerdictApp.TextsOf`): `en` is English, `de` German; `system` is German when the system UI culture
  (`VerdictAppOptions.SystemCulture`, by default `CultureInfo.CurrentUICulture`) has the neutral language `de`
  (`de-DE`, `de-CH`, `de-AT`, ...) and English otherwise. Dates (`Texts.Date`, format `g` in the clock's time zone)
  and numbers use the system culture with `system` (so `de-DE` shows `16.12.2026 20:32`, `fr-FR` English texts with
  French dates), `en` with English and `de-DE` with Deutsch.
- **The start error** (the data folder could not be opened, so the setting is unknown) shows in the system language
  (`StartResult.Texts`).
- **Files**: `src/Verdict.Desktop/Resources/Strings.resx` (English, keys by name) and `Strings.de.resx` (German) hold
  the UI texts; `Fixed.resx` / `Fixed.de.resx` map each fixed refusal text, keyed by its exact English text, to
  German. The core keeps English fixed texts (logs, `update.log`, files and tests use them); `Texts.Fixed` translates
  one when it is shown and shows an unknown text (a peer's, or a text not in the table) unchanged. Only the `en` and
  `de` satellite assemblies are built (`SatelliteResourceLanguages`).
- **Peer text is never translated**: names, questions, options, comments render as received, even when they equal a
  UI text.
- **Plurals**: `Texts.Count(n, one, many)` picks the `...One` or `...Many` key (`1 Kommentar`, `2 Kommentare`,
  `Letzter Kontakt vor 5 Min.`).
- **Adding a string**: add the key with its English text to `Strings.resx` and the German text to `Strings.de.resx`
  (same `{n}` placeholders), then use `Texts.Get("Key")` or `Texts.Format("Key", ...)` in the page; a component that
  inherits `LiveComponent` has `Texts`, others inject `VerdictApp`. A new fixed text needs its German line in
  `Fixed.de.resx` and the name in `Fixed.resx`. `LocalisationTests` checks both tables and that no `.razor` file has
  English text outside `@`.
- **Which texts are fixed texts** (`LocalisationTests.FixedResource_NamesExactlyTheFixedTexts`, over the `.cs` files
  of Core without `Outputs/`, Identity and Desktop): a public `VerdictApp` constant that ends in `.`; a single
  literal thrown as the whole message of a fixed exception type (`new ...Exception("...")`); and every whole-sentence
  literal (upper-case first letter, a space, a final `.`, no `{`) that is the value of a `const string` or stands
  alone after `return`, `=`, `?`, `:` or `??`: the draft checks of `DecisionRequest.FindOpenFailure` ("The question
  is blank." shows as `Die Frage ist leer.` on Propose), the payload and record `Error` constants, the intake
  refusals, and the texts `VerdictApp` returns for an action or an inbound message. Literals in comments, in a `+`
  concatenation, in a comparison and in the arguments of another exception type do not count; any other exclusion is
  one entry with its reason in the test's `NotFixed` list (empty today). `Fixed.resx` may have no other name.
- **File messages of Identity** (job 827): `<file name> <ending>.` (`The theme file is a link.`) is built by
  concatenation, so it is not in `Fixed.resx`. `Texts.Fixed` splits a German text into one of the file names in
  `Texts.IdentityFileNames` and one of the endings in `Texts.IdentityEndings` and formats the ending key
  (`IdentityEnding...`, text with `{0}`) with the file-name key (`IdentityFile...`) from `Strings.resx` and
  `Strings.de.resx`; a whole sentence in `Fixed.resx` wins, and any other text (a peer's `Anna is a link.`, an
  unknown file name) stays as it is. To add a file name or an ending, add its key to both resx files and its line to
  the matching dictionary in `Texts`; `IdentityMessagesTests` reads Identity's sources and fails when a name or an
  ending has no key.
- **Address** (job 971, decision record 003): German texts address the user formally (`Sie`, `Ihr`) or not at all
  (`Kontaktkarte oder Einladungscode einfügen.`), never with `du`. `GermanAddressTests` fails on an informal form
  (du, dich, dir, dein…, euch, euer…, du imperatives such as `Versuche`, `Füge`, `Wähle`) in any value of
  `Strings.de.resx` or `Fixed.de.resx`, naming the key and the word; it has no exclusion list.
- **Not translated**: Core's `Outputs/` texts, `update.log` and other logs. The contrast warnings of a custom theme
  are translated ([themes.md](themes.md), "Contrast").

## Peer text

`SafeText` is in `src/Verdict.Core/` (public), so the decision screen, `Verdict.Requests` and the app clean text with
the same code.

Every peer text (names, questions, context, options, pros, cons, comments) goes through `SafeText.Clean` (multi-line)
or `SafeText.OneLine` (newlines to spaces) before it renders: control characters, bidi marks, embeddings, overrides
and isolates and invisible spacers (U+200B, U+2060, U+FEFF; the joiners U+200C and U+200D stay) become U+FFFD, so
text cannot show reversed or pass for another name, and Razor encodes
the rest, so markup shows as literal text. One-line fields are cut with an ellipsis by CSS and carry the full text in
`title`. No page uses `MarkupString` (a test checks the sources). The page's CSP is `default-src 'none'` with
`script-src 'self'` and `style-src 'self'`.

## Screenshots

`MockupParityTests` (job 741) parse the `<style>` of `docs/design/mockup.html` and `app.css`: every mockup rule
whose classes all appear in the rendered scenes must be in `app.css` with the same selector and declarations, and
the tokens must equal the mockup's or be listed in [themes.md](themes.md) ("Contrast": the table of changes and
"Opaque blends"). `Scenes` (tests) builds each mockup screen in the app with the mockup's people, questions,
options and times: `inbox`, `request-open`, `request-decided`, `sent`, `drafts`, `propose`, `peers`, `settings`,
and the app-only `extra-drafts` (two drafts) and `extra-peers` (the compare step); `ShotScenes` checks their parts.
When the environment variable `VERDICT_SHOTS` names a folder, each `ShotScenes` test also writes `<screen>.html`
(a static document around the rendered markup) and a copy of `app.css` there; unset, nothing is written. A local
script outside the repo (the job's records) photographs these files and the mockup side by side in both modes.

Rules that differ from the mockup (the exceptions list of `MockupParityTests`, at most 25):

| Selector | Property | Why |
|----------|----------|-----|
| `.nav-item` | `color` | `--text-sidebar`, so a theme's `sidebar-text` has a token |
| `.nav-badge` | `color` | `--text-badge`, so a theme's `tag-text` has a token |
| `.conn-dot-connected` | `background-color` | `--conn-connected`, the relay state's own token |
| `.verified-icon` | `color` | `--verified-fg`, the verified mark's own token and contrast pair |
| `.input` | `width` | `calc(100% - 22px)`: the app keeps the browser's content-box sizing |
| `.textarea` | `width` | `calc(100% - 22px)`: the app keeps the browser's content-box sizing |
| `.rule-desc` | `display` | the mockup hides it for its DEMO toggle; the app renders only the chosen rule's |
| `.relay-inline-status` | `display` | the mockup hides it for its DEMO control; the app renders one state |
| `.rec-toggle-track::after` | `background-color` | `--toggle-knob`: no colour literal outside the tokens |

Where the mockup styles a checked DEMO radio (`#nav-inbox:checked ~ …`, `#opt-sqlite:checked ~ …`), the app sets a
class with the same declarations: `.nav-item.active` and `.option-card.selected`.

The request page's Back is a ghost button (`btn btn-ghost`): transparent at rest and filled with `--bg-nav-hover`
only on hover, in the app and in the mockup (job 759, the decision on backlog #84). The mockup's active-item rules
select `label.nav-item[for="nav-…"]` only, so its Back label and relay link, which are also labels for a nav radio,
no longer take the active sidebar item's look.

What the app's screens show differently from the mockup's (behaviour and texts stay, the spec's rule):

- All screens: dates in the user's format ("3/2/2026 9:00 AM") instead of ISO; no DEMO control; the tokens of the
  "Contrast" table; the active nav row's badge colour.
- Inbox: a row with a deadline also shows "due <deadline>"; the rule reads "All agree" where the mockup says
  "Unanimous".
- Request, open: "0 of 1 deciders answered" (always the plural); a consulted person's comment count shows only to
  the asker; the comment box says "Add a comment" and stays inside its card.
- Request, decided: the asker's view (only the asker sees Reopen and the reasons), so the sidebar shows Alice and
  Sent is current; the "New deadline" field is on one row with the Reopen button, left of it, with its label text
  on two lines, so a banner without a reason keeps the mockup's height; each reason's author and quote share one
  line, but the quote has less room beside the row, so with a reason the banner is taller than the mockup's
  (124.27 px against 105.42 px, measured in WKWebView at 1100 px); when the banner is narrower than 640 px
  (`@container request-detail (width < 640px)`) the row stacks under the decision text; a decider's chip says
  "Answered"; no "Published as ADR" line.
- Sent: the card's head also shows the rule and "N of M deciders answered".
- Propose: the helper note under the preview says "Deciders get this request end-to-end encrypted and can comment
  before recording a verdict." instead of the mockup's "Deciders see encrypted options ...", because deciders see
  the options in plain text and only the delivery is encrypted; an empty field has no sample placeholder.
- Peers: "Copy" instead of "Copy my card", the card text is shown at once, the list is headed "Your peers", and a
  verified peer has the "Remove verification" button instead of a menu. "Your card" also has the "Create invite
  code" button and, after a click, the invite code field with its Copy button and the "Valid until" note; the
  "Add a peer" placeholder names the invite code too and the hint under the heading says the same (jobs 743, 816; the mockup has no invite code). They use the
  mockup's classes (`btn`, `textarea`, `textarea-mono`, `form-label`, `peer-action-row`, `helper-note`,
  `own-card-box`), with no new CSS rule.
- Settings: Appearance and Language follow below Updates.

## Tests

`RequestServiceTests` and `BaseFolderTests` cover the switches and settings of `Verdict.Requests`, a failed save and a
folder of the earlier code; the other tests here drive the same service through the desktop app. `PackageTests`
(`tests/Verdict.DecisionUi.Tests/`) packs the five libraries and runs `tests/RequestHost`, which knows only the
packages: a proposer and a decider exchange a request over a relay in memory, a request from an unknown sender and one
with a changed byte are refused, and `--break byte` and `--break stranger` show that a failing step exits non-zero.
It also kills a host in the middle of a poll and checks that another one on the same folder sends its answer once.

Two programs on one folder (job 1159): `SharedFolderTests` opens two instances on Bob's folder (`Network.Open` twice
with one name and two seeds), `SharedRequestPageTests` has the request page and the banners, and
`SharedFolderFilesTests` (Core.Tests) the commit journal, the invite list and the two extra locks.

`tests/Verdict.Desktop.Tests/` (bUnit 2.13.3, with `Microsoft.Extensions.Validation` 10.0.16 pinned for
GHSA-rqwp-67g9-2w53): `Network` runs one real relay in `WebApplicationFactory` with the fake clock and opens
instances on their own folders; tests call `PollOnceAsync` per instance (only a few tests of the loops themselves call `Start`), and post forged
blobs straight to the relay. `Open(.., relaySwitch:)` puts a `RelaySwitch` (a `DelegatingHandler`) between an
instance and the relay: `Down` makes every request fail with a connection error, `GetsOnly` limits that to the
fetch. `Solo`'s `CountingHandler` answers 500, with an optional `Body`. Page tests render one bUnit context per instance; every `WaitForAssertion` takes
`Wait.Limit` (10 s). The fixed random and nonce sources and the temp folder are linked from `Verdict.Core.Tests`.
An assertion on app state, a callback or a result after a `.Click()` or `.Change()` that starts an async handler
waits with `WaitForAssertion`/`WaitForState` and `Wait.Limit` first; only a handler that completes synchronously is
checked directly.
