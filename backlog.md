# Verdict backlog

`/factory next --project Verdict` runs the first open item, checks it off and records the job id.
Each item is a user story in its own file under `backlog/`, numbered `NNN-slug.md`; the line links it as `#N`.
The order of the lines is the priority. Add items with `python3 factory/tools/job.py add --project Verdict '<json>'`
(or by hand: write the story file first, then the line), and keep a number once it is given.
Each story has one `Category: <name>` line after its story sentence, one of: feature, bug, security, ux, ui, tidy-up, test, ci, docs.
`- [?]` items are follow-ups the factory proposed: change `[?]` to `[ ]` to approve one, or delete the line and its file.
`- [h]` items are tasks for you. `(after: #3)` waits until item 3 is done; `(after: Times#5)` names another project's item.
- [ ] [#1](backlog/001-solution-skeleton-and-decision-model.md) Solution skeleton and decision model
- [ ] [#2](backlog/002-instance-identity-peers-signing-and-sealing.md) Instance identity, peers, signing and sealing (after: #1)
- [ ] [#3](backlog/003-spike-relay-hosting.md) Spike: relay hosting
- [ ] [#4](backlog/004-relay-mailbox-and-client.md) Relay mailbox and client (after: #3)
- [ ] [#5](backlog/005-desktop-app-ask-inbox-and-answer.md) Desktop app: ask, inbox and answer (after: #4)
- [ ] [#6](backlog/006-deadlines-and-reminders.md) Deadlines and reminders (after: #5)
- [ ] [#7](backlog/007-output-channels-interface-and-adr-in.md) Output channels: interface and ADR in git (after: #1)
- [ ] [#8](backlog/008-output-channels-context-decision-and-webhook.md) Output channels: Context decision and webhook (after: #7)
- [ ] [#9](backlog/009-supersede-and-reopen.md) Supersede and reopen (after: #7)
- [ ] [#10](backlog/010-intake-of-questions-pushed-from-context.md) Intake of questions pushed from Context (after: #5)
