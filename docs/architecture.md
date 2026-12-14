# Verdict architecture

Decided with the user on 2026-12-14. Change a point here only through a backlog story that says why.

## Parts

- **Verdict.Core** (.NET library): the request/verdict model, the wire protocol, signing and sealing, the relay
  client, the decision rules and the output-channel interface. It has no UI and no host-specific code, because
  **Context references it** (a decider who runs only Context sees and answers requests through it).
- **Verdict desktop app** (Photino.Blazor, like Context): create requests, inbox, answer, follow progress, settings,
  peers. Desktop from the start; a CLI only where a story asks for one.
- **Verdict service** (background part of the app on the user's machine): polls the relay, sends reminders, runs
  output channels.
- **Relay** (hosted, small): a mailbox that stores sealed messages per recipient key until fetched. Where it runs
  (container vs serverless) is open: the hosting spike decides it.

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
- Text from peers is untrusted: clean it before showing it (as Context's `SafeText.Clean`) and never execute it.

## Decision rules (set per request by the asker)

Single owner; all must agree; majority; consult-then-owner (consulted people comment, one accountable person
decides). Optional deadline with reminders and a stated outcome when it passes (escalate, or close as undecided).

## Lifecycle

draft → open (consult round) → decided | undecided (expired) | withdrawn. A decided item can be **reopened**, and a
later decision can **supersede** an earlier one; both are recorded in the ADR (status and links).

## Outputs

A channel interface in Core; channels are configured in a JSON file.

- **ADR**: MADR-style Markdown (`docs/adr/NNNN-title.md`) committed to a git repository named per project/config.
- **Context**: the decision lands in Context as a numbered `!d` decision (and replaces the open question when it
  came from Context).
- **Webhook**: a generic signed HTTP POST of the decision JSON, for anything else.

## Context integration (Context's own backlog)

- An open-question marker in Context next to `!d` (for example `?d`), indexed like decisions.
- A "send to Verdict" action that pushes a question to the local Verdict instance.
- Context references Verdict.Core and gains an inbox and answer view, so a Context-only user can decide.
- Recording the outcome back as `!d`.
