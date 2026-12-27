# CI

`.github/workflows/ci.yml` (workflow `CI`) builds Verdict with 0 warnings and runs every test on GitHub Actions, and
builds it on Windows and runs the Windows-only tests there, so a broken change shows a red check on its pull request
before it merges. `job.py ci` in the factory waits for this run
by commit.

## Triggers

- `push` to `develop` and `main`.
- `pull_request`, with no branch or path filter: every pushed commit gets a run, because `job.py ci` looks runs up by
  commit. Never add `paths`, `pull_request_target`, `workflow_run` or `schedule`.

## What it runs

Two jobs, both on every trigger above (no `needs:` and no `if:`, so neither waits for the other):

- `build` on `ubuntu-latest` runs the whole suite.
- `build-windows` on `windows-latest` runs only the Windows tests (below).

There is no macOS leg: the desktop tests render the pages with bUnit and need no window, so they run on Linux; the
release builds the macOS app. Each job has `timeout-minutes: 10` (under `job.py ci`'s 980-second wait) and
`DOTNET_NOLOGO`/`DOTNET_CLI_TELEMETRY_OPTOUT` set. Steps of `build`, in order:

1. `Check out`: `actions/checkout` with `persist-credentials: false`.
2. `Set up .NET`: `actions/setup-dotnet` with `dotnet-version: "10.0.x"`.
3. `Restore`: `dotnet restore --locked-mode --force`. Locked mode fails the run on a stale `packages.lock.json`;
   `--force` keeps a cached `obj/` from skipping that check.
4. `Build`: `dotnet build --no-restore -warnaserror`.
5. `Test`: `dotnet test --no-build --blame-hang --blame-hang-timeout 120s`.

### The Windows job

`build-windows` has the same steps, env, limits and pinned actions as `build` (`CiWorkflowTests` checks that the two
differ only in the runner and the filter); only its `Test` step differs:
`dotnet test --no-build --blame-hang --blame-hang-timeout 120s --filter "Category=Windows"`.

- The filter selects exactly the `WindowsFact` tests (`tests/Verdict.Core.Tests/WindowsFactAttribute.cs`): the
  attribute is also an xUnit trait attribute, and its `WindowsTraitDiscoverer` gives every such test the trait
  `Category=Windows`. A new Windows-only test is a `[WindowsFact]` and is picked up by the job with no change here.
- These are the tests of the Windows file API (no-follow opens, links, junctions, long paths) and of the Windows lock
  path of `identity.lock` (the unshared open, no `flock`: `IdentityLockTests.Windows_*`). On macOS and Linux they are
  skipped, so without this job they ran only in `release.yml`, after the merge.
- Only these, not the whole suite (the user's choice for job 888): the rest runs on Linux in `build`, and the filter
  keeps the slower Windows run short. The whole suite on Windows still runs in the `tests-windows` job of `release.yml`
  before a release ([release.md](release.md)); its unfiltered run is unchanged by the trait.
- The test projects without a `WindowsFact` report that no test matches the filter, which does not fail the run.

## Limits and security

- Top-level `permissions: contents: read`; nothing grants more. The run uses no secrets and no `GH_TOKEN`.
- Runs on `pull_request`, never `pull_request_target`, so a fork pull request gets a read-only token and no secrets.
- No `run:` line contains an expression (`${{`), so no event text reaches the shell.
- Not in CI yet: a concurrency group, a NuGet cache, `dotnet format`, a macOS leg, the whole suite on Windows. Develop
  prereleases, releases and the skip for pushes that change only the backlog or lessons live in `release.yml`
  ([release.md](release.md)), which also runs the tests on macOS, Windows and Linux before it builds.
- Making the `build` and `build-windows` checks required on `develop` is the user's step in GitHub's branch
  protection.

## Pinned actions

Every `uses:` names a full 40-character commit SHA, with the tag it had in a trailing `# vX.Y.Z` comment, so a moved
tag cannot run new code. Both jobs use the same SHAs, and `actions/checkout` and `actions/setup-dotnet` the same as
`release.yml`. To update a pin:

1. Find the release tag on the action's GitHub page and its commit:
   `git ls-remote https://github.com/actions/<name> refs/tags/<tag>` (for an annotated tag, use the `^{}` line).
2. Replace the SHA and the trailing comment together, in both jobs; keep the pins the same in `ci.yml` and
   `release.yml`.
3. `CiWorkflowTests` (in `tests/Verdict.Core.Tests/`) checks the pin form and the checkout match.
