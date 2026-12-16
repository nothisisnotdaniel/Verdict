# CI

`.github/workflows/ci.yml` (workflow `CI`) builds Verdict with 0 warnings and runs every test on GitHub Actions, so a
broken change shows a red check on its pull request before it merges. `job.py ci` in the factory waits for this run
by commit.

## Triggers

- `push` to `develop` and `main`.
- `pull_request`, with no branch or path filter: every pushed commit gets a run, because `job.py ci` looks runs up by
  commit. Never add `paths`, `pull_request_target`, `workflow_run` or `schedule`.

## What it runs

One job, `build`, on `ubuntu-latest` (no macOS leg: the desktop tests render the pages with bUnit and need no window, so
they run on Linux; the release builds the macOS app), with `timeout-minutes: 10` (under `job.py ci`'s 980-second wait) and
`DOTNET_NOLOGO`/`DOTNET_CLI_TELEMETRY_OPTOUT` set. Steps, in order:

1. `Check out`: `actions/checkout` with `persist-credentials: false`.
2. `Set up .NET`: `actions/setup-dotnet` with `dotnet-version: "10.0.x"`.
3. `Restore`: `dotnet restore --locked-mode --force`. Locked mode fails the run on a stale `packages.lock.json`;
   `--force` keeps a cached `obj/` from skipping that check.
4. `Build`: `dotnet build --no-restore -warnaserror`.
5. `Test`: `dotnet test --no-build --blame-hang --blame-hang-timeout 120s`.

## Limits and security

- Top-level `permissions: contents: read`; nothing grants more. The run uses no secrets and no `GH_TOKEN`.
- Runs on `pull_request`, never `pull_request_target`, so a fork pull request gets a read-only token and no secrets.
- No `run:` line contains an expression (`${{`), so no event text reaches the shell.
- Not in CI yet: a concurrency group, a NuGet cache, `dotnet format`, macOS or Windows legs. Develop prereleases,
  releases and the skip for pushes that change only the backlog or lessons live in `release.yml`
  ([release.md](release.md)), which also runs the tests on macOS, Windows and Linux before it builds.
- Making the `build` check required on `develop` is the user's step in GitHub's branch protection.

## Pinned actions

Every `uses:` names a full 40-character commit SHA, with the tag it had in a trailing `# vX.Y.Z` comment, so a moved
tag cannot run new code. `actions/checkout` uses the same SHA as `release.yml`. To update a pin:

1. Find the release tag on the action's GitHub page and its commit:
   `git ls-remote https://github.com/actions/<name> refs/tags/<tag>` (for an annotated tag, use the `^{}` line).
2. Replace the SHA and the trailing comment together; keep `checkout` the same in `ci.yml` and `release.yml`.
3. `CiWorkflowTests` (in `tests/Verdict.Core.Tests/`) checks the pin form and the checkout match.
