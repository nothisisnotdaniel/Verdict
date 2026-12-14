# Verdict — conventions

Every factory agent reads this file before working on Verdict. Keep it short and accurate.

Keep this file to the rules every agent needs: feature detail goes into `docs/<topic>.md`, not this file, and each
docs file is listed under `## Docs` below. Agents read only the docs their job touches.

- **What it is:** a decision pipeline. It takes questions that need deciding (pushed from Context or created in
  Verdict), delivers them to deciders on their own Verdict or Context instances through an end-to-end encrypted relay,
  collects their verdicts, and publishes each decision as an ADR and to other output channels. Architecture and
  the decisions behind it: [docs/architecture.md](docs/architecture.md); read it before any job.
- **Stack:** .NET 10 (`net10.0`), C#, nullable and implicit usings on, xUnit; desktop on `Photino.Blazor` like Context.
  The first factory job sets up the solution and fills in exact packages, versions and the test command.
- **Test command:** none yet. Agents run it in the foreground, one run at a time, with a time limit (for .NET, add --blame-hang --blame-hang-timeout 120s); the TestResults/ folder is not committed (keep this note free of backticks: the first backticked text on this line is the command).
- **Layout:** where the source code, the tests and the entry points live.
- **Style:** naming, formatting, libraries to prefer or avoid, and anything reviewers should enforce.
- **Git:** `develop` is the working branch: factory work branches off it as `factory/<job-id>` and is merged back with `--no-ff`, or through a pull request into `develop` when `factory/projects.json` sets the project's `merge` to `pr`. `main` holds releases only and is pushed to only for a new release. The standard for making, merging and releasing a change is `docs/workflow.md` in the factory root. Once the user applies `job.py protect --project Verdict --apply`, GitHub takes changes to `develop` and `main` only through pull requests (squash into `develop`, merge commits into `main`; no force push or deletion); `develop` keeps one repository admin role bypass for the factory's backlog pushes, and `job.py` refuses any direct push of `develop` that changes more than `backlog.md` and `backlog/`.

## Docs

- [Architecture](docs/architecture.md): parts, protocol, relay, trust, lifecycle, outputs, Context integration.
