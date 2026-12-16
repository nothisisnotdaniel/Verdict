# Output channels

Every decided request is published on each configured output channel. Code: `src/Verdict.Core/Outputs/` (the
interface, the queue, the ADR text and the config parser; no file or process access) and `src/Verdict.Outputs/` (the
ADR-in-git channel, the config file and the JSON queue store). The desktop service wires them up with #5; the Context
and webhook channels follow with #8.

## Pipeline

- `DecisionRecord.From(request)` takes an immutable snapshot of a `Decided` request (lists are copies). Any other
  status throws `DecisionException` "Only a decided request can be published.".
- `IOutputChannel`: `Name` and `PublishAsync(record, cancel)` returning a `PublishResult`: `Published`,
  `RetryLater(error)` or `Failed(error)`. Errors are fixed texts, never peer text or paths.
- `OutputQueue(channels, store, time)`: `Enqueue(record)` adds one `OutputItem` per channel (a channel that already
  has an item for this request keeps it). `RunDueAsync` runs every due item, one run at a time (a second concurrent
  call waits and then finds nothing due).
  - `Published`: the item is done.
  - `RetryLater`: `Attempts` goes up, `LastError` is set and the next attempt waits `RelayOutbox.RetryDelay`
    (30 s, doubling, capped at 1 h).
  - `Failed`: never retried.
  - A channel that throws counts as `RetryLater` "The channel threw an error."; an item whose channel is no longer
    configured as `RetryLater` "No channel with this name is configured.".
  - `Failures` lists the items whose last attempt failed (pending a retry or failed for good), with attempts and last
    error, until they are published.
- Stores: `InMemoryOutputStore` (tests) and `JsonOutputStore(path)`: one JSON file with every item and its record,
  rewritten on each change through a new temp file (`<path>.<random>.tmp`, created, never reused) renamed over it, so a restart keeps pending items. An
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
    }
  ]
}
```

| Key | Rule |
|-----|------|
| `type` | `adr-git` (the only type so far) |
| `name` | non-blank, unique (case-insensitive) |
| `repository` | absolute path of a git work tree |
| `folder` | relative, no `..` segment; default `docs/adr` |
| `branch` | optional; when set, commits happen only while HEAD is on it |

Unknown keys are ignored. A refused file throws `OutputConfigException` with one of the fixed texts in
`OutputConfig` (invalid JSON, no `channels` list, a channel that is not an object, a setting that is not a string,
an unknown type, a blank or duplicate name, a non-absolute repository, a bad folder).
`OutputChannels.Create(config, time)` builds the channels.

## ADR layout (`AdrDocument.Render`)

MADR-style Markdown, LF line ends:

```markdown
---
status: accepted
date: 2026-12-15            (DecidedAt, UTC day)
deciders: ann, bob
consulted: eve              (only when someone was consulted)
verdict-request: request-1
---

# <question>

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

Peer text is cleaned where it is written: in single-line fields (question, titles, pros, cons, reasons, participant
ids) CR, LF, CRLF and U+2028/U+2029 become a space, and every other control character and every Unicode format
character (bidi overrides, zero-width marks, BOM) is removed, so peer text cannot start a heading, list item or
front-matter key, nor show different text than it holds. The context keeps its line breaks (all turned into LF) and
loses the same characters.

Beyond that, ADRs hold the peers' Markdown **unescaped**: HTML, links and emphasis in the question, titles, pros, cons,
reasons and context reach whatever renders the ADR (GitHub sanitises it; another renderer may not). Front-matter
values are written unquoted; the request id is limited to a safe set, participant ids are not.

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
   has `verdict-request: <id>`; it keeps its number. Any other entry is skipped unread. Such a file is trusted: anyone
   who can commit to the repository can plant one and the request then counts as published. Otherwise a new file is
   written (never overwriting one, never through a link at its name).
5. When that file is already in HEAD, the result is `Published` with no commit (even if it was edited since). Otherwise
   `git add -- <file>` and `git commit --only --file=- -- <file>`: one commit with only that file (other staged and
   unstaged changes stay as they were), message `ADR NNNN: <question>` on stdin, author and committer dates from the
   `TimeProvider`. A failing git command is `RetryLater` "A git command failed."; the file stays, so the retry commits
   it with the same number. Git that cannot start: "Git could not be started."; a command over 2 minutes is stopped:
   "A git command took too long.". File errors: "The ADR file could not be written.".

Git runs without a shell (`ProcessStartInfo.ArgumentList`) in the repository folder, with `GIT_TERMINAL_PROMPT=0`,
`GIT_LITERAL_PATHSPECS=1`, `GIT_CEILING_DIRECTORIES=<parent>` and without inherited `GIT_DIR`, `GIT_WORK_TREE`,
`GIT_INDEX_FILE` and similar. Its output never reaches an error text. The repository's own hooks and config (for
example commit signing) apply: it is the user's repository. No push, remotes or credentials.

Tests give the channel `GIT_CONFIG_GLOBAL=<temp>/gitconfig` and `GIT_CONFIG_NOSYSTEM=1`, so the machine's git config
is not read; the git tests run on macOS and Linux (`UnixFact`).
