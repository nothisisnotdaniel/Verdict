# Release

`.github/workflows/release.yml` (workflow `Release`) builds Verdict for macOS, Windows and Linux from one commit and
puts the files on a GitHub release, so deciders and relay hosts download a tested build instead of building from
source. It also publishes five libraries as NuGet packages: `Verdict.Core`, `Verdict.Native`, `Verdict.Identity`,
`Verdict.Requests` ([requests.md](requests.md)) and `Verdict.DecisionUi` ([decision-ui.md](decision-ui.md)).
It is modelled on ControlRoom's `release.yml`, without signing.

## Triggers

- `push` to `develop`: a prerelease `vX.Y.(Z+1)-develop.<run number>` on the pushed commit.
- `pull_request` `closed` into `main`: the release `vX.Y.Z` on the merge commit, only for a merged pull request from
  `develop` in this repository titled exactly `release vX.Y.Z` (`/factory release` opens it).
- Nothing else: no `pull_request_target`, `workflow_run`, schedule or path filter. Top-level `permissions: {}`.

## Jobs

1. `changes` (`ubuntu-24.04`): `.github/scripts/ci_changes.py` sets `tests=false` only when every file a push
   changes is `backlog.md`, under `backlog/`, or a `CLAUDE.md` changed only inside its `## Lessons` section. Any
   other change or any doubt (zero `before`, a bad or unknown SHA, a git error, an unreadable payload, another
   event) gives `tests=true`. It exits 0 except when it cannot write `GITHUB_OUTPUT`.
2. `version` (`ubuntu-24.04`): runs for a push only when `tests` is `true`, and for a merged release pull request
   whatever it changes. So a backlog-only push ends green with nothing built. Its first step checks the event again:
   for a push `refs/heads/develop` and a 40-hex `GITHUB_SHA` equal to `HEAD`; for a pull request merged, head
   `develop`, same repository, a 40-hex merge SHA equal to `HEAD` and on `origin/main`. Outputs `version`,
   `target` (the commit) and `skip`.
3. `tests-macos` (`macos-15`, first step fails unless `uname -m` is `arm64`), `tests-windows` (`windows-latest`),
   `tests-linux` (`ubuntu-24.04`): `dotnet restore --locked-mode --force`, `dotnet build --no-restore -warnaserror`,
   `dotnet test --no-build --blame-hang --blame-hang-timeout 120s`.
4. `build-macos`, `build-windows`, `build-linux`: each needs only its own OS's tests job. Each uploads its files as
   one artifact (`build-<os>`) and reports each file's SHA-256 as a job output. `build-macos` and `build-windows`
   also pack the self-update files (below) and report them as the `vpk_sha256` output.
   `build-linux` also packs the five packages (`<id>.<v>.nupkg`), reports the SHA-256 of each and uploads them as one
   artifact of their own, `nuget-packages`, whose name does not match `build-*`, so `release` neither expects nor
   publishes it.
5. `release` (`ubuntu-24.04`): the only job that can write contents (`contents`, `id-token`, `attestations`). It
   builds nothing: it downloads the artifacts, fails unless they hold exactly the seven files below plus the reported
   `vpk` files, with no name twice, each matching the hash its build job reported (64 lowercase hex), writes
   `SHA256SUMS` (one line per file), attests every file `SHA256SUMS` lists with `actions/attest-build-provenance`
   (`subject-checksums`) and runs `gh release create` with all of them and `SHA256SUMS`, `--target` the commit,
   title `v<version>` and `--prerelease` for a version with a `-`. Then it prunes (below).
6. `publish-package` (`ubuntu-24.04`, after `release`): writes `packages`, `id-token` and `attestations`, and builds and
   checks out nothing. It takes the packages from the artifact, fails unless they are exactly the five expected files
   with the hashes `build-linux` reported, attests them and pushes them to GitHub Packages, each after the ones it
   depends on, with `--skip-duplicate`, so a second run passes.
7. `check-package` (`ubuntu-24.04`, reads `contents` and `packages`): restores `tests/PackageHost` and
   `tests/RequestHost` with the published version from the feed, builds and runs them; it fails when a part of the
   screen is missing or a step of receiving and answering a request does not hold. The restores are tried at most ten
   times together, 15 seconds apart, while the feed catches up.

The hash check catches a file swapped or changed between jobs (the hashes travel as job outputs, apart from the
artifact store); it cannot catch a compromised build job, which reports its own hash.

## Files

`<v>` is the version without the `v`.

| File | Built by | Content |
| --- | --- | --- |
| `verdict-<v>-osx-arm64.tar.gz` | `build-macos` | `src/Verdict.Desktop`, self-contained publish |
| `verdict-relay-<v>-osx-arm64.tar.gz` | `build-macos` | relay executable and `appsettings.json` |
| `verdict-<v>-win-x64.zip` | `build-windows` | `src/Verdict.Desktop`, self-contained publish |
| `verdict-relay-<v>-win-x64.zip` | `build-windows` | `verdict-relay.exe` and `appsettings.json` |
| `verdict-relay-<v>-linux-x64.tar.gz` | `build-linux` | relay executable and `appsettings.json` |
| `verdict-relay-<v>-linux-arm64.tar.gz` | `build-linux` | the same, cross-built on the x64 runner |
| `verdict-relay-docker-<v>.tar.gz` | `build-linux` | the relay hosting kit for Docker hosts (below) |
| `VerdictDesktop-*`, `releases.<channel>.json`, ... | `build-macos`, `build-windows` | the self-update files `vpk` wrote (below) |
| `SHA256SUMS` | `release` | `sha256sum` lines of the seven files above and every `vpk` file |

Each archive holds one top folder named like the archive (tarballs keep the relay's exec bit; the build checks it).
The relay's self-update ([relay.md](relay.md), "Updates") downloads `verdict-relay-<v>-<rid>.tar.gz`/`.zip` by
these exact names, takes `verdict-relay-<v>-<rid>/verdict-relay[.exe]` from it and checks it against its
`SHA256SUMS` line, so renaming the archives, their top folder or `SHA256SUMS` breaks every relay's update
(`RelayUpdateContractTests` checks the names in `release.yml`).
Everything is built with `-p:Version=<v>`; the relay with
`-p:PublishProfileFullPath=$GITHUB_WORKSPACE/deploy/relay/SingleFile.pubxml` (single-file, self-contained, see
[relay.md](relay.md)). The desktop app (Photino.Blazor, [desktop.md](desktop.md)) ships as its publish output.
`PublishProfileTests` loads every `deploy/**/*.pubxml` as XML, so a malformed profile (for example `--` inside an
XML comment, MSB4024) fails the test suite rather than the release build.

The relay hosting kit, `verdict-relay-docker-<version>.tar.gz` ([relay.md](relay.md), "Hosting kit"): `build-linux`
runs `.github/scripts/relay-kit.sh <version> <output folder>`, which packs exactly the files it names from
`deploy/relay/kit/`, with fixed modes (`updater.sh` and `check.sh` executable) and root as owner; a new kit file must be
added to its list. The step then unpacks the archive and lets `docker compose config -q` read it with dummy settings.
Develop prereleases carry the kit too. The kit's updater downloads `SHA256SUMS`, `verdict-relay-<v>-linux-<arch>.tar.gz`
and the kit archive by these names and takes files from them by exact path, so renaming one breaks every Docker host's
update (`KitFilesTests` compares the names).

The self-update files ([update.md](update.md)): `build-macos` and `build-windows` install `vpk` with
`dotnet tool install vpk --version 1.2.161 --tool-path vpk-tool`, the exact version of the `Velopack` package in
`Verdict.Desktop.csproj` (`ReleaseWorkflowTests` compares them), check the downloaded package against the SHA-512
nuget.org lists for that version (pinned in the step; a new version needs its new hash), and run `vpk pack --packId VerdictDesktop` on the
desktop publish output with `--delta None`, no token and channel `<os>` for a release or `develop-<os>` for a version
with a `-` (`os`: `osx`, `win`), so the two OSes' and develop's feeds never mix. `vpk` reads nothing from GitHub.
`.github/scripts/vpk-files.sh` then moves every file `vpk` wrote into the upload and prints `<sha256>  <name>` for
each; it fails, moving nothing, when `vpk` wrote nothing, an entry is not a regular file, a name has a character
outside `A-Z a-z 0-9 . _ -`, or the name is already in the upload. Those lines are the job's `vpk_sha256` output.
The exact file names come from `vpk`; the `release` job checks them, not a fixed list. `vpk` cannot run in
`dotnet test`, so a develop run is the real check of the pack step.

Each build job first restores `src/Verdict.Desktop` and `src/Verdict.Relay` (only the relay on Linux) with
`--locked-mode --force`, then publishes with `--no-restore`. `<RuntimeIdentifiers>` in `Verdict.Desktop.csproj`
(`osx-arm64;win-x64`) and `Verdict.Relay.csproj` (`osx-arm64;win-x64;linux-x64;linux-arm64`) puts every release
runtime into the committed `packages.lock.json` files, so a stale lock file fails the restore. A publish never restores:
a restore with `-r <rid>` narrows the runtimes to that one and no longer matches the lock file (NU1004). A new release
runtime goes into `<RuntimeIdentifiers>` first, then a local `dotnet restore` updates the lock file to commit.
`build-linux` restores `src/Verdict.Requests` (with Core, Native and Identity) and `src/Verdict.DecisionUi` in locked
mode too, in a step of its own. The two restores without `--locked-mode` are those of `tests/PackageHost` and
`tests/RequestHost`: they ask for a new version on every run.

A Release assembly names its PDB file. So that no published file holds the build folder, `Directory.Build.props` maps
the repository folder to `/_/` (`PathMap`) in every Release build of every project, the app and the relay included.

## Versions

- Develop: `.github/scripts/develop-version.sh <run number>` reads tag names on stdin and prints one patch above the
  highest SemVer tag that is not a `-develop` tag (prerelease parts like `-rc.1` count by their core), plus
  `-develop.<run number>`: `0.0.1-develop.7` with no tags, `0.2.1-develop.7` after `v0.2.0` and `v0.1.5-rc.1`.
  Lines that are not SemVer and parts over 9 digits are ignored. An empty, zero-led or non-numeric run number exits 1.
- Release: `.github/scripts/release-version.sh "<title>"` prints `X.Y.Z[-pre]` for `release vX.Y.Z[-pre]`; a line
  break (LF or CR), a missing `release v`, a non-SemVer version, build metadata or `-develop` anywhere exit 1 with
  nothing on stdout.

## Re-runs and existing tags

The `version` job checks the tag itself: if `v<version>` already exists on the target commit (a re-run), it reports
`skip=true`, every later job is skipped and the run ends green. If the tag exists on any other commit, the run fails:
a release never moves a tag.

## Pruning

After a proper `vX.Y.Z` (no `-` part), `Prune old prereleases` (`continue-on-error: true`) lists the prereleases with
`gh release list`, passes the tag names through `.github/scripts/old-prereleases.sh X.Y.Z` (prints exactly the
`vA.B.C-develop.<n>` tags with A.B.C at or below X.Y.Z; larger cores, `-rc` tags and other text stay) and deletes each
with `gh release delete --cleanup-tag`. A failed listing or deletion is only a warning.

## Security

- Only `release` and `publish-package` can write, each only what it needs, and neither runs a build;
  `publish-package` runs no repository code at all. Every other job has `contents: read` at most, `check-package` also
  `packages: read`. Every checkout has `persist-credentials: false`; only the release and prune steps get `GH_TOKEN`.
- The push and the feed restore get the run's token as `PACKAGES_TOKEN` in the step's `env:`. The job's own
  `nuget.config` in `$RUNNER_TEMP` names it as `%PACKAGES_TOKEN%`, which NuGet expands in memory, so the token is in
  no argument and no file. The builds and the runs of the two hosts do not get it.
- Old `-develop` package versions stay on GitHub Packages; only the GitHub prereleases are pruned.
- PR title, body, refs, job outputs and the run number reach the shell only through `env:`; no `run:` block holds an
  expression. Release notes go through `--notes-file`: a release gets its pull request body unchanged, a develop
  prerelease a fixed text naming its commit, and both a fixed paragraph on the unsigned macOS builds.

## Pinned actions

Every `uses:` names a 40-hex commit SHA with its tag in a trailing `# vX.Y.Z` comment. `actions/checkout` and
`actions/setup-dotnet` use the same SHAs as `ci.yml`; `upload-artifact`, `download-artifact` and
`attest-build-provenance` use ControlRoom's pins. Update a pin as [ci.md](ci.md) describes.
`ReleaseWorkflowTests` checks the workflow as text and `ReleaseScriptTests` runs the five scripts (both in
`tests/Verdict.Core.Tests/`; the script tests are `UnixFact`s, skipped on Windows).

## Verify a download

- Checksums: `shasum -a 256 -c SHA256SUMS` (macOS) or `sha256sum -c SHA256SUMS` (Linux) in the download folder.
- Provenance: `gh attestation verify <file> --repo nothisisnotdaniel/Verdict` shows that the file was built by this
  workflow from the release commit.

## macOS builds are unsigned

The macOS builds are not signed or notarized, so macOS blocks them at first start. After unpacking, run
`xattr -dr com.apple.quarantine <folder>` on the unpacked folder, or Control-click the file, choose Open and allow it
under System Settings > Privacy & Security. Signing is out of scope until a later job.
