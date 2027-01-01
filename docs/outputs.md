# Output channels

Every decided request is published on each configured output channel. Code: `src/Verdict.Core/Outputs/` (the
interface, the queue, the ADR text, the decision JSON, the Context `!d` text, the webhook signature and the config
parser; no file or process access) and `src/Verdict.Outputs/` (the ADR-in-git, Context drop and webhook channels, the
config file and the JSON queue store; it references Core and Verdict.Native, see [native.md](native.md)). The
desktop service wires them up with #5.

## Pipeline

- `DecisionRecord.From(request)` takes an immutable snapshot of a `Decided` request (lists are copies). Any other
  status throws `DecisionException` "Only a decided request can be published.".
- Rounds (job 709): the record has `Round` and `Supersedes` (a `DecisionRef`). For round N ≥ 2 of a reopened
  request `Supersedes` is (own id, N-1); for round 1 it is the request's own `Supersedes` (or null).
  `PublicationId` is the request id for round 1 and `<id>@<N>` from round 2 on; the queue and every channel name a
  publication by it, so round 2 of a published request is published again.
- `IOutputChannel`: `Name` and `PublishAsync(record, cancel)` returning a `PublishResult`: `Published`,
  `RetryLater(error)` or `Failed(error)`. Errors are fixed texts, never peer text or paths.
- `OutputQueue(channels, store, time)`: `Enqueue(record)` adds one `OutputItem` per channel (a channel that already
  has an item for this `PublicationId` keeps it). `RunDueAsync` runs every due item, one run at a time (a second
  concurrent call waits and then finds nothing due).
  - `Published`: the item is done.
  - `RetryLater`: `Attempts` goes up, `LastError` is set and the next attempt waits `RelayOutbox.RetryDelay`
    (30 s, doubling, capped at 1 h).
  - `Failed`: never retried.
  - A channel that throws counts as `RetryLater` "The channel threw an error."; an item whose channel is no longer
    configured as `RetryLater` "No channel with this name is configured.".
  - `Failures` lists the items whose last attempt failed (pending a retry or failed for good), with attempts and last
    error, until they are published.
- Stores: `InMemoryOutputStore` (tests) and `JsonOutputStore(path)`: one JSON file with every item and its record,
  rewritten on each change through a new temp file (`<path>.<random>.tmp`, created, never reused) renamed over it, so
  a restart keeps pending items (with each record's `ContextSource`, `Round` and `Supersedes`; an older file without
  them reads as round 1, null). An
  unreadable file throws `InvalidDataException` "The output queue file cannot be read.".

## Config file

`OutputConfigFile.Load(path)` reads it; a missing file means no channels, and a file over 1 MB is refused ("The output
config file is larger than 1 MB."). `OutputConfig.Parse(json)`:

```json
{
  "channels": [
    {
      "type": "adr-git",
      "name": "team decisions",
      "repository": "/Users/me/src/team-decisions",
      "folder": "docs/adr",
      "branch": "main"
    },
    { "type": "context", "name": "context", "folder": "/Users/me/Context/verdict-inbox" },
    {
      "type": "webhook",
      "name": "chat bot",
      "url": "https://hooks.example.com/verdict",
      "secretFile": "/Users/me/.config/verdict/webhook.secret"
    }
  ]
}
```

| Type | Key | Rule |
|------|-----|------|
| all | `type` | `adr-git`, `context` or `webhook` |
| all | `name` | non-blank, unique across all channels (case-insensitive) |
| `adr-git` | `repository` | absolute path of a git work tree |
| `adr-git` | `folder` | relative, no `..` segment; default `docs/adr` |
| `adr-git` | `branch` | optional; when set, commits happen only while HEAD is on it |
| `context` | `folder` | absolute path of the drop folder Context reads |
| `webhook` | `url` | absolute URL; `https`, or `http` only for `localhost`, `127.0.0.1` or `[::1]`; no user info |
| `webhook` | `secretFile` | absolute path of the file that holds the shared secret |
| `webhook` | `proxy` | optional; `http://host` or `http://host:port` only (no user info, path, query or fragment), and only with an `https` `url`; missing or `null`: no proxy (see Webhook, "Proxy") |

Unknown keys are ignored. A refused file throws `OutputConfigException` with one of the fixed texts in
`OutputConfig` (invalid JSON, no `channels` list, a channel that is not an object, a setting that is not a string,
an unknown type, a blank or duplicate name, a non-absolute repository, a bad folder, a non-absolute Context folder,
a webhook URL that is not absolute, not https (or loopback http) or holds user info, a non-absolute secret file,
a webhook proxy that is not a plain http `host[:port]` URL, holds user info or is set for an http webhook URL).
`OutputChannels.Create(config, time)` builds the channels. It takes no `HttpClient`: webhook channels post through
their own client (see Webhook), so the app wiring cannot hand them one that follows redirects (such a client would
re-post the signed body to a 307 or 308 target).

## Decision JSON (`DecisionJson`)

`DecisionJson.Write(record)` gives UTF-8 bytes (no BOM, no indentation) of version 1:

```json
{
  "version": 1,
  "id": "request-1",
  "asker": "<participant id>",
  "question": "Which database?",
  "context": "<the request's context text>",
  "options": [{ "id": "a", "title": "Option A", "pros": ["fast"], "cons": ["costly"] }],
  "recommendation": "a",
  "deciders": ["<participant id>"],
  "consulted": [],
  "rule": "single-owner",
  "verdicts": [{ "decider": "<participant id>", "option": "b", "at": "2026-12-15T09:00:00Z", "reason": "cheaper" }],
  "decidedOption": "b",
  "decidedAt": "2026-12-15T09:00:00Z",
  "contextSource": { "note": "Projects/Queue.md", "question": "q-12" },
  "round": 1,
  "supersedes": { "id": "request-0", "round": 1 }
}
```

- `context` is the request's context **text**; `contextSource` is where the question came from in Context (the note
  and the key of its `?d` question), or `null` when it did not come from Context. The two are unrelated.
- `round` is the decision's round (1 until reopened); `supersedes` is the decision it replaces or `null`. A document
  without them reads as round 1, `null`; a round below 1 or a bad ref is refused ("does not describe a valid
  decision").
- `id` and `supersedes.id` follow the output id rule (`AdrDocument.IsUsableRequestId`): 1 to 100 of `A-Z`, `a-z`,
  `0-9`, `.`, `_`, `:` or `-`. `Read` refuses a document whose `id` or `supersedes.id` breaks it (for example `a/b`,
  `a b`, a blank id or 101 characters) with "does not describe a valid decision"; a non-string `id` is a field of the
  wrong kind. Option ids and participant ids are not checked against this rule.
- `rule` is `single-owner`, `all-agree`, `majority` or `consult-then-owner`.
- `recommendation`, a verdict's `reason` and `contextSource` may be `null`; every field is always present.
- Times are UTC, ISO 8601, ending in `Z`, with up to seven fraction digits (none when zero).
- Peer text is stored as given, JSON-escaped (the framework's default encoder also escapes `<`, `>`, `&`, `'`, `"`,
  `+` and non-ASCII characters as `\uXXXX`); receivers clean it where they show it.

`DecisionJson.Read(bytes)` gives the record back (unknown fields are ignored) or throws `DecisionJsonException` with a
fixed text: "The decision JSON is not valid JSON.", "The decision JSON has an unsupported version.", "The decision
JSON has a missing field or a field of the wrong kind." (also a bad rule name or a time without `Z`), "The decision
JSON does not describe a valid decision." (for example a decided option that is not one of the options, an `id` or
`supersedes.id` that breaks the id rule, or a bad `contextSource`) or "The decision JSON is larger than 1 MB.".

## Context decision (`context` channel)

`ContextSource(note, questionKey)` (namespace `Verdict.Core`) names the Context note (1 to 255 characters, no control
characters) and the key of its open `?d` question (`[A-Za-z0-9._:-]{1,100}`); other values throw `ArgumentException`.
`DecisionRequest.SetContextSource(source?)` sets it while `Draft` (intake from Context, #10); `DecisionRecord.From`
copies it.

`ContextDropChannel` writes `<folder>/<PublicationId>.json` (the decision JSON; `<id>@<N>.json` from round 2) and
never touches Context's notes:

1. A `PublicationId` outside `[A-Za-z0-9._:-]{1,100}` plus an optional `@<round>` (and, on Windows, one with `:`,
   which names a file stream there):
   `Failed` "The request id cannot be used as a file name.", nothing written.
2. A file or link (even a dangling one) already at that name: `Published`, nothing written. So a second publish never
   writes again, and a link at the name is never written through.
3. Otherwise the folder is created when missing, the JSON is written to a new temp file in it
   (`<request-id>.<random>.tmp`, created, never reused) and moved to the name without overwriting. A folder that
   cannot be created or written: `RetryLater` "The Context folder could not be written."; the temp file is removed.
   On macOS and Linux a folder the channel creates is 0700 and each decision file 0600 (only the user can read the
   decisions); an existing folder keeps its mode.

Context imports the files (its own backlog item): it records each as a numbered `!d` decision and, when
`contextSource` is set, replaces that `?d` question. `ContextDecisionText.Render(record)` gives the paragraph to
insert, one paragraph with LF line ends and no blank line:

```text
!d <question>: <chosen title>
Chosen: "<chosen title>" (rule: <single owner | all agree | majority | consult, then owner>).
- <decider>: "<option title>", because <reason>     (one per verdict; ", because …" only with a reason)
Verdict request <id>, decided <yyyy-MM-dd>.     (round N ≥ 2: "Verdict request <id> (round N), decided ...")
Supersedes verdict request <id> (round M).       (only when the record supersedes a decision)
```

Every peer field goes through `AdrDocument.SingleLine` and is trimmed, so peer text never starts a line and the only
line that starts with `!d` is the first. Peer text is not escaped: `#tags`, `[[links]]` or `#!d` references in it
become Context tags, links or references when Context imports it.

## Webhook (`webhook` channel)

`WebhookChannel(config, time)` POSTs the decision JSON to the URL with `Content-Type: application/json` and:

| Header | Value |
|--------|-------|
| `X-Verdict-Delivery` | the `PublicationId` (`<id>` or `<id>@<N>`; receivers deduplicate by it: a resend after a lost answer delivers twice) |
| `X-Verdict-Timestamp` | unix seconds from the `TimeProvider` |
| `X-Verdict-Signature` | `sha256=` + lowercase hex HMAC-SHA256 of `<timestamp>.<body bytes>`, keyed with the secret |

`WebhookSignature.Sign(secret, timestamp, body)` makes the signature and `Verify(secret, timestamp, body, signature)`
checks it in constant time; the secret is the UTF-8 bytes of the trimmed secret file text. The signature alone
does not expire: receivers should also refuse an `X-Verdict-Timestamp` far from their own clock (for example more
than 5 minutes) and deduplicate by `X-Verdict-Delivery`; Verdict itself has no receiver-side replay window.

Before sending, on every attempt:

1. A `PublicationId` outside `[A-Za-z0-9._:-]{1,100}` plus an optional `@<round>`: `Failed` "The request id cannot
   be used as a webhook delivery id.".
2. The secret file is opened once (on macOS and Linux with `O_NONBLOCK`, so a FIFO or device cannot hold the open);
   its kind, mode and size are checked on that handle, never by path first. A symbolic link at the path is followed
   (the path is the user's own config); the checks apply to the file it leads to. Missing, unreadable or not a
   regular file (a folder, FIFO or device) or invalid UTF-8: `RetryLater` "The webhook secret file cannot be
   read.". On macOS and Linux, read or write access for group or others: `RetryLater` "The webhook secret file
   can be read by other users.". Over 4 KB, or trimmed text under 32 characters: `RetryLater` "The webhook secret is
   too short or too long.". Nothing is sent in these cases. Create it with, for example,
   `openssl rand -hex 32 > webhook.secret` and `chmod 600 webhook.secret`. The secret's bytes are cleared from
   memory after signing.

The client: every webhook channel without a proxy posts through one process-wide `HttpClient`, and the channels
that name the same proxy share one more per proxy URL; each is created once and never disposed, on
`WebhookChannel.CreateHandler(proxy)` (internal): a `SocketsHttpHandler` that follows no redirects, keeps no cookies,
sends no default credentials, does not pre-authenticate and renews pooled connections every 5 minutes (so the
long-lived client picks up DNS changes). Sharing it leaks nothing between URLs. No public constructor, method or
property of `WebhookChannel` or `OutputChannels` takes or returns an `HttpClient`, a handler or an `IWebProxy`; the
constructor that takes a client is internal, for tests only. A redirect is therefore never followed: the 3xx itself
is the answer (`Failed`). The "answer from another URL" row below stays as a second guard.

### Proxy

System and environment proxies are never used: the handler has `UseProxy` off unless the channel names a proxy, so
`HTTP_PROXY`, `HTTPS_PROXY`, `ALL_PROXY`, `NO_PROXY`, the operating system's proxy settings and
`HttpClient.DefaultProxy` are not read. Anything that starts Verdict could set those without the user seeing it, and
such a proxy would learn every webhook host and carry the signed POST. **If your network reaches the internet only
through a proxy, add `proxy` to each webhook channel**; a proxy that was picked up from the environment before is no
longer used, and those webhooks answer "The webhook could not be reached." until the key is set.

```json
{ "type": "webhook", "name": "chat bot", "url": "https://hooks.example.com/verdict",
  "secretFile": "/Users/me/.config/verdict/webhook.secret", "proxy": "http://proxy.corp.example:3128" }
```

Rules for `proxy` (checked by `OutputConfig.Parse` and again by the `WebhookChannelConfig` constructor, which throws
`ArgumentException` with the same text, so a config built in code cannot skip them; `WebhookChannelConfig.Proxy` is
the `Uri`, or null):

| Value | Result |
|-------|--------|
| missing or `null` | no proxy: a direct connection |
| `http://host` or `http://host:port` (a trailing `/` is fine) | used for this channel only |
| blank, not a URL, another scheme (`https://`, `socks5://`, ...), no host, a path, a query or a fragment | refused: "A webhook proxy must be an http URL with a host and an optional port only." |
| a user name or password | refused: "A webhook proxy URL must not hold a user name or password." |
| any proxy on an `http` (loopback) webhook URL | refused: "A webhook proxy can be set only for an https webhook URL." |

The handler's proxy is Verdict's own `IWebProxy`: it names exactly the configured URL for every destination, has no
bypass list (loopback destinations go through it too) and never holds credentials. `https://` and SOCKS proxies,
proxy credentials, PAC files and a global proxy setting are not supported.

What a configured proxy can see: because a proxy is allowed only for an `https` webhook, all it gets is one
`CONNECT host:443` (or the URL's port) and then the TLS stream. It learns the webhook's host and port, when a
decision is sent and roughly how large it is; it never sees the path, the `X-Verdict-*` headers, the body or the
signature, and it cannot change them. TLS validation of the webhook host is unchanged (the handler sets no
certificate callback), which is what stops a proxy from reading or steering the traffic. The proxy's own answers are
never acted on: a redirect from the proxy is not followed, and a 407 (`Proxy-Authenticate`) is never answered, so no
`Proxy-Authorization` header is ever sent. The proxy URL is never logged and never part of a result or exception.

The per-proxy clients are kept for the life of the process, one per distinct proxy URL (its `AbsoluteUri` text)
that channels were built for, and at most 16 of them (`WebhookChannel.MaxProxyClients`). The URLs come only from the
user's own config, and building the channels again for the same config reuses the same clients; only a config changed
to name a new proxy URL and loaded again in the same process adds one. A channel that names a new proxy URL while 16
are in use is refused when the config loads: the `WebhookChannel` constructor (and so `OutputChannels.Create`) throws
`ArgumentException` "At most 16 different webhook proxies can be used." (`WebhookChannel.ProxyLimit`, a fixed text
without the proxy URL) and adds no client. Existing clients are never dropped or disposed, because a channel may still
hold one: a proxy URL already in the set keeps its client after the limit is reached, and the client of a proxy no
channel names any more stays until the process ends. A channel without a proxy uses the direct client and never
counts towards the limit; restart Verdict to use more than 16 different proxies over time.

Results (each text is fixed and names the status class only; the URL, the proxy, the response body and the secret
never appear in a result or exception; the response body is never read):

| Answer | Result |
|--------|--------|
| 2xx | `Published` |
| 408 or 429 | `RetryLater` "The webhook asked to try again later (408 or 429)." |
| 5xx | `RetryLater` "The webhook answered with a server error (5xx)." |
| 3xx, or an answer from another URL (a client that followed a redirect) | `Failed` "The webhook answered with a redirect (3xx), which is not followed." |
| other 4xx | `Failed` "The webhook refused the decision (4xx)." |
| anything else | `Failed` "The webhook answered with an unexpected status." |
| the proxy answers the `CONNECT` with anything but 200: a redirect, 403, 407, 5xx (`HttpRequestError.ProxyTunnelError`) | `RetryLater` "The webhook proxy did not open a connection to the webhook." |
| connection error (any other `HttpRequestException`; also a proxy that cannot be reached) | `RetryLater` "The webhook could not be reached." |
| no answer within 30 s on the `TimeProvider` (also a proxy that never answers the `CONNECT`) | `RetryLater` "The webhook did not answer within 30 seconds." |

Retries are the queue's (30 s doubling, capped at 1 h); there is no replay window on Verdict's side (receivers can
refuse an old `X-Verdict-Timestamp`).

## ADR layout (`AdrDocument.Render`)

MADR-style Markdown, LF line ends:

```markdown
---
status: accepted
date: 2026-12-15            (DecidedAt, UTC day)
deciders: ["Ann (q3Xa..9fGk)", "bob"]
consulted: ["Eve (Zz00..789Y)"]   (only when someone was consulted)
verdict-request: request-1
verdict-round: 2            (only from round 2)
supersedes: 0003-x.md       (only when the superseded ADR is in the folder)
---

# <question>

Supersedes [ADR 0003](0003-x.md).     (with supersedes:, then a blank line)

## Context and Problem Statement
<context, or "No context was given.">

## Considered Options
* <title> (recommended)     (the marker only on the recommended option)

## Decision Outcome
Chosen option: "<title>"
Rule: <single owner | all agree | majority | consult, then owner>.
* <decider>: "<option title>", because <reason>

## Pros and Cons of the Options
### <title>
* Good, because <pro>
* Bad, because <con>
```

`deciders` and `consulted` are YAML flow lists of double-quoted strings, one entry per person in record order,
joined by `, `. An entry is `<name> (<short id>)` when the name lookup (`Render`'s optional `names`, a
`Func<ParticipantId, string?>`) gives a name that is non-blank after the single-line cleaning below and trimming, else
the short id alone; without a lookup every entry is the short id. The short id is the cleaned id in full when it has 9
or fewer Unicode scalar values, else its first 4 and last 4 joined by `..` (a surrogate pair is never split), so a
43-character key reads `q3Xa..9fGk`. When two or more different ids in the ADR (deciders and consulted taken
together, each id counted once, so the same id in both lists is no collision) have the same short id, each of those
colliding participants is written with its full id (cleaned the same way) in place of the short id: `<name> (<full
id>)` when named, else the full id alone; every other participant keeps its short id. In each entry every `\` is written as `\\` and every `"` as `\"`; with control
characters removed by the cleaning, the list is valid YAML and valid JSON, and a crafted name or id (`"`, `\`, `,`, `[`,
`{`, `:`, `#`, line breaks) stays one string. `AdrDocument.Person` and `AdrDocument.ShortId` build one entry (unquoted)
and the short id; `AdrDocument.Person(id, name, fullId: true)` builds an entry with the full id. `ParticipantNames.From(peerBook, ownName)` is the lookup: the own id gives `ownName` (null when blank),
a peer's id that peer's name, a removed peer's id its last known name (`PeerBook.Removed`), any other id null. `GitAdrChannel` takes the lookup as its last optional constructor
argument and `OutputChannels.Create(config, time, names)` hands it to each ADR channel; it is asked at publish time,
so a retry after a peer renames itself writes the new name. Committed ADRs are never rewritten: an older ADR keeps its
unquoted `deciders: ann, bob` line, also when it is marked superseded. The `* <decider>:` lines under Decision Outcome,
the decision JSON, the Context text and the webhook keep the raw participant id.

Peer text is cleaned where it is written: in single-line fields (question, titles, pros, cons, reasons, participant
ids and names) CR, LF, CRLF and U+2028/U+2029 become a space, and every other control character and every Unicode format
character (bidi overrides, zero-width marks, BOM) is removed, so peer text cannot start a heading, list item or
front-matter key, nor show different text than it holds. The context keeps its line breaks (all turned into LF) and
loses the same characters.

Beyond that, ADRs hold the peers' Markdown **unescaped**: HTML, links and emphasis in the question, titles, pros, cons,
reasons and context reach whatever renders the ADR (GitHub sanitises it; another renderer may not). The other
front-matter values are plain: the request id is limited to a safe set, and the date, round and superseded file name
are written by Verdict; participants are quoted and escaped as above.

## File name and number

`NNNN-<slug>.md` in the configured folder. NNNN is one more than the highest 4-digit prefix (`^[0-9]{4}-.*\.md$`) of
the files in the folder, 0001 when none. The slug is the question lowercased; every run of characters other than
`a-z0-9` becomes one `-`, trimmed of `-`, cut to 50 characters (and trimmed again), `decision` when empty. The path is
built only from the number and the slug and checked to stay under the folder, which is checked to stay under the
repository.

## Git behaviour (`GitAdrChannel`)

1. A request id outside `[A-Za-z0-9._:-]{1,100}`: `Failed` "The request id cannot be used in an ADR.", nothing
   written.
2. The repository folder must exist ("The ADR repository folder does not exist.") and be a git work tree itself
   ("The ADR repository folder is not a git work tree."; git does not look above it). With `branch` set, HEAD must be
   on it ("The ADR repository is not on the configured branch."). Each is `RetryLater`.
3. The folder, and every folder between it and the repository, must not be a symbolic link or junction ("The ADR
   folder or a folder above it in the repository is a symbolic link.", `RetryLater`): the repository's content comes
   from others, and a link could lead the ADR outside it. Then the folder is created. The check and the later
   write are separate steps, so a link made in between is not caught: acceptable for the user's own local
   repository, where only local processes can do that.
4. The request's ADR is a regular `NNNN-*.md` file (not a link, at most 1 MB) whose front matter, in its first 8 KB,
   has `verdict-request: <id>` and `verdict-round: <N>` (none: round 1; the head is read through a handle opened
   without following a link and checked to be a regular file of at most 1 MB, so an entry swapped for a link,
   FIFO or device after the listing is skipped), so round 2 is never taken as published
   because round 1's ADR exists; it keeps its number. Any other entry is skipped unread. Such a file is trusted: anyone
   who can commit to the repository can plant one and the request then counts as published. Otherwise a new file is
   written (never overwriting one, never through a link at its name).
5. When that file is already in HEAD, the result is `Published` with no commit (even if it was edited since). Otherwise
   `git add -- <file>` and `git commit --only --file=- -- <file>`: one commit with only that file (other staged and
   unstaged changes stay as they were), message `ADR NNNN: <question>` on stdin, author and committer dates from the
   `TimeProvider`. A failing git command is `RetryLater` "A git command failed."; the file stays, so the retry commits
   it with the same number. Git that cannot start: "Git could not be started."; a command over 2 minutes is stopped:
   "A git command took too long.". File errors: "The ADR file could not be written.".

6. Supersede (job 709): when the record's `Supersedes` (id and round) has an ADR in the folder (found as in step 4),
   the new ADR names it (`supersedes:` and the "Supersedes" line). Before the commit the old ADR's `status:` line
   becomes `status: superseded by <new file>` and the line `Superseded by [ADR MMMM](<new file>).` is added under
   its title (its line ends kept; nothing else changes; no change when it is already marked); it is read once
   through a handle opened without following a link at its name and checked on that handle (a regular file, at
   most 1 MB; otherwise `RetryLater` "The ADR file could not be written."), then written to a new temp file
   (`<old file>.<random>.tmp`, created, never reused) and moved over the old one. On macOS and Linux the temp file
   gets the old file's permission bits (read, write and execute, 0777) before the move, without set-user-ID,
   set-group-ID and sticky, which are dropped silently (no warning, same outcome; job 896): it is set on the temp
   file's open handle (the one the file was created and written with, after the flush), never by path, so an entry
   swapped in at the temp path cannot get the mode (job 755). When the write fails, the temp file is removed
   and the old ADR stays as it was. One commit holds both files. No such ADR: the new ADR has no link
   lines and no other file is touched. A rerun after the commit is `Published`; a rerun before it uses the old file
   its front matter names.

Special files (job 727): only regular files in the ADR folder are ever read. Every open of an entry there goes
through `RegularFile.OpenRead(path, noFollow: true)` (`O_NONBLOCK | O_NOFOLLOW` open, then `fstat` on that handle),
so a FIFO, a Unix domain socket or a character or block device never blocks a publish and is never read. The open
flags, the `fstat` call and the kernel32 imports are in Verdict.Native ([native.md](native.md)); a mode that changes
between `fstat` and .NET's read of it is checked again, at most 3 times in all, and a steady mismatch is refused as
"stat layout mismatch" (job 848). The search
(step 4) skips such an entry, even one named like an ADR; numbering still counts it by its name (a FIFO named
`0002-pipe.md` makes the next ADR `0003-…`, so a new file never collides with it); it is never committed (the commit
names only the new ADR and the superseded one). A rerun before the commit (step 5) finds its own ADR past a special
file; a superseded ADR that became a special file is not found, so the new ADR gets no link lines and the special file
stays as it is (step 6). Where an ADR must be read after the search (a file swapped for a special file in between) or
the configured folder itself is a special file, the result is `RetryLater` "The ADR file could not be written.".
Windows has no FIFOs in folders. There the ADR open (job 752) is one `CreateFileW` with
`FILE_FLAG_OPEN_REPARSE_POINT`, so a symbolic link or junction opens as itself instead of being followed (and with
`SECURITY_SQOS_PRESENT | SECURITY_ANONYMOUS`, as `File.OpenHandle` passes, so a named pipe at the path cannot
impersonate the caller), and the check runs on that handle (`GetFileInformationByHandle`, `GetFileType`): it refuses
any reparse point, folder or non-disk file on the opened handle, and no link is decided by the path, so an entry
swapped for a link around the open is never followed. Any reparse point is refused, also a cloud placeholder that
shows the attribute. Every failure is an `IOException` with a fixed text ("open failed", "stat failed", "not a regular
file"), also a file the user may not read. A device path is refused by its form before `CreateFileW` is called, with
the same "open failed" (job 892): any full path that starts with `\\.\` (also `//./`, which `Path.GetFullPath` turns
into it), and any `\\?\` path that is neither `\\?\<letter>:\…` nor `\\?\UNC\…` (such as `\\?\GLOBALROOT\…`), so
no device is opened at all; the handle check stays as the second line of defence.
The path is passed as a full path in the `\\?\` form (`\\?\UNC\` for a share), so long paths open. The webhook
secret file (`OpenRead` without `noFollow`) still opens with `File.OpenHandle` and follows a link.
Tests: `GitAdrSpecialFileTests`, `RegularFileTests`; each publish there runs within a 10 s bound,
so one that blocks fails the test by name instead of hanging the run. The relative-path test of `RegularFileTests`
runs on every OS in a Guid-named folder inside the current folder (`CurrentFolderScratch`, which removes it itself),
because the system temp path may be on another drive and `TempFolders.Delete` refuses any path outside it.

Git runs without a shell (`ProcessStartInfo.ArgumentList`) in the repository folder, with `GIT_TERMINAL_PROMPT=0`,
`GIT_LITERAL_PATHSPECS=1`, `GIT_CEILING_DIRECTORIES=<parent>` and without inherited `GIT_DIR`, `GIT_WORK_TREE`,
`GIT_INDEX_FILE` and similar. Its output never reaches an error text. The repository's own hooks and config (for
example commit signing) apply: it is the user's repository. No push, remotes or credentials.

Tests give the channel `GIT_CONFIG_GLOBAL=<temp>/gitconfig` and `GIT_CONFIG_NOSYSTEM=1`, so the machine's git config
is not read; the git tests run on macOS and Linux (`UnixFact`).
