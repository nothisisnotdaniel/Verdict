# Requests (Verdict.Requests)

`src/Verdict.Requests/` receives and answers decision requests on one data folder, without a user interface: the
inbound rules and limits, verdicts, comments, suggestions, invites, contacts, deadlines, the outbox and the polling of
the relay. Verdict's desktop app uses it as a project, other apps (Context) as the NuGet package `Verdict.Requests`, so
the security rules exist once. It references Verdict.Core and Verdict.Identity only and opens no listener.

What each action and each received message does is described in
[desktop.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/desktop.md) ("VerdictApp", "Inbound rules",
"Relay state").

A host may use the data folder of an installed Verdict, also while Verdict runs: see "Two programs, one folder".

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
service.Changed += Refresh; // reads service.Inbox again
service.Start();

// Once, for a new folder: without a relay URL nothing is polled, without a name there is no OwnCard.
string? refused = service.SaveSettings("Bob", "https://relay.example/");
// The contact who asks: add their card and give them service.OwnCard (or use an invite).
refused ??= service.AddPeer(theirCard);

// Later: the inbox stays empty until a contact's request has arrived.
if (service.Inbox.Count > 0)
{
    RequestView request = service.Inbox[0];
    refused = service.GiveVerdict(request.Key, request.Options[0].Id, "It scales.");
}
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
  translates them.
- `GiveVerdict` answers a request once. `VerdictGiven` means it is already answered here, `AnsweredElsewhere` that
  another program on the folder was first; both save and send nothing. `DecideAsAsker` does the same.
  `ResendVerdict(key)` sends the saved answer again, without its reason, while the proposer has not taken it
  (`VerdictGiven` once it has, `VerdictNotGiven` when there is no answer). `GiveVerdict` no longer sends again.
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

## Two programs, one folder

Two hosts, for example Verdict and Context, can run at once on one data folder and show the same requests, answers,
contacts and settings. Nothing has to be switched on. How the files are kept whole is in
[identity.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/identity.md) ("Two apps, one folder").

- **Both programs must be built from job 1159 or later.** An older one writes `requests.json`, `outbox.json` and
  `settings.json` without the lock and from its own memory, so it undoes what the other one saved.
- After `Start`, what the other program saved is in the views after at most one `SyncInterval` (2 s), and `Changed` is
  raised. A new relay URL also restarts the polling. Without a change the loop reads no file content and writes nothing.
- Every action first takes over what is on disk, so it never undoes the other program's change. It waits at most 2 s for
  the folder and then returns `FolderInUse`, with nothing changed: keep the user's text and let them try again. Adding a
  contact and the Verified mark wait up to 10 s. The views can be read meanwhile.
- The first saved answer counts. When `AnsweredElsewhere` comes back, or an answer appears that the user did not give in
  this program, show the given answer and keep what the user had typed.
- One program polls the relay at a time; the other one skips its poll and gets the result through the folder. Its
  `RelayState` stays what its own last poll found. When one program closes or crashes, the other one goes on and sends
  what is left in `outbox.json`.
- An invite's code is only in the memory of the program that made it. That program takes the reply; the other one leaves
  it on the relay until the invite expires (60 minutes at most).
- `RefusedCount`, the other counters and `LastContact` belong to one service and are not shared.
- `RequestFileUnreadable`, `OutboxFileUnreadable` and `PeerFileUnreadable` are true while that file cannot be read or is
  gone, `CommitFileUnreadable` while a `commit.json` left by a crash cannot be read. Nothing is saved over it
  and messages stay on the relay until it is back; tell the user.
- The folder must be on a local disk: the locks are not made for network drives.

## Options

| Option | Meaning |
|--------|---------|
| `Folder` | the data folder |
| `Time`, `Random`, `Nonces`, `Curve` | the clock, random bytes, relay nonces and the curve; the values above are the real ones |
| `Http` | the client for the relay; the host owns it |
| `Words` | the four words the views hold, asked by name each time, so the language can change while the service runs: `Me`, `UnknownPeer`, `Waiting`, `Answered`. Called under the service's lock: only look the word up |
| `PollInterval` | 60 s |
| `SyncInterval` | 2 s; how often the folder is checked for changes of another program |
| `DeadlinesOn`, `DeadlineInterval` | the loop that closes, escalates and reminds; on, 60 s. Off, the host calls `CheckDeadlines` itself or leaves it out |
| `IntakeOn`, `IntakeInterval` | taking questions from `intake/` ([intake.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/intake.md)); on, 5 s. Off, the folder is neither read nor created |
| `ContextStatusOn` | the status files for Context ([context-status.md](https://github.com/nothisisnotdaniel/Verdict/blob/develop/docs/context-status.md)); on. Off, their folder is neither read nor created |
| `PeerStore`, `Intake` | null; another store of `peers.json` or intake folder than those of `Folder` |

The inbound limits (open requests per proposer and in total, bytes of `requests.json`) are not options of the package:
a host cannot loosen them.

## Settings

Only services write `settings.json`; each save starts from the file as it is on disk. `SaveSettings(name, relayUrl)`
changes the name and the relay URL and keeps everything else. `Host` gives the part that belongs to the host (update
settings, theme, language) and `SaveHostSettings(change)` changes it; it cannot touch the name or the relay URL. It does
not raise `Changed`, and `change` runs under the service's lock, so it must not call the service.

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

- Sharing a folder with a build from before job 1159, or on a network drive.
- Live switching of the theme, language and update settings the other program saved: a host reads `Host` when it wants.
- Removing a contact: only the Verified mark can be removed.
- A stable public surface between versions: use the packages of one version together.
