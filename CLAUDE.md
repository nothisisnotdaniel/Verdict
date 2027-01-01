# Verdict — conventions

Every factory agent reads this file before working on Verdict. Keep it short and accurate.

Keep this file to the rules every agent needs: feature detail goes into `docs/<topic>.md`, not this file, and each
docs file is listed under `## Docs` below. Agents read only the docs their job touches.

- **What it is:** a decision pipeline. It takes questions that need deciding (pushed from Context or created in
  Verdict), delivers them to deciders on their own Verdict or Context instances through an end-to-end encrypted relay,
  collects their verdicts, and publishes each decision as an ADR and to other output channels. Architecture and
  the decisions behind it: [docs/architecture.md](docs/architecture.md); read it before any job.
- **Stack:** .NET 10 (`net10.0`, SDK 10.0.1xx), C#, xUnit 2.9.3 (xunit.runner.visualstudio 3.1.4,
  Microsoft.NET.Test.Sdk 17.14.1, the versions Context uses); desktop on `Photino.Blazor` 4.0.13 like Context,
  page tests on bUnit 2.13.3 (docs/desktop.md). `Directory.Build.props` sets for every project: `net10.0`,
  nullable, implicit usings, `EnforceCodeStyleInBuild`, `TreatWarningsAsErrors`, and a committed
  `packages.lock.json` (`RestoreLockedMode` when `CI=true`, so CI fails on a stale lock file; a local restore
  updates it; only `tests/PackageHost` and `tests/RequestHost` have none). `nuget.config` allows nuget.org
  only. Every assembly is public-signed with `Verdict.snk` (a public key only), so every `InternalsVisibleTo` needs
  `Key="$(VerdictPublicKey)"`; no `NoWarn` of `CS8002` in `Verdict.Core`, `Verdict.Identity`, `Verdict.Outputs`,
  `Verdict.Native`, `Verdict.DecisionUi` or `Verdict.Requests` (docs/identity.md, "Strong name").
- **Test command:** `dotnet test -m:1 --blame-hang --blame-hang-timeout 120s` from the repo root (runs `Verdict.slnx`, one test project at a time: all at once they time out on this machine). Agents run it in the foreground, one run at a time; the TestResults/ folder is not committed. Exception for local runs: see the test-run lesson under Lessons (keep this note free of backticks: the first backticked text on this line is the command).
- **Layout:**
  - `src/Verdict.Core/`: the model, the relay client (`Relay/`: `RelayClient`, `RelayOutbox`, `RelayPoller`),
    signing and sealing (`Identity/`: `Envelope`, `PeerCard`, `PeerBook`, `SignedVerdicts`), the message
    payloads (`Messages/`, see docs/messages.md) and, later, the output interface. Context references it, so it
    has **no** PackageReference, FrameworkReference or ProjectReference and references only framework assemblies
    (checked by `CoreDependencyTests`). No UI, no host code, no file access; network access only through an injected
    `HttpClient` (`System.Net.Http`).
  - `src/Verdict.Identity/`: the instance's files on disk (`KeyStore`, `PeerStore`, `InstanceKeys`, and the
    desktop's `SettingsStore`, `RequestStore`, `FileOutboxStore`) and
    `BouncyCurve25519`, Core's `ICurve25519` on BouncyCastle (the one crypto package outside the relay). See
    docs/identity.md.
  - `src/Verdict.Outputs/`: the output channels that touch files, processes and the network (the ADR-in-git,
    Context drop-folder and webhook channels, the config file, the JSON queue store); references Core and Native
    only, no packages. The interface and queue are in
    `src/Verdict.Core/Outputs/`. See docs/outputs.md.
  - `src/Verdict.Native/`: the one copy of the native file calls (open flags, `struct stat` layouts, `fstat` and
    its fallbacks, `flock`, `geteuid`, the libc resolver, the kernel32 imports) that Identity and Outputs
    reference; internal types, no references, the only `AllowUnsafeBlocks`. See docs/native.md.
  - `src/Verdict.Relay/`: the self-hosted mailbox relay (ASP.NET minimal API, SQLite, BouncyCastle Ed25519 in
    `Ed25519Verifier` only). `public partial class Program` for `WebApplicationFactory`. See docs/relay.md.
  - `src/Verdict.DecisionUi/`: the decision screen as a Razor library, which the desktop app uses and which is
    published as a NuGet package for Context: `DecisionScreen`, `DecideBox` and `decision.css` (the `app.css` rules
    other hosts need; change both together). One package and `Verdict.Core` (`SafeText`), no other reference, no text
    of its own. See docs/decision-ui.md.
  - `src/Verdict.Requests/`: receiving and answering requests without a UI: `RequestService` (state, actions, inbound
    rules and limits, polling, the only writer of `settings.json`). References Core and Identity only; the desktop app
    uses it, and it is published with Core, Native and Identity as NuGet packages. See docs/requests.md.
  - `src/Verdict.Desktop/`: the Photino.Blazor desktop app: `VerdictApp` (themes, language, updates on top of
    `RequestService`), the pages, and the self-update (`StartupUpdate`, `VelopackUpdateSource`, the
    only code besides `Program.cs` that names Velopack). See docs/desktop.md and docs/update.md.
  - `deploy/relay/`: Dockerfile, compose.yaml, systemd unit, launchd plist, Windows service script and the
    single-file publish profile (`SingleFile.pubxml`); `kit/` is the hosting kit every release carries (relay behind
    Tailscale in Docker, with its updater; docs/relay.md, "Hosting kit").
  - `tests/Verdict.Core.Tests/`: xUnit tests for Core (and the relay client, against the real relay in
    `WebApplicationFactory`); `Requests` builds requests and snapshots their state for "unchanged" checks.
  - `tests/Verdict.Desktop.Tests/`: bUnit and xUnit tests for the desktop app; `Network` runs a real relay and
    instances on temp folders (fakes linked from `Verdict.Core.Tests`).
  - `tests/Verdict.DecisionUi.Tests/`: bUnit and xUnit tests for the decision screen and its package;
    `tests/PackageHost/` and `tests/RequestHost/` (not in `Verdict.slnx`) are the hosts that restore the packages.
  - `tests/OldBuilds/run.sh` (not in `Verdict.slnx` or CI): runs old builds on a contacts file of
    format 3 (docs/identity.md, "Older builds").
  - `tests/Verdict.Relay.Tests/`: xUnit tests for the relay; `RelayHost` starts it on a temp folder with the fake
    clock and a client-IP test middleware.
  - Test clock: `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing` in every test project (fires
    timers and `Task.Delay(.., timeProvider)` on `Advance`). Waits for background work poll an observable state
    with a named, bounded limit (`Wait.Until`, `Waits.Until`, 10 s), never a delay.
- **Style:**
  - File-scoped namespaces, `internal sealed` unless a type must be public (Core's model types are public because
    Context references them).
  - No primary constructors anywhere (classes, structs or positional records). Write a conventional constructor that
    assigns to fields or properties.
  - Private fields are camelCase **without** a leading underscore (`time`, not `_time`). `this.` only where a field
    and a constructor parameter share a name.
  - No `var`: always write the explicit type. Braces on every `if`/`else`/`for`/`foreach`/`while` body, even single
    lines. Lines at most 120 characters.
  - `.editorconfig` holds these rules (a copy of Context's). The build enforces it (`EnforceCodeStyleInBuild`,
    `TreatWarningsAsErrors`), so a style break fails the build; builds stay at 0 warnings.
  - Time comes from an injected `System.TimeProvider`, never `DateTime.Now`/`UtcNow`; ids are passed in. Tests use
    `FakeTimeProvider` at a fixed instant, never the real clock.
  - Text from peers (questions, options, comments, reasons) is untrusted: Core stores it as given and never
    interprets it; it is cleaned where it is shown (`SafeText` in Core). Exception messages are fixed
    texts and never contain peer text.
  - No new NuGet packages without a reason in the spec; none ever in `Verdict.Core`.
- **Git:** `develop` is the working branch: factory work branches off it as `factory/<job-id>` and is merged back with `--no-ff`, or through a pull request into `develop` when `factory/projects.json` sets the project's `merge` to `pr`. `main` holds releases only and is pushed to only for a new release. The standard for making, merging and releasing a change is `docs/workflow.md` in the factory root. Once the user applies `job.py protect --project Verdict --apply`, GitHub takes changes to `develop` and `main` only through pull requests (squash into `develop`, merge commits into `main`; no force push or deletion); `develop` keeps one repository admin role bypass for the factory's backlog pushes, and `job.py` refuses any direct push of `develop` that changes more than `backlog.md` and `backlog/`.

## Docs

- [Architecture](docs/architecture.md): parts, protocol, relay, trust, lifecycle, outputs, Context integration.
- [Decision model](docs/model.md): `DecisionRequest` and its types, the decision rules, transitions and refused actions.
- [Relay](docs/relay.md): the mailbox relay and its client: protocol, endpoints, settings, quotas, retention, backup,
  install, setups, the hosting kit for Docker hosts and self-update.
- [Relay at work](docs/relay-work.md): `deploy/relay/work/`, the relay in Docker behind Caddy with a company
  certificate on 443: files, why Caddy shares the relay's network, the image fixes, setup (untested).
- [Identity](docs/identity.md): instance keys on disk, peer cards and the peer book, the sealed and signed envelope,
  refusals, signed verdicts.
- [Desktop app](docs/desktop.md): the Photino.Blazor app: data folder and its files, `VerdictApp`, inbound rules,
  pages, look (colour tokens, themes, CSP styling rules), language (English/German, resx), peer text, tests.
- [Decision screen](docs/decision-ui.md): the shared `Verdict.DecisionUi` library: parameters, slots, tokens and
  stylesheet, the package feed and a consumer's token setup.
- [Requests](docs/requests.md): the shared `Verdict.Requests` library: hosting, options, switches, settings, the
  packages and what they do not promise.
- [Intake](docs/intake.md): questions pushed from Context: the `intake/` drop folder, the file format, how Context
  writes a file, the scan and its refusals, drafts.
- [Context status](docs/context-status.md): the status file per question from Context: format, states, how Context
  reads it, when Verdict writes it, folder and file rules.
- [Messages](docs/messages.md): the request, comment and update payloads, strict readers, decision records.
- [Native file calls](docs/native.md): `src/Verdict.Native/`, shared by Identity and Outputs: the open flags,
  `struct stat` layouts, `fstat` fallbacks, the libc resolver, the kernel32 imports and the layout guard's retry.
- [Outputs](docs/outputs.md): output channels: the queue and retries, the config file, the ADR layout, numbering and
  git behaviour, the decision JSON, the Context drop folder and `!d` text, the signed webhook.
- [CI](docs/ci.md): the GitHub Actions workflow `ci.yml`: triggers, steps, limits and pinned actions.
- [Release](docs/release.md): the `Release` workflow: develop prereleases and releases with desktop and relay builds,
  version, re-run and prune rules, pinned actions, attestations, unsigned macOS builds.
- [Design mockup](docs/design/mockup.html): the approved look of the desktop app (all pages, light and dark); open it
  in a browser. Controls tagged DEMO exist only in the mockup.
- [Themes](docs/themes.md): the desktop app's themes: choices, theme files shared with Context, limits, key-to-token
  mapping, derived colours, contrast pairs and palette changes, the Appearance section.
- [Self-update](docs/update.md): the desktop app's updates from the GitHub releases (Velopack): the loop, the
  update settings, channels, `update.log`, the trust model.
- `docs/decisions/README.md`: the index of the decision records (`docs/decisions/NNN-<slug>.md`) that `/factory grill` writes; read the records whose item or topic your job touches.
- `docs/glossary.md`: the terms of the project and what each one means.
- `docs/security-checklist.md`: the security points every spec and build of this project is checked against.

## Lessons
- German texts use formal Sie, like the strings next to them in Strings.de.resx and Fixed.de.resx.
- In bUnit page tests, find and act through `StaleClick` (`Click`, `Change`, `Act` in `tests/Verdict.Desktop.Tests/StaleClick.cs`); don't write another retry.
- Full local test runs crash test hosts on this machine. Instead of the full run in **Test command**, run each test project that covers the code you changed, dependents included (a change in `src/Verdict.Core` needs the Core, Desktop and Relay tests), one at a time, with the same --blame-hang options; GitHub CI runs the full suite.
- After an edit, rewrap the changed paragraph or comment to the file's usual width, at most 120 characters a line, before you commit.
- A readme packed into a NuGet package uses full repository URLs, never relative links, and holds no job numbers or test notes.
