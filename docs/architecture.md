# Verdict architecture

Decided with the user on 2026-12-14. Change a point here only through a backlog story that says why.

## Parts

- **Verdict.Core** (.NET library): the request/verdict model, the wire protocol, signing and sealing, the relay
  client, the decision rules and the output-channel interface. It has no UI and no host-specific code, because
  **Context references it** (a decider who runs only Context sees and answers requests through it).
- **Verdict desktop app** (Photino.Blazor, like Context): create requests, inbox, answer, follow progress, settings,
  peers. Desktop from the start; a CLI only where a story asks for one.
- **Verdict.DecisionUi** (Razor library): the screen for deciding on a question, used by the desktop app and published
  as a NuGet package for Context, so both show the same screen: [decision-ui.md](decision-ui.md).
- **Verdict.Requests** (.NET library): receiving and answering requests on a data folder, without a user interface: the
  inbound rules and limits, all actions, the outbox and the polling. The desktop app uses it, and it is published as a
  NuGet package for Context, so the security rules exist once: [requests.md](requests.md).
- **Verdict service** (background part of the app on the user's machine): polls the relay, sends reminders, runs
  output channels.
- **Relay** (`Verdict.Relay`, small, **self-hosted**): a mailbox that stores sealed messages per recipient key until
  fetched. The owner runs it on their own always-on machine, by default behind Tailscale (spikes #3/#13, job 679);
  no third-party cloud holds the messages. Protocol, settings and setups: [relay.md](relay.md).

## Flow

1. A question starts in Context (pushed to the local Verdict instance by a Context action) or in Verdict.
2. The asker sets options (with pros and cons), a recommendation, deciders and consulted people, the decision rule
   and an optional deadline.
3. Verdict signs and seals one message per recipient and posts it to the relay.
4. Each recipient's Verdict or Context instance fetches, verifies and shows it. Consulted people and deciders can
   comment (consult round); deciders give a verdict.
5. When the rule is met (or the deadline passes, per the request's setting), the asker's instance closes the
   decision, tells all participants, and runs the output channels.

## Trust and privacy

- Each instance has its own Ed25519 signing key (plus an X25519 key for sealing). Peers are added by exchanging
  public keys; a message from an unknown or mismatched key is refused.
- Every request, comment and verdict is signed; a verdict counts only if it is signed by a named decider's key.
- The relay sees only sealed blobs addressed by recipient key: **end-to-end encrypted**; the relay can't read
  questions, options, comments or verdicts.
- One exception to "only sealed blobs": an **invite code** ([identity.md](identity.md)). The inviter parks its
  peer card (display name and public keys, not sealed) on the relay for at most 60 minutes, and the invitee takes
  it once with a short code. The relay can read that card while it holds it, but cannot replace it: the code
  carries a check over the whole card that the relay never sees. Accepting an invite marks the inviter Verified,
  which rests on the channel the code travelled over. The invitee's app then sends its own card back sealed, with
  a proof made from the code, and the inviter's app adds the invitee Verified: whoever holds the code within its
  60 minutes can become a Verified peer of the inviter, once per code.
- Text from peers is untrusted: clean it before showing it (`SafeText` in Verdict.Core) and never execute it.

## Decision rules (set per request by the asker)

Single owner; all must agree; majority; consult-then-owner (consulted people comment, one accountable person
decides). Optional deadline with reminders and a stated outcome when it passes (escalate, or close as undecided).

## Lifecycle

draft → open (consult round) → decided | undecided (expired) | withdrawn. A decided item can be **reopened**, and a
later decision can **supersede** an earlier one; both are recorded in the ADR (status and links).

## Outputs

A channel interface in Core; channels are configured in a JSON file. Details: [outputs.md](outputs.md).

- **ADR**: MADR-style Markdown (`docs/adr/NNNN-title.md`) committed to a git repository named per project/config.
- **Context**: Verdict drops the decision JSON into a folder Context reads; Context records it as a numbered `!d`
  decision (and replaces the open `?d` question it came from), using Core's `DecisionJson` and
  `ContextDecisionText`. Verdict never edits Context's notes.
- **Webhook**: an HMAC-SHA256-signed HTTP POST of the decision JSON to a configured URL, for anything else.

## Context integration (Context's own backlog)

- An open-question marker in Context next to `!d` (for example `?d`), indexed like decisions.
- A "send to Verdict" action that pushes a question to the local Verdict instance.
- Context references Verdict.Core and gains an inbox and answer view on Verdict.Requests, so a Context-only user can
  decide.
- Recording the outcome back as `!d`.
- Showing how a sent question stands, read from Verdict's status files ([context-status.md](context-status.md)).

## Relay runs

Hand runs of the relay outside the tests. Add one line per run: date, machine, what was done, result.

- 2026-12-15, the build Mac (macOS, Apple silicon), job 680: `dotnet publish` with `deploy/relay/SingleFile.pubxml`
  for `osx-arm64` gave one executable (`verdict-relay`, 52 MB, plus `appsettings.json`). Started it on a fresh data
  folder: `/health` answered `ok`; a POST of a 15-byte blob returned 201 with an id; a signed GET (Ed25519 key and
  signature made with OpenSSL) returned the blob byte for byte. Stopped it (exit 0), started it again on the same
  data folder: the signed GET returned the same message. `--health-check` against the stopped relay exited 1.
- Open (`[h]` follow-up): a run on the owner's always-on hardware behind `tailscale serve`, through sleep and
  reboot, with the result added here.
