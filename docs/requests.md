# Requests (Verdict.Requests)

`src/Verdict.Requests/` receives and answers decision requests on one data folder, without a user interface: the
inbound rules and limits, verdicts, comments, suggestions, invites, contacts, deadlines, the outbox and the polling of
the relay. Verdict's desktop app uses it as a project, other apps (Context) as the NuGet package `Verdict.Requests`, so
the security rules exist once. It references Verdict.Core and Verdict.Identity only and opens no listener.

What each action and each received message does is described in
[desktop.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/desktop.md) ("VerdictApp", "Inbound rules",
"Relay state").

**One folder, one program for now.** Do not run the package on the data folder of an installed Verdict before backlog
item 167 is done: only the keys and `peers.json` are made for two programs at once, `requests.json`, `outbox.json` and
`settings.json` are not. Give the host a folder of its own.

## Use

```csharp
using RequestService service = new(new RequestServiceOptions
{
    Folder = folder,
    Time = TimeProvider.System,
    Random = new SystemRandomSource(),
    Nonces = new RandomNonceSource(),
    Curve = new BouncyCurve25519(),
    Http = http,
    Words = word => texts[word],
    IntakeOn = false,
    ContextStatusOn = false,
});
service.Changed += Refresh;
service.Start();

RequestView request = service.Inbox[0];
string? refused = service.GiveVerdict(request.Key, request.Options[0].Id, "It scales.");
```

`tests/RequestHost` is a complete small host.

## Hosting

- Creating the service creates the folder and missing keys, loads the files and refuses a file that is not safe or not
  valid with an `IdentityException`. It sends nothing and starts no loop.
- `Start` starts the relay poller (once a relay URL is saved) and the loops that are switched on; `Stop`
  ends them, `Dispose` too. `PollOnceAsync` makes one poll without `Start`.
- Every member may be called from any thread. `Changed` is raised on any thread, after the service has let go of its
  lock, so a host with a user interface moves to its own thread first.
- An action returns null, or the fixed English text that says why it was refused. The texts are public constants of
  `RequestService`, or messages of `DecisionException` and `IdentityException`; none holds text of a peer. The host
  translates them. `VerdictGiven` means the request is already answered here.
- The views (`RequestView`, `PeerView`, ...) hold texts of peers as they came. Clean them with `SafeText`
  (Verdict.Core) before showing them.
- A message is deleted from the relay only after its result is saved. When the save fails, it stays there and a later
  poll takes it.

### Without creating keys

`KeyStore.LoadOrCreate`, which the service calls, silently creates a missing key, also when only one of the two is
missing. A host that must not create keys checks before it creates the service that **both** files exist:

```csharp
bool ready = File.Exists(Path.Combine(folder, KeyStore.SigningFile))
    && File.Exists(Path.Combine(folder, KeyStore.SealingFile));
```

## Options

| Option | Meaning |
|--------|---------|
| `Folder` | the data folder |
| `Time`, `Random`, `Nonces`, `Curve` | the clock, random bytes, relay nonces and the curve; the values above are the real ones |
| `Http` | the client for the relay; the host owns it |
| `Words` | the four words the views hold, asked by name each time, so the language can change while the service runs: `Me`, `UnknownPeer`, `Waiting`, `Answered`. Called under the service's lock: only look the word up |
| `PollInterval` | 60 s |
| `DeadlinesOn`, `DeadlineInterval` | the loop that closes, escalates and reminds; on, 60 s. Off, the host calls `CheckDeadlines` itself or leaves it out |
| `IntakeOn`, `IntakeInterval` | taking questions from `intake/` ([intake.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/intake.md)); on, 5 s. Off, the folder is neither read nor created |
| `ContextStatusOn` | the status files for Context ([context-status.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/context-status.md)); on. Off, their folder is neither read nor created |
| `PeerStore`, `Intake` | null; another store of `peers.json` or intake folder than those of `Folder`, for tests |

The inbound limits (open requests per proposer and in total, bytes of `requests.json`) are not options of the package:
a host cannot loosen them.

## Settings

The service is the only writer of `settings.json`. `SaveSettings(name, relayUrl)` changes the name and the relay URL
and keeps everything else. `Host` gives the part that belongs to the host (update settings, theme, language) and
`SaveHostSettings(change)` changes it; it cannot touch the name or the relay URL.

## Package

A release publishes `Verdict.Core`, `Verdict.Native`, `Verdict.Identity`, `Verdict.Requests` and `Verdict.DecisionUi`
at one version to GitHub Packages, and so does every prerelease of `develop`. Reference `Verdict.Requests`; it brings
Core, Identity and Native with it. Native has no public types: Identity needs it at run time.

The feed and the token are set up as for the decision screen
([decision-ui.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/decision-ui.md), "Package"), with
each package mapped to the feed:

```xml
<packageSource key="github">
  <package pattern="Verdict.Core" />
  <package pattern="Verdict.Native" />
  <package pattern="Verdict.Identity" />
  <package pattern="Verdict.Requests" />
</packageSource>
```

## What is not promised

- Two programs on one data folder (backlog item 167).
- Removing a contact: only the Verified mark can be removed.
- A stable public surface between versions: use the packages of one version together.

## Tests

`RequestServiceTests` and `BaseFolderTests` (`tests/Verdict.Desktop.Tests/`) cover the switches, the settings, a
failed save and a folder of the earlier code; the other tests there drive the same service through the desktop app.
`PackageTests` (`tests/Verdict.DecisionUi.Tests/`) packs the five libraries and lets `tests/RequestHost` restore, build
and run them. That host is a console app that knows only the packages: a proposer and a decider exchange a request over
a relay in memory, a request from an unknown sender and one with a changed byte are refused, and it exits non-zero when
a step fails (`--break byte` and `--break stranger` show that). It is not in `Verdict.slnx` and has no lock file. The
release workflow runs it against the real feed.
