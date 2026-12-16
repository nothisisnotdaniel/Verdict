# Relay

`Verdict.Relay` (`src/Verdict.Relay/`) is the mailbox the Verdict owner runs on their own always-on machine. It
stores sealed blobs per recipient key until the recipient fetches and deletes them. It never reads a blob: no
parsing, no logging of content. The client side is `Verdict.Core.Relay` (`src/Verdict.Core/Relay/`). Decided in
spikes #3/#13 (job 679): self-hosted, by default behind Tailscale.

## Protocol

- A **mailbox key** is the recipient's 32-byte Ed25519 public key in canonical base64url without padding
  (43 characters). Any other length, alphabet or a non-canonical last character is malformed (400).
- **Posting** is anonymous: anyone who knows a key can leave a blob in its mailbox. The blob is sealed end to end
  (#2); the relay sees only its size, the key and the time.
- **Fetching and deleting** are signed by the mailbox's own key. Headers:
  - `X-Verdict-Timestamp`: Unix seconds; accepted within 300 s of the relay clock (exactly 300 s off is accepted,
    301 s is refused).
  - `X-Verdict-Nonce`: base64url (no padding) of 16 to 64 random bytes, never reused for the same mailbox.
  - `X-Verdict-Signature`: base64url Ed25519 signature over the UTF-8 text
    `verdict-relay-v1\n<METHOD>\n<path>\n<timestamp>\n<nonce>`, where `<path>` is the request path as the relay
    sees it (for example `/mailboxes/<key>/messages/<id>`), verified with the key in the path.
  - The relay checks all headers, the timestamp, the nonce form and the signature, and only then answers: every
    failure is the same `401` with the body `unauthorized`. A nonce is stored only after a valid signature, kept
    durably in the SQLite file until its timestamp is outside the 300 s window, so a replay is refused also after a
    restart.
  - A proxy in front of the relay must not rewrite paths: the client signs the path of its relay URL (a relay URL
    `https://host/base/` signs `/base/mailboxes/...`, so the relay must see `/base/...` too).

## Endpoints

| Request | Answer |
|---------|--------|
| `POST /mailboxes/{key}`, body `application/octet-stream` | `201` `{"id": "..."}`; `400` malformed key or empty body; `413` over 65536 bytes; `429` mailbox full or client over its rate; `507` relay full (`MaxTotalBytes`) |
| `GET /mailboxes/{key}` (signed) | `200` JSON list of `{"id", "receivedAt", "blob"}` (base64), oldest first, at most 100, only unexpired; `400` malformed key; `401` |
| `DELETE /mailboxes/{key}/messages/{id}` (signed) | `204` deleted; `404` missing or in another mailbox (which stays untouched); `400`; `401` |
| `GET /health` | `200` `ok` (not rate limited) |

Error bodies are fixed short texts. The body limit is enforced before the blob is buffered: a declared length over
the limit is refused at once, a chunked body is read at most to the limit plus one byte, and Kestrel's
`MaxRequestBodySize` is the same limit.

## Settings

`appsettings.json` next to the executable, section `Relay` (environment variables override, for example
`Relay__DataFolder`). `Urls` defaults to `http://127.0.0.1:5480` (loopback only).

| Setting | Default | Meaning |
|---------|---------|---------|
| `DataFolder` | empty = `data` next to the executable | Folder of `relay.db` (messages and nonces). |
| `RetentionDays` | 30 | Messages older than this are never returned and are purged. |
| `MaxBlobBytes` | 65536 | Largest blob. |
| `MailboxMaxMessages` | 1000 | Unexpired messages one mailbox may hold. |
| `MailboxMaxBytes` | 10485760 (10 MB) | Unexpired bytes one mailbox may hold. |
| `MaxTotalBytes` | 1073741824 (1 GB) | Blob bytes all mailboxes together may hold, expired messages included until the purge. |
| `RequestsPerMinute` | 120 | Requests to `/mailboxes` per client IP in a fixed one-minute window. |
| `TrustForwardedFor` | false | Count the last `X-Forwarded-For` address instead of the connection's, only for connections from loopback. |
| `BackupFolder` | empty = off | Folder for daily SQLite copies. |
| `BackupsKept` | 7 | Newest copies kept. |

## Quotas, retention and backup

- A mailbox at 1000 messages, or one that the next blob would take over 10 MB, refuses the post with `429` and
  stores nothing. Only unexpired messages count.
- The relay as a whole holds at most `MaxTotalBytes` of blobs. A post that would take it over (counted from the
  declared `Content-Length` before the body is read, and again when storing) is refused with `507` and stores
  nothing, whatever the mailbox. Deleted and purged messages free the room; the sum is read from `relay.db` at start.
  Clients retry a `507` later like any 5xx. Set it below the free disk space of the data folder (and leave room for
  the backups).
- A client over 120 requests in its minute gets `429` until the minute has passed.
- `TrustForwardedFor`: turn it on when a proxy on the same machine forwards to the relay (`tailscale serve`, Caddy):
  both connect from loopback, so without it every client counts as one. The relay then uses the last address of
  `X-Forwarded-For` (the one the proxy added). It is ignored for any connection that is not from loopback, so a
  client cannot pick its own address. Leave it off in the container (the proxy is not on its loopback).
- Retention: a message older than `RetentionDays` is not returned by `GET` even before a purge. The purge runs at
  start and every 24 h and deletes expired messages and nonces outside the timestamp window.
- Backup: with `BackupFolder` set, the relay writes `relay-backup-<UTC time>.db` with SQLite `VACUUM INTO` (a
  consistent copy that opens as a normal database) at start when the newest copy is a day old or missing, then
  every 24 h, and deletes all but the newest `BackupsKept`. Without it no file is written.
- Make the data and backup folders readable by the relay's account only (`chmod 700`; the systemd unit sets
  `StateDirectoryMode=0700` and `UMask=0077`): `relay.db` holds mailbox keys, times and sealed blobs.
- Disk encryption at rest for the data and backup folders is recommended (FileVault, LUKS, BitLocker): blobs are
  sealed, but keys and times are visible.

## Install

- **Single file** (any OS): from the repo root, `dotnet restore src/Verdict.Relay`, then
  `dotnet publish src/Verdict.Relay --no-restore -r <runtime> -p:PublishProfileFullPath="$PWD/deploy/relay/SingleFile.pubxml"`
  (`<runtime>` = `osx-arm64`, `linux-x64`, `linux-arm64`, `win-x64`, the runtimes in `<RuntimeIdentifiers>` of
  `Verdict.Relay.csproj`; a publish that restores with `-r` would rewrite `packages.lock.json` for that one runtime). The self-contained executable, with
  SQLite's native library inside, lands in `artifacts/relay/<runtime>/` with `appsettings.json`.
- **Linux**: `deploy/relay/verdict-relay.service` (systemd, `Type=notify` through `UseSystemd()`).
- **Mac**: `deploy/relay/com.verdict.relay.plist` (launchd LaunchDaemon: runs at boot without a login, restarts
  on exit). Set `UserName` to an existing account (or create `_verdictrelay`) that owns the data folder.
- **Windows**: `deploy/relay/install-windows-service.ps1` (`sc.exe create`, through `UseWindowsService()`).
- **Docker**: `deploy/relay/Dockerfile` and `compose.yaml` (data volume, `restart: unless-stopped`, health check
  with `verdict-relay --health-check`). Docker is not installed on the build machine, so these files are untested.

## Setups

1. **Tailscale (default).** Install Tailscale on the relay host and on every decider's machine, all in one tailnet
   (or share the host). Run the relay on loopback and expose it with `tailscale serve --bg 5480`; the relay URL is
   `https://<host>.<tailnet>.ts.net/`. Turn on `TrustForwardedFor`. Nothing is open to the internet.
2. **Port forward + dynamic DNS + Caddy.** For deciders without Tailscale: a dynamic DNS name for the home
   connection, a router port forward of 443 to the host, and Caddy as TLS proxy
   (`relay.example.org { reverse_proxy 127.0.0.1:5480 }`). Turn on `TrustForwardedFor`. The relay is then on the
   internet: keep the host patched, and set `MaxTotalBytes` well below the free disk space: many addresses posting
   to fresh mailboxes can fill the relay up to that cap (new posts then get `507` until messages are fetched or
   expire).
3. **LAN only.** For one site: set `Urls` to `http://<lan address>:5480`; no TLS (the blobs are sealed, the
   signatures stop replays), `TrustForwardedFor` off.
   Without TLS, anyone on the LAN can still see the metadata: mailbox keys, sizes and polling times.

Keeping the host awake: the relay host must not sleep. On a Mac: `sudo pmset -a sleep 0 disksleep 0` (or
"Prevent automatic sleeping" in Energy settings) and "Start up automatically after a power failure"; on Linux mask
`sleep.target suspend.target`; on Windows set the power plan's sleep to "Never". A sleeping host only delays
delivery: clients keep unsent blobs as "not yet delivered" and retry.

## Packages

`Microsoft.Data.Sqlite` (storage; 10.0.16, because 10.0.3 pulls SQLitePCLRaw 2.1.11 with advisory
GHSA-2m69-gcr7-jv3q), `BouncyCastle.Cryptography` (Ed25519, managed code), `Microsoft.Extensions.Hosting.Systemd`
and `Microsoft.Extensions.Hosting.WindowsServices` (10.0.3, the installed runtime's patch). Tests add
`Microsoft.AspNetCore.Mvc.Testing` and `Microsoft.Extensions.TimeProvider.Testing`.

## Client (`Verdict.Core.Relay`)

- `RelayClient(HttpClient, relay URL, IRelaySigner, TimeProvider, INonceSource)`: `PostAsync` (refuses a blob over
  65536 bytes without a request), `FetchAsync` (signed GET; reads at most 10 MB, checks every item against the
  schema: base64url id up to 64 characters, ISO time, base64 blob of 1 to 65536 bytes, at most 100 items) and
  `DeleteAsync` (signed DELETE). Failures are `RelayException` with fixed texts.
- `RelayOutbox` with `IOutboxStore` (`InMemoryOutboxStore`, and the desktop's durable `FileOutboxStore` in
  `outbox.json`, see [desktop.md](desktop.md)): items are
  `NotYetDelivered` until a post returns 201 (`Delivered`) or 400/413 (`Failed`, never retried). After a network
  error, timeout, 5xx, 429 or any other answer the next attempt waits 30 s, 60 s, 120 s ... at most 1 h.
- `RelayPoller`: polls at its interval (default 60 s), hands each message to `IRelayInbox`, deletes it only after
  the inbox accepted it (a refusing or throwing inbox leaves it on the relay), then sends due outbox items. A
  failed poll is counted (`FailedPolls`) and the next one runs as planned; cancellation stops `RunAsync`.
- `IRelaySigner` gives the instance's Ed25519 public key and signs; #2 supplies the real key (tests use a
  BouncyCastle test signer).

## Tests

- A test that runs the relay on a temp data folder disposes the relay host (and its `HttpClient`) first, then
  deletes the folder through `TempFolders.Delete` (`tests/Shared/TempFolders.cs`, one file linked into both test
  projects). Windows can keep `relay.db` open for a moment after the host is gone, so an `IOException` or
  `UnauthorizedAccessException` is retried until the folder is gone or the limit passes (10 s by default; the
  overload that takes a delete and a limit, used by the helper's own tests, may set another). Then the test fails
  with `Temp folder <path> still locked after <limit> s.` (`10 s` for the default), so a connection that is never
  closed still shows up. Any other exception fails at once; a missing folder is fine; a path not strictly inside the
  system temp path is refused with an `ArgumentException` and nothing is deleted.
- Users: `RelayClientTests` and `RelaySigningTests` (Core.Tests) and `TempFolder` (Relay.Tests, disposed after the
  `RelayHost` declared below it).
