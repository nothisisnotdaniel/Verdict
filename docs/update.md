# Self-update

The desktop app updates itself from the GitHub releases of `nothisisnotdaniel/Verdict` with Velopack 1.2.161, the
version Context uses (Context `docs/desktop-features.md`, "Update"). An installed copy checks at start and then on an
interval, downloads a newer version of its channel and has it put in place when the app closes; the next start runs
it. There is no dialog, no restart prompt and no "update now" button.

## Parts

| Part | Role |
| --- | --- |
| `Program.cs` | `VelopackApp.Build().Run()` first in `Main` (the installer's hooks), then `VerdictAppOptions.UpdateSources` |
| `IUpdateSource` | `IsInstalled`, `CheckAsync`, `DownloadAsync`, `ApplyOnExit`, `FoundVersion`; tests use a fake |
| `VelopackUpdateSource` | the real source; with `Program.cs` the only `.cs`/`.razor` file that names Velopack (`UpdateSourceTests` scans `src/`) |
| `StartupUpdate` | the loop (below), started and stopped by `VerdictApp.Start`/`Stop` |
| `UpdateOutcome` | one check's result: time, running version, kind and text |
| `UpdateStatus` | the last outcome of this run, with a `Changed` event the Settings page listens to |
| `UpdateLog` | `update.log` in the data folder (below), through `Verdict.Identity`'s `OwnerOnlyLog` |
| `UpdateChannel`, `UpdateChannels` | `Release`/`Develop`, the running version, the build's channel, labels |

## The loop

With updates on, `StartupUpdate` reads the settings and works out the effective channel: the setting, or when it is
null the running build's channel (`Develop` for a version with a SemVer prerelease label such as `1.3.0-develop.5`,
`Release` otherwise). It asks the source factory for that channel's source (again only when the channel changes or the
last call threw), then:

1. `IsInstalled` false (`dotnet run`, the Windows portable copy, an unpacked archive): outcome `not installed`, and no
   more checks in this run.
2. `CheckAsync` false: outcome `no newer version`; the next check runs after the interval on the clock.
3. A newer version: `DownloadAsync`, then `ApplyOnExit` (Velopack's `WaitExitThenApplyUpdates`, silent, no restart).
   Outcome `downloaded <v>, applies on restart`, and no more checks in this run.
4. Anything thrown: outcome `failed: <type>: <message>`, the message one line (`SafeText.OneLine`, line breaks and
   tabs as spaces), cut to 200 characters, with any http(s) URL's user info, query and fragment dropped. The next
   interval tries again.

Each outcome is written to `update.log` and then set as `UpdateStatus.Last`. The loop runs on a pool thread:
`VerdictApp.Start` returns at once and a check that never completes blocks nothing; `Stop` cancels it.
With updates off the loop calls nothing (no source is made, no request leaves the machine) and waits for a settings
change. `VerdictApp.SaveUpdateSettings` with changed values ends the current wait, so a newly enabled loop or a new
channel checks at once; the same values change nothing.

## Settings

`settings.json` version 2 holds `"updates": {"enabled", "channel", "intervalHours"}` (docs/desktop.md):

- `enabled`: default `true`.
- `channel`: `"release"`, `"develop"` or `null` (default: the running build's channel).
- `intervalHours`: 1 to 168, default 24. `SaveUpdateSettings` refuses other values with "The update interval must be
  between 1 hour and 7 days." and the store refuses a file holding them ("The settings file is not valid.").

A version 1 file loads with these defaults. The next save first keeps it as `settings.v1.json` (owner-only, never
overwriting an existing copy) and then writes version 2.

The Settings page has an "Updates" section: "Update automatically", the channel ("Same as this build (<channel>)",
"Releases", "Develop prereleases"), the interval (1 hour, 6 hours, 12 hours, 1 day, 7 days, plus the saved value when
the file holds another), its own Save button ("Saved." or the refusal), `Version <version>` (without the `+commit`
part; "development build" for a build without a version) and the last outcome, `No update check yet.` or
`Last check <local time>: <text>`, which re-renders when the status changes.

## Channels

`vpk pack` in the release workflow (docs/release.md) writes one feed per OS and kind of build:

| Effective channel | Windows | macOS | Prereleases |
| --- | --- | --- | --- |
| `Release` | `win` | `osx` | no |
| `Develop` | `develop-win` | `develop-osx` | yes |

`VelopackUpdateSource.FeedOf` maps the channel to Velopack's `ExplicitChannel`. A downgrade
(`AllowVersionDowngrade`) is allowed only when the effective channel differs from the running build's channel, so a
develop build can move to releases (whose version is lower) and back.

## Log

`update.log` in the data folder: one line per outcome, `yyyy-MM-ddTHH:mm:ssZ <version> <text>`, for example
`2026-03-02T09:00:00Z 1.2.0 no newer version`. Only the newest 100 lines are kept (and at most 256 KiB are read). The
file is written owner-only through a `.new` file and a rename. A `update.log` that is a link or not a regular file is
left alone and nothing is written (checked when the write starts and again just before the rename; a link put there
by the same user in between is replaced by the rename, never written through); a failed write never stops the loop
or the app.

## Trust model

Anyone who can publish a release in this repository can run code on every installed copy. The source uses HTTPS only,
no token and the fixed URL `VelopackUpdateSource.Repository`; it checks no signature (the Windows and macOS builds are
unsigned, docs/release.md). A downgrade happens only across a channel switch the user chose. While the repository is
private, a check finds nothing and only reports that.

**Renaming or moving the repository breaks the feed of every installed copy**: they keep asking the old URL. Users
then have to install a new build by hand.
