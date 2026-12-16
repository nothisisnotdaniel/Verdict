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
- **Fetching and deleting** are signed by the mailbox's own key. The first such request that passes the checks
  below **claims** the mailbox (see "Quotas, retention and backup"). Headers:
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
| `POST /mailboxes/{key}`, body `application/octet-stream` | `201` `{"id": "..."}`; `400` malformed key or empty body; `413` over 65536 bytes; `415` `unsupported media type` when the Content-Type is not `application/octet-stream` (case-insensitive, parameters ignored; a missing header is refused too); `429` `mailbox full`, `client full` (`ClientMaxBytes`) or `too many requests` (client over its rate); `507` `relay full` (`MaxTotalBytes`, or `UnclaimedMaxBytes` for an unclaimed mailbox) |
| `GET /mailboxes/{key}` (signed) | Claims the mailbox. `200` JSON list of `{"id", "receivedAt", "blob"}` (base64), oldest first, at most 100, only unexpired; `400` malformed key; `401` |
| `DELETE /mailboxes/{key}/messages/{id}` (signed) | Claims the mailbox (also on `404`). `204` deleted; `404` missing or in another mailbox (which stays untouched); `400`; `401` |
| `GET /health` | `200` `ok` (not rate limited) |

Error bodies are fixed short texts. The body limit is enforced before the blob is buffered: a declared length over the
limit is refused at once, a chunked body is read at most to the limit plus one byte, and Kestrel's
`MaxRequestBodySize` is the same limit.

Only `application/octet-stream` posts are taken because a browser page can send `text/plain`, form or multipart posts
as simple requests without a CORS preflight; an octet-stream post needs a preflight, which the relay never answers, so
a web page open on the relay host cannot fill mailboxes.

## Settings

`appsettings.json` next to the executable, section `Relay` (environment variables override, for example
`Relay__DataFolder`). `Urls` defaults to `http://127.0.0.1:5480` (loopback only).

| Setting | Default | Range | Meaning |
|---------|---------|-------|---------|
| `DataFolder` | empty = `data` next to the executable | — | Folder of `relay.db` (messages, nonces and claimed mailboxes). |
| `RetentionDays` | 30 | 1..3650 | Messages older than this are never returned and are purged. |
| `MaxBlobBytes` | 65536 | 1..65536 | Largest blob. |
| `MailboxMaxMessages` | 1000 | 1..2147483647 | Unexpired messages one mailbox may hold. |
| `MailboxMaxBytes` | 10485760 (10 MB) | 1..9223372036854775807 | Unexpired bytes one mailbox may hold. |
| `MaxTotalBytes` | 1073741824 (1 GB) | 1..9223372036854775807 | Blob bytes all mailboxes together may hold, expired messages included until the purge. |
| `ClientMaxBytes` | 67108864 (64 MB) | 1..9223372036854775807 | Blob bytes the messages of one client (an IPv4 address or an IPv6 /64) may hold, expired messages included until the purge. |
| `UnclaimedMaxBytes` | 268435456 (256 MB) | 1..9223372036854775807 | Blob bytes all unclaimed mailboxes together may hold, expired messages included until the purge. |
| `UnclaimedRetentionDays` | 7 | 1..3650 | Messages of an unclaimed mailbox older than this are purged. |
| `RequestsPerMinute` | 120 | 1..2147483647 | Requests to `/mailboxes` per client (IPv6 by /64, IPv4 by address) in a fixed one-minute window. |
| `TrustForwardedFor` | false | `true` or `false` | Count the last `X-Forwarded-For` address instead of the connection's, only for connections from loopback. |
| `BackupFolder` | empty = off | — | Folder for daily SQLite copies. |
| `BackupsKept` | 7 | 1..2147483647 | Newest copies kept. |

The relay refuses to start (exit code 1) when a setting of the `Relay` section is out of its range, is not a whole
number (or `true`/`false` for `TrustForwardedFor`), overflows, or is not a setting at all: a misspelled key, or a
stray key from an old `appsettings.json` or a `Relay__...` environment variable, stops the relay as well. It writes
one line per problem to stderr (which systemd, launchd and Docker keep), for example
`Relay setting MaxTotalBytes must be from 1 to 9223372036854775807.`, `Relay setting Relay:MaxBlobBytes must be a
whole number from 1 to 65536.` or `Relay setting Relay:MaxTotalByte is not a known setting.`; the line names the
setting and what it allows, never the configured value. A range line names the setting as in the table above; a
line about a key or a value that cannot be read gives the full configuration path (`Relay:...`) on purpose, as the
key came from a file or an environment variable and may not be spelled like a setting. Keys match without regard to case. All range failures come
in one go; the ranges are one table, `RelayOptions.Ranges`, read by validation (`ValidateOnStart`, each failure text
is the setting's name) and by the error line. No rule relates two settings: a `ClientMaxBytes` or
`UnclaimedMaxBytes` above `MaxTotalBytes` is allowed; it then never binds before `MaxTotalBytes` does.

## Quotas, retention and backup

- A post is checked in this order, and the first check that fails gives the answer: the client's rate (`429`
  `too many requests`; every post counts, refused ones too), the mailbox key (`400`), the Content-Type (`415`
  `unsupported media type`, before the body is read or any quota is checked), body size (`413` `too large`),
  `MaxTotalBytes` (`507` `relay full`), `UnclaimedMaxBytes` for an unclaimed mailbox (`507` `relay full`),
  `ClientMaxBytes` (`429` `client full`), then the mailbox quotas (`429` `mailbox full`). So a post that breaks
  both the unclaimed pool and its client's share gets `507`. The checks run on the declared `Content-Length` before
  the body is read, and all of them again under the store lock when storing, so two posts at the same time cannot
  overshoot a cap together. A refused post stores nothing.
- A mailbox at 1000 messages, or one that the next blob would take over 10 MB, refuses the post with `429` and
  stores nothing. Only unexpired messages count.
- The relay as a whole holds at most `MaxTotalBytes` of blobs. A post that would take it over (counted from the
  declared `Content-Length` before the body is read, and again when storing) is refused with `507` and stores
  nothing, whatever the mailbox. Deleted and purged messages free the room; the sum is read from `relay.db` at start.
  Clients retry a `507` later like any 5xx. Set it below the free disk space of the data folder (and leave room for
  the backups).
- A client over 120 requests in its minute gets `429` until the minute has passed. The limit counts an IPv6 client
  by its /64 prefix and an IPv4 client (also IPv4-mapped IPv6) by its address, the same key as `ClientMaxBytes`, so
  rotating through the addresses of one /64 does not give a fresh budget.
- **Claimed mailboxes.** A mailbox is claimed by the first signed `GET` or `DELETE` that passes the signature
  checks (even when the mailbox is empty or the message is missing); a request that gets `401` claims nothing. The
  claim is kept in the `claimed` table of `relay.db` (mailbox key and time) and survives a restart; claims are never
  pruned. A Verdict instance polls its mailbox at start, so it claims its mailbox at once.
- **Unclaimed pool.** The messages of all mailboxes that are not claimed may hold at most `UnclaimedMaxBytes`
  together; a post to an unclaimed mailbox that would take the pool over it gets `507`, while posts to claimed
  mailboxes still go through. Once a mailbox is claimed, its bytes leave the pool at once. The purge deletes
  messages of unclaimed mailboxes after `UnclaimedRetentionDays` (7), so a message posted to a mailbox that has not
  been polled yet lives only that long.
- **Client share.** The messages of one client may hold at most `ClientMaxBytes`, expired ones included until the
  purge; a post over it gets `429` `client full`. The relay keeps these counts in memory (rebuilt from `relay.db` at
  start and after each purge), so a post never scans the client's rows. A client is the address the rate limit counts (with
  `TrustForwardedFor`, the forwarded one); an IPv6 address counts by its /64 prefix, an IPv4 address by itself.
  `relay.db` stores no address: each message keeps HMAC-SHA256 of the address (or /64) under a key of 32 random
  bytes made at start and held only in memory (never logged), so the file and its backups cannot be traced back to
  a client. The trade-off: after a restart the key is new, so messages stored before it count for no client (all
  other counts are read back from `relay.db`). Messages from a `relay.db` written before this column existed count
  for no client either, and toward the unclaimed pool while their mailbox is unclaimed.
- **What this does not stop.** With the defaults, junk in unclaimed mailboxes can take at most 25% of the 1 GB cap
  and needs 4 or more client addresses (or /64s) to get there; the rest stays free for mailboxes that real
  instances poll. An attacker with many addresses can still make its own keys, claim their mailboxes with signed
  `GET`s and fill the claimed room up to `MaxTotalBytes`; posts then get `507` until messages are fetched or expire.
  Claiming its own junk mailboxes also moves their bytes out of the unclaimed pool, so such an attacker can fill the
  pool again; only its client share bounds how much each address adds.
  These limits narrow that hole, they do not close it. Set `MaxTotalBytes` well below the free disk space.
  Clients that share one IPv6 /64 (one household or office, some VPS hosts and carrier NATs) count as one client:
  they share the 120 requests a minute as they share `ClientMaxBytes`, so one of them can use up the budget of all.
  A client with a larger allocation (/48) can still use many /64s.
- `TrustForwardedFor`: turn it on when a proxy on the same machine forwards to the relay (`tailscale serve`, Caddy):
  both connect from loopback, so without it every client counts as one. The relay then uses the last address of
  `X-Forwarded-For` (the one the proxy added). It is ignored for any connection that is not from loopback, so a
  client cannot pick its own address. Leave it off in the container (the proxy is not on its loopback).
- Retention: a message older than `RetentionDays` is not returned by `GET` even before a purge. The purge runs at
  start and every 24 h and deletes expired messages, messages of unclaimed mailboxes older than
  `UnclaimedRetentionDays`, and nonces outside the timestamp window.
- Backup: with `BackupFolder` set, the relay writes `relay-backup-<UTC time>.db` with SQLite `VACUUM INTO` (a
  consistent copy that opens as a normal database) at start when the newest copy is a day old or missing, then
  every 24 h, and deletes all but the newest `BackupsKept`. Without it no file is written.
- Make the data and backup folders readable by the relay's account only (`chmod 700`; the systemd unit sets
  `StateDirectoryMode=0700` and `UMask=0077`): `relay.db` holds mailbox keys, times, sealed blobs and hashed senders.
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
   internet: keep the host patched, and set `MaxTotalBytes` well below the free disk space. `ClientMaxBytes` and
   `UnclaimedMaxBytes` keep junk posted to fresh mailboxes to a share of the cap, but an attacker with many
   addresses can still claim its own mailboxes and fill the relay up to `MaxTotalBytes` (new posts then get `507`
   until messages are fetched or expire; see "What this does not stop").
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
