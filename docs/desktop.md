# Desktop app

`src/Verdict.Desktop/` (backlog #5): a Photino.Blazor window (`Photino.Blazor` 4.0.13, the one package it adds) to
ask, read and answer decision requests with peers over the relay. `OutputType` is `WinExe`; the runtime identifiers
stay `osx-arm64;win-x64` (the release builds both).

## Start and data folder

`Program.Main` opens `<ApplicationData>/Verdict` (`Environment.SpecialFolder.ApplicationData`: `~/.config/Verdict`
on macOS and Linux, `%APPDATA%\Verdict` on Windows) through `VerdictApp`, registers it and shows the window
(1100 x 750, browser permissions not granted). A data file the stores refuse shows its fixed message instead of the
pages; nothing is overwritten. Once settings name a relay URL, `VerdictApp.Start` runs `RelayPoller.RunAsync` in the
background (every 60 s); saving another relay URL restarts it.

The folder holds, all owner-only (0600 files in a 0700 folder on Unix, checked like the keys, see
[identity.md](identity.md)):

| File | Store | Content |
|------|-------|---------|
| `signing.key`, `sealing.key` | `KeyStore` | the instance keys |
| `peers.json` | `PeerStore` | the peer book |
| `settings.json` | `SettingsStore` | `{"version":1,"name","relayUrl"}`; no file: no name, no relay |
| `requests.json` | `RequestStore` | every request this instance asked or received, as a `DecisionRecord` plus the revision, comment ids taken, deciders who answered, its own verdict and the outbox item per participant |
| `outbox.json` | `FileOutboxStore` | the relay outbox (`IOutboxStore`): blobs until delivered, then state only |

Every store writes a `.new` file (created owner-only) and renames it over the old one. A file that is a link, not a
regular file, owned by another user, open to group or others, over its size limit (settings 64 KiB, requests
64 MiB, outbox 96 MiB) or of another shape or version is refused with a fixed `IdentityException` ("The request
file is not valid.", "The outbox file is a link.", ...) and left as it is.

## VerdictApp

`VerdictApp` (internal) is the one service the pages use; tests drive it directly. It takes the folder, the clock
(`TimeProvider`), `IRandomSource`, `INonceSource`, the curve and the `HttpClient`. One lock guards its state; every
change is made on a copy (`DecisionRequest.FromRecord`), saved to `requests.json`, then the new outbox items are
added to `outbox.json`; when a save fails nothing changes and the action returns "The change could not be saved.".
`Changed` fires after every change, poll and delivery state; the pages render again on it.

Actions return null or a fixed text (never peer text):

- `SaveSettings(name, relayUrl)`: refuses a blank name ("The name is blank."), a name over 100 UTF-8 bytes, and a
  relay URL that is not `https://`, or `http://` to a loopback host (`localhost`, `127.0.0.1`, `::1`), or holds user
  info ("The relay URL must use https://, or http:// to this computer."). A blank relay URL means none.
- `AddPeer(card)`: `PeerCard.Parse` then `PeerBook.Add`; their refusal text is shown and nothing changes.
- `Send(draft)`: builds the request (id: 16 bytes from `IRandomSource`, base64url; option ids `o1`, `o2`, ...;
  pros and cons one per line), `Open`s it (a `DecisionException` text is shown and nothing is sent), seals one
  `request` message per participant other than this instance (every participant must be a peer), stores the request
  and enqueues the blobs. A sealed message over 65536 bytes refuses the whole request: "The request is too large to
  send.".
- `Comment(key, text)` and `GiveVerdict(key, option, reason)`: the model checks them on a copy first. The asker
  applies them at once and sends an update; any other participant sends a `comment` or signed `verdict` message to
  the asker (and keeps its own verdict choice to show). The asker is the authority: participants see comments and
  the decision once the asker's update arrives. A verdict is final: once the asker has it (its own record, or the
  asker's latest update lists the decider in `answered`) `GiveVerdict` refuses ("Your verdict is already given.").
  Until then the control shows "Your verdict is sent; the asker has not taken it yet." and, while the rule allows a
  verdict on the decider's clock, a "Send again" button that sends the same option again (a different one is
  refused). So a verdict the asker dropped, for example because its clock had not yet passed the deadline, is not
  stuck; a copy the asker already took is dropped there as a repeat.

## Inbound rules

`MessageInbox` (the poller's `IRelayInbox`) hands each blob to `VerdictApp.Receive`. A blob is taken only when:

- it opens (`Envelope.Open`: addressed to this instance, signed by a peer);
- `request`: it names this instance as decider or consulted, and its (asker, id) is new;
- `update`: it comes from the asker of a known request and its revision is above the stored one;
- `comment`: it is for a request this instance asked, from a participant, with a comment id not taken from that
  author before;
- `verdict`: it is for a request this instance asked, from a decider who has no verdict on it yet ("The decider
  has already given a verdict."): a verdict is final, because its payload has no id or counter and a replayed
  older verdict must not replace a newer one;
- any other kind is refused.

Every other blob is dropped: it changes nothing, is never answered, is deleted from the relay (accepted, so 100
dropped blobs cannot hide newer ones) and raises the refused count. Settings shows the count (since start) and the
last fixed reason ("The update is not newer than the one held.", "The message kind is not known.", the envelope's
own texts, ...). Only a failed save leaves a blob on the relay for the next poll.

## Pages

A left navigation switches between Inbox, Sent, Ask, Peers and Settings (the current one has
`aria-current="page"`); a request opens from Inbox or Sent, and its Back button returns there. Errors have
`role="alert"`, notes ("Saved.", "Copied.", why the verdict is disabled) `role="status"`; form fields without a
visible label have an `aria-label` ("Option 2 title", "Decides: <name>", ...).

- **Inbox / Sent**: requests, newest first (an empty Inbox without a relay URL points to Settings), with status ("Decided: <option>" once decided). Sent adds per
  participant a row: role (Decider or Consulted), delivery state of the request message (not yet delivered,
  delivered, failed), comment count, and for a decider "Waiting" or the option title.
- **Request**: question, asker, rule, deadline, context, options with pros and cons (the recommendation marked),
  the participant rows (participants other than the asker see only "Answered" or "Waiting", no delivery state),
  comments and the comment box. A decider gets the verdict control (option and optional reason); once the verdict
  is sent, or while the rule does not allow a verdict yet (consult then owner, before every consulted person
  commented and before the deadline), it is disabled and shows why.
- **Ask**: question, context, two or more options (title, pros and cons one per line, add and remove), the
  recommendation, deciders and consulted people from the peers and "me", the rule, an optional deadline (local time
  of the clock's time zone) and what happens at it. A refusal shows next to Send and the form stays filled in.
- **Peers**: the own card with a Copy button (`verdict.js` writes the clipboard; the only script besides Blazor's),
  a box to paste a peer's card, and the peer list.
- **Settings**: name, relay URL, the refused-message count and last reason.

## Peer text

Every peer text (names, questions, context, options, pros, cons, comments) goes through `SafeText.Clean` (multi-line)
or `SafeText.OneLine` (newlines to spaces) before it renders: control characters, bidi marks, embeddings, overrides
and isolates and invisible spacers (U+200B, U+2060, U+FEFF; the joiners U+200C and U+200D stay) become U+FFFD, so
text cannot show reversed or pass for another name, and Razor encodes
the rest, so markup shows as literal text. One-line fields are cut with an ellipsis by CSS and carry the full text in
`title`. No page uses `MarkupString` (a test checks the sources). The page's CSP is `default-src 'none'` with
`script-src 'self'` and `style-src 'self'`.

## Tests

`tests/Verdict.Desktop.Tests/` (bUnit 2.13.3, with `Microsoft.Extensions.Validation` 10.0.16 pinned for
GHSA-rqwp-67g9-2w53): `Network` runs one real relay in `WebApplicationFactory` with the fake clock and opens
instances on their own folders; tests call `PollOnceAsync` per instance, never the background loop, and post forged
blobs straight to the relay. Page tests render one bUnit context per instance; every `WaitForAssertion` takes
`Wait.Limit` (10 s). The fixed random and nonce sources and the temp folder are linked from `Verdict.Core.Tests`.
