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
- A key has a second mailbox, its **channel** `context` (job 745): `/mailboxes/<key>/context`. It is for the
  messages of the other app that shares the key (Context shares Verdict's data folder and identity,
  [identity.md](identity.md)), so that neither app fetches, refuses and deletes the other's messages. The channel
  is a mailbox of its own, stored under the mailbox string `<key>/context` (a `/` cannot occur in a key): its own
  listing, message ids, quotas, claim and nonces. A blob posted to one is never listed in or deleted from the
  other. It adds no trust: the same key signs, over the full request path, so a signature for
  `/mailboxes/<key>` is refused on `/mailboxes/<key>/context` and the other way round, and a nonce used on one may
  be used on the other.
  - `context` is the only channel and its name is exact (lower case). Any other path under a mailbox
    (`/mailboxes/<key>/other`, `/mailboxes/<key>/Context`, `/mailboxes/<key>/context/extra`) is `404` for every
    method and stores nothing.
  - The relay operator now also learns which of the two apps a message is for (the path), besides its size, the key
    and the time.
  - A relay from before job 745 does not know the channel and answers `404`. **Update every relay before an app
    uses the channel.** Until then a channel post is tried again later (see "Client"), and nothing is lost.

## Endpoints

| Request | Answer |
|---------|--------|
| `POST /mailboxes/{key}`, body `application/octet-stream` | `201` `{"id": "..."}`; `400` malformed key or empty body; `413` over 65536 bytes; `415` `unsupported media type` when the Content-Type is not `application/octet-stream` (case-insensitive, parameters ignored; a missing header is refused too); `429` `mailbox full`, `client full` (`ClientMaxBytes`) or `too many requests` (client over its rate); `507` `relay full` (`MaxTotalBytes`, or `UnclaimedMaxBytes` for an unclaimed mailbox) |
| `GET /mailboxes/{key}` (signed) | Claims the mailbox. `200` JSON list of `{"id", "receivedAt", "blob"}` (base64), oldest first, at most 100, only unexpired; `400` malformed key; `401` |
| `DELETE /mailboxes/{key}/messages/{id}` (signed) | Claims the mailbox (also on `404`). `204` deleted; `404` missing or in another mailbox (which stays untouched); `400`; `401` |
| `POST /mailboxes/{key}/context` | As `POST /mailboxes/{key}`, into the channel's mailbox |
| `GET /mailboxes/{key}/context` (signed) | As `GET /mailboxes/{key}`: claims and lists the channel's mailbox only |
| `DELETE /mailboxes/{key}/context/messages/{id}` (signed) | As the other `DELETE`: an id of the key's default mailbox is `404` here and stays |
| anything else under `/mailboxes/{key}/` | `404` |
| `POST /invites/{id}`, body `application/octet-stream` (not signed) | Stores an invite's card (1 to 512 bytes) under `id` for 60 minutes. `201` (no body); `400` `bad request` for an id that is not canonical base64url of 16 bytes, or an empty body; `415` `unsupported media type`; `413` `too large` over 512 bytes; `507` `relay full`; `429` `client full`, `network full` or `too many requests`; `409` `conflict` when the id exists (the stored card stays). See "Invites". |
| `POST /invites/{id}/take` (not signed) | `200` `application/octet-stream` with the card, and the invite is deleted in the same step; `404` `not found` for an unknown, used, expired or malformed id (all the same answer); `429` `too many requests` |
| `GET /health` | `200` `ok` (not rate limited) |
| any request whose `Host` is not one of the relay's names ("Host names") | `421` with no body and no `Content-Type`, before every endpoint, the rate limit and the `404` answer |

Error bodies are fixed short texts. The body limit is enforced before the blob is buffered: a declared length over the
limit is refused at once, a chunked body is read at most to the limit plus one byte, and Kestrel's
`MaxRequestBodySize` is the same limit.

Only `application/octet-stream` posts are taken because a browser page can send `text/plain`, form or multipart posts
as simple requests without a CORS preflight; an octet-stream post needs a preflight, which the relay never answers.
A page on a DNS-rebinding name (a name of the attacker's that resolves to 127.0.0.1 or the relay's address) is the
same origin as its own name and needs no preflight, but it sends that name as `Host`, and the Host check (`HostNames`,
"Host names") answers it `421`. With both checks, a web page open on the relay host cannot fill mailboxes.

## Host names

The relay answers only requests whose `Host` is one of its own names: `localhost`, `127.0.0.1`, `[::1]` and the
entries of `HostNames`. Every other request gets `421` (Misdirected Request) with no body, no `Content-Type` and no
header that holds the received or a configured name. The check (`HostCheck`) is the first middleware, so it runs
ahead of every endpoint (`/health` included), the rate limit and the `404` answer; a refused request does not count
toward `RequestsPerMinute` and stores nothing. It reads only the request's `Host` (Kestrel's parsed value, or
`:authority` on HTTP/2), never `X-Forwarded-Host`; the port is ignored and the name must equal an allowed one exactly,
without regard to case (no contains, prefix, suffix or wildcard match: `relay.example.com.`, `evil-relay.example.com`
and `127.0.0.2` are refused). A request with no or an empty `Host` is refused too. ASP.NET's own host filter
(`AllowedHosts`) is not used: it would answer `400` with a body.
Internationalized (non-ASCII) host names are not supported: an entry must be ASCII, and a punycode (`xn--`) `Host` reaches
the check as Unicode, so such a name would not match and gets `421`; use an IP address or an ASCII name.

`HostNames` is a list: in `appsettings.json` `"HostNames": ["relay.example.ts.net"]`, as environment variables
`Relay__HostNames__0`, `Relay__HostNames__1`, ... Each entry is a DNS name (labels of 1 to 63 letters, digits or
`-`, not starting or ending with `-`, 253 characters at most, no trailing dot), an IPv4 address in dotted form, or a
bracketed IPv6 address (`[fd00::5]`; it must match the form clients send). Unset or `[]` means loopback only, which
the local `--health-check` (it calls `127.0.0.1`) and a relay used only on its own machine need. Set it to the name
clients put in their relay URL: the Tailscale name, the Caddy site name, the LAN address, or `RELAY_HOST` at work.

**Upgrading.** An installed relay updates itself and keeps its `appsettings.json` ("Updates"). A relay reached
through Tailscale, Caddy or a LAN address answers `421` to all its clients after the update to this version until
`HostNames` lists the name they use. Add it to `appsettings.json` (or `Relay__HostNames__0`) and restart the relay.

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
| `MaxInvites` | 1000 | 1..2147483647 | Invites the relay holds at once; expired ones do not count. |
| `ClientMaxInvites` | 20 | 1..2147483647 | Invites one client (IPv6 by /64, IPv4 by address) may have stored at once; expired and taken ones do not count. |
| `NetworkMaxInvites` | 100 | 1..2147483647 | Invites one network (IPv6 by /48, IPv4 by /24) may have stored at once; expired and taken ones do not count. |
| `RequestsPerMinute` | 120 | 1..2147483647 | Requests to `/mailboxes` and `/invites` together per client (IPv6 by /64, IPv4 by address) in a fixed one-minute window. |
| `TrustForwardedFor` | false | `true` or `false` | Count the last `X-Forwarded-For` address instead of the connection's, only for connections from loopback. |
| `BackupFolder` | empty = off | — | Folder for daily SQLite copies. |
| `BackupsKept` | 7 | 1..2147483647 | Newest copies kept. |
| `UpdatesEnabled` | true | `true` or `false` | Check the GitHub releases and update the executable ("Updates" below). |
| `UpdateChannel` | empty = the build's channel | `release`, `develop` or empty, any case | `release`: releases `vX.Y.Z`; `develop`: prereleases `vX.Y.Z-develop.N`. |
| `UpdateIntervalHours` | 24 | 1..168 | Hours between update checks (the first runs 5 minutes after start). |
| `HostNames` | `[]` = loopback only | a list of DNS names, dotted IPv4 or bracketed IPv6 addresses | Names a request's `Host` may carry besides `localhost`, `127.0.0.1` and `[::1]`; any other gets `421` ("Host names"). |

The relay refuses to start (exit code 1) when a setting of the `Relay` section is out of its range, is not a whole
number (or `true`/`false` for `TrustForwardedFor` and `UpdatesEnabled`), overflows, has an `UpdateChannel` other
than `release`, `develop` or empty (`Relay setting UpdateChannel must be release, develop or empty.`), has a
malformed `HostNames` (an entry with a scheme, port, path, wildcard or space, an empty entry, an unbracketed IPv6
address, or one value instead of a list: `Relay setting HostNames must list host names without scheme, port or
path.`, one line however many entries are bad, never naming one), or is not a
setting at all: a misspelled key, or a
stray key from an old `appsettings.json` or a `Relay__...` environment variable, stops the relay as well. It writes
one line per problem to stderr (which systemd, launchd and Docker keep), for example
`Relay setting MaxTotalBytes must be from 1 to 9223372036854775807.`, `Relay setting MaxBlobBytes must be a
whole number from 1 to 65536.` or `Relay setting MaxTotalByte is not a known setting.`; the line names the
setting and what it allows, never the configured value. Every line names the setting as in the table above (an
unknown key as it was written, so a typo stays visible). Keys match without regard to case. All range failures come
in one go; the ranges are one table, `RelayOptions.Ranges`, read by validation (`ValidateOnStart`, each failure text
is the setting's name) and by the error line. No rule relates two settings: a `ClientMaxBytes` or
`UnclaimedMaxBytes` above `MaxTotalBytes` is allowed; it then never binds before `MaxTotalBytes` does.

## Invites

An invite lets a Verdict user hand their peer card to someone with a short one-time code instead of the whole card
([identity.md](identity.md), "Invite code"). The relay only parks the card: it never parses it, and it never
learns the code's check. Since job 749 the `id` is derived from the code's secret by a one-way hash, so the relay
does not learn the secret either, and the invitee's answer to the inviter is an ordinary sealed blob in the
inviter's mailbox.

- `POST /invites/{id}` stores the body under `id` (16 bytes the inviter derives from its code, canonical base64url, 22
  characters). The checks run in this order and the first that fails gives the answer: the client's rate (`429`
  `too many requests`), the id (`400`), the Content-Type (`415`, the same no-preflight rule as mailbox posts), the
  body size (`413` over 512 bytes, declared or chunked; `400` for an empty body), `MaxInvites` unexpired invites
  stored (`507` `relay full`), `ClientMaxInvites` unexpired invites of this client (`429` `client full`),
  `NetworkMaxInvites` unexpired invites of this client's network (`429` `network full`), an unexpired invite under
  this id (`409` `conflict`; the stored card stays as it was). A refused post stores nothing.
  The client is counted as for messages: the HMAC of its address under the in-memory key, never the address.
- The network is wider than the client: an IPv6 address counts by its /48 prefix, an IPv4 address (also
  IPv4-mapped IPv6) by its /24. A 6to4 address (`2002::/16`) whose embedded IPv4 (bits 16-48) is global counts by
  that IPv4's /24 (`2002:0801:0203::1` by `8.1.2.0/24`), the same bucket as native IPv4 clients of that /24, so one
  /24 cannot get 256 networks over 6to4. When the embedded IPv4 is in an IANA special-purpose range (0/8, 10/8,
  100.64/10, 127/8, 169.254/16, 172.16/12, 192.0.0/24, 192.0.2/24, 192.88.99/24, 192.168/16, 198.18/15,
  198.51.100/24, 203.0.113/24, 224/4, 240/4), the address keeps its /48 (`2002:0a00:0001::1` by
  `2002:a00:1::/48`), so clients behind a misconfigured 6to4 relay do not share one private /24. Only invites count by network; messages (`ClientMaxBytes`) and
  `RequestsPerMinute` keep the client (/64 or address). Each invite row keeps a second HMAC under the same in-memory key, of the
  network prefix, never the prefix itself, so after a restart earlier invites count for no network, as they count
  for no client. An invite stored before this column existed (a `relay.db` of an earlier version) has no network
  value: it stays takeable, counts toward `MaxInvites` and for no network. `network full` tells a caller only that
  its own network is at the cap.
- `POST /invites/{id}/take` returns the card and deletes the row in one SQLite statement, so of any number of
  parallel takes exactly one gets `200` and the rest `404`. It is a `POST`, not a `GET`, so a link scanner or a
  prefetcher cannot use up an invite. An unknown, used, expired or malformed id all get the same `404` `not found`:
  the endpoint tells nothing about which ids exist or existed. Nothing lists invites, and no other method or path
  under `/invites` is offered (`404` or `405`).
- Lifetime: 60 minutes after the post on the relay's clock (fixed, no setting). A take one second before answers
  `200`; at 60 minutes it answers `404`. A sweep at start and every minute deletes expired rows, so a card nobody
  took is gone from `relay.db` at most 60 minutes plus one sweep minute after its post. An expired invite counts
  toward no limit and frees its id even before the sweep.
- Every request to `/invites`, takes included, counts toward `RequestsPerMinute` together with `/mailboxes`.
  Invites do not count toward `MaxTotalBytes` or any other byte quota (at most `MaxInvites` × 512 bytes).
- What the relay can read: an invite's card is **not** sealed. While the relay holds it, the relay (and anyone
  who reads `relay.db`) can read the inviter's display name and both public keys, and nothing else: no message,
  no peer list. This is the one place the relay sees a display name. A daily backup made in that window keeps the
  card until that backup file is deleted (`BackupsKept`); see below.
- What the relay cannot do: hand out another card. The code holds a 128-bit check over the exact card bytes, which
  the relay never sees, so a swapped card (another key, or only another name) is refused by the invitee's app.
- What the caps do not stop: `NetworkMaxInvites` narrows the hole, it does not close it. One routed IPv6 /48
  (65536 /64s) or one IPv4 /24 now holds at most 100 invites, so filling the relay (`MaxInvites` 1000) needs 10 or
  more /48s or /24s. A party that has them (an IPv6 /32, a botnet, many rented hosts) can still keep `MaxInvites`
  invites stored and hold the relay at `507` `relay full`. That blocks new invites only: messages keep working, and
  peers can still exchange cards by hand. On a public relay, a lower `NetworkMaxInvites` or a higher `MaxInvites`
  raises the cost.
- What the network cap costs: users who share a /48 or /24 (customers of one ISP block, one VPS host, one office)
  share its 100 stored invites, each kept for 60 minutes at most, so one of them can block the others' invites with
  `429` `network full` until invites are taken or expire. Messages are not affected.
- The card and the id are never logged.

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
- The channel `context` of a key counts as a mailbox of its own for the per-mailbox numbers: 1000 messages and
  10 MB each, its own claim (a signed request on the channel claims the channel only, so an unclaimed channel is
  purged and counted in the unclaimed pool while the key's default mailbox is claimed) and its own nonces. So one
  key can hold two full mailboxes. Everything else is shared and unchanged: the client's rate (one limit per
  client for all paths), `ClientMaxBytes`, `MaxTotalBytes`, `UnclaimedMaxBytes`, the body limit and retention.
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
  claim is kept in the `claimed` table of `relay.db` (mailbox key and the time of the last signed request) and
  survives a restart. Each signed `GET` or `DELETE` that passes the checks refreshes that time. The purge deletes
  the claim of a mailbox that has had no signed request for `RetentionDays` (30) and holds no message (after the
  purge's own message deletions); the mailbox is then unclaimed again until its next signed request claims it anew.
  A Verdict instance polls its mailbox at start and often while it runs, so its claim stays. An instance offline for
  longer than `RetentionDays` loses its claim: messages posted to it meanwhile fall under the unclaimed rules
  (`UnclaimedMaxBytes`, `UnclaimedRetentionDays`) until it polls again.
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
  Claims do not count toward `MaxTotalBytes` and have no size cap: anyone can add one with a signed `GET` from fresh
  keys. The purge removes a claim after `RetentionDays` without a signed request (when its mailbox holds no
  message), so the `claimed` table is bounded only by time and the request rate.
  Clients that share one IPv6 /64 (one household or office, some VPS hosts and carrier NATs) count as one client:
  they share the 120 requests a minute as they share `ClientMaxBytes`, so one of them can use up the budget of all.
  A client with a larger allocation (/48) can still use many /64s.
- `TrustForwardedFor`: turn it on when a proxy on the same machine forwards to the relay (`tailscale serve`, Caddy):
  both connect from loopback, so without it every client counts as one. The relay then uses the last address of
  `X-Forwarded-For` (the one the proxy added). It is ignored for any connection that is not from loopback, so a
  client cannot pick its own address. Leave it off in the container (the proxy is not on its loopback).
- Retention: a message older than `RetentionDays` is not returned by `GET` even before a purge. The purge runs at
  start and every 24 h and deletes expired messages, messages of unclaimed mailboxes older than
  `UnclaimedRetentionDays`, nonces outside the timestamp window, and the claims of mailboxes with no signed request
  for `RetentionDays` and no message left. Its log line gives the three counts (never a mailbox key).
- Backup: with `BackupFolder` set, the relay writes `relay-backup-<UTC time>.db` with SQLite `VACUUM INTO` (a
  consistent copy that opens as a normal database) at start when the newest copy is a day old or missing, then
  every 24 h, and deletes all but the newest `BackupsKept`. Without it no file is written.
- Make the data and backup folders readable by the relay's account only (`chmod 700`; the systemd unit sets
  `StateDirectoryMode=0700` and `UMask=0077`): `relay.db` holds mailbox keys, times, sealed blobs and hashed senders,
  and for each invite not yet taken or swept its id, its card (a display name and two public keys, not sealed), its expiry
  and the hashed sender and network. A backup holds the same, so a backup made while an invite waits keeps that card as long as
  the backup file exists.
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
- **Docker with Tailscale, ready-made**: the hosting kit from a release, which also installs each new release
  ("Hosting kit" below). The next bullet is for a container you build from source yourself.
- **Docker**: `deploy/relay/Dockerfile` and `compose.yaml` (data volume, `restart: unless-stopped`, health check
  with `verdict-relay --health-check`). `compose.yaml` sets `Relay__HostNames__0: "relay.example.ts.net"`: replace
  it with the public name clients use (the Tailscale or Caddy name), or they get `421` ("Host names"); loopback and
  the health check work either way. Docker is not installed on the build machine, so these files are untested.
  The image sets the unprefixed `Urls=http://0.0.0.0:5480` (it wins over `appsettings.json`'s loopback `Urls`, which
  `ASPNETCORE_URLS` did not) and creates `/data` owned by `$APP_UID` before `VOLUME` and `USER`, so the relay is
  reachable from outside its container and can write its data folder. For a company server behind HTTPS on 443,
  use `deploy/relay/work/` (setup 4, [relay-work.md](relay-work.md)).

## Setups

1. **Tailscale (default).** Install Tailscale on the relay host and on every decider's machine, all in one tailnet
   (or share the host). Run the relay on loopback and expose it with `tailscale serve --bg 5480`; the relay URL is
   `https://<host>.<tailnet>.ts.net/`. Turn on `TrustForwardedFor` and set `HostNames` to `<host>.<tailnet>.ts.net`
   (tailscale serve passes that name as `Host`). Nothing is open to the internet. On a Docker host the hosting kit
   sets this up, with Tailscale in a container of its own ("Hosting kit" below).
2. **Port forward + dynamic DNS + Caddy.** For deciders without Tailscale: a dynamic DNS name for the home
   connection, a router port forward of 443 to the host, and Caddy as TLS proxy
   (`relay.example.org { reverse_proxy 127.0.0.1:5480 }`). Turn on `TrustForwardedFor` and set `HostNames` to the
   site name (`relay.example.org`; Caddy passes it as `Host`). The relay is then on the
   internet: keep the host patched, and set `MaxTotalBytes` well below the free disk space. `ClientMaxBytes` and
   `UnclaimedMaxBytes` keep junk posted to fresh mailboxes to a share of the cap, but an attacker with many
   addresses can still claim its own mailboxes and fill the relay up to `MaxTotalBytes` (new posts then get `507`
   until messages are fetched or expire; see "What this does not stop").
3. **LAN only.** For one site: set `Urls` to `http://<lan address>:5480` and `HostNames` to the LAN address (or the
   LAN DNS name clients use); no TLS (the blobs are sealed, the signatures stop replays), `TrustForwardedFor` off.
   Without TLS, anyone on the LAN can still see the metadata: mailbox keys, sizes and polling times.
4. **Work (Docker + company HTTPS).** For a company server: `deploy/relay/work/` runs the relay and Caddy with the
   company's certificate on 443 in one network namespace (`TrustForwardedFor` on, updates off, `HostNames` set from
   `RELAY_HOST`), reachable on the internal network or VPN only. Untested until someone runs it; see [relay-work.md](relay-work.md).

Keeping the host awake: the relay host must not sleep. On a Mac: `sudo pmset -a sleep 0 disksleep 0` (or
"Prevent automatic sleeping" in Energy settings) and "Start up automatically after a power failure"; on Linux mask
`sleep.target suspend.target`; on Windows set the power plan's sleep to "Never". A sleeping host only delays
delivery: clients keep unsent blobs as "not yet delivered" and retry.

## Hosting kit

Every release has `verdict-relay-docker-<version>.tar.gz` (job 1049): what a Docker host needs to run the relay
behind Tailscale and keep it up to date. The source is `deploy/relay/kit/`; its `README.md` is the guide for the host.
The tests use a fake Docker host.

Tried on a real arm64 Linux host (Docker 29, Compose 5.8):

- The guide through step 5, with a real Tailscale login and the full `check.sh`: first install of a real release
  (`v0.1.0`), then HTTPS under the public name, with a valid certificate, asked from another tailnet device.
- The guide's download step (download, checksum, unpack, build attestation), with the prerelease `v0.1.1-develop.116`.
- With a stand-in for the Tailscale container, a fake `crontab` and a local release server over http: `install`,
  updates, going back, a killed updater, a wrong checksum and a relay stopped by hand.

Not tried:

- amd64.
- An update from a full release that holds the kit.
- Step 6 of the guide with a real crontab.
- **Disable key expiry** in the Tailscale admin console (part of step 5).

**Files.** `updater.sh` (install and update), `check.sh` (does the relay answer under its public name), `compose.yaml`
and `tailscale/serve.json` (Tailscale and the relay in one network, the relay on `127.0.0.1:5480`, no published port),
`image/Dockerfile` (puts the released program into `runtime-deps`), `.env.example`, `README.md`. `updater.sh` knows
nothing about Tailscale: another setup replaces `check.sh` and the Compose files and keeps the service name `relay`.

**Run.** Cron starts `updater.sh` hourly (`updater.sh install` adds the line). In order:

1. A missing `flock`, `timeout`, `curl`, `tar`, `gzip` or `docker` ends the run with `state-error`. Nothing happens
   when another run holds `state/lock`, when `state/paused` exists, or when the relay was stopped by
   hand (`VERDICT_TAG` set, relay not running, no unfinished update recorded).
2. An unfinished update (`state/update`) is settled first. Before `VERDICT_TAG` was written: back to the old version.
   After it: only the remaining steps (images, script), never the old database.
3. The version is the tag `releases/latest` redirects to. Only an exact `vX.Y.Z` above `VERDICT_TAG` goes on.
4. The relay archive for the Docker server's processor and, for an update, the kit archive are downloaded over HTTPS
   with size and time limits. Each must match its one line in `SHA256SUMS`. Then the image is built.
5. The new version starts alone, without network and data. Then the relay stops, the database is copied to
   `/data/pre-update` and the new version starts on the real data. It is healthy when the container is, on the wanted
   image, and `check.sh` succeeds.
6. `VERDICT_TAG` is written, all images but the new and the old one go, and `updater.sh` is replaced by the one from the
   checked kit if `bash -n` accepts it. No other file of the kit is ever changed: a release that needs a change there
   must say so in its notes.

**Going back.** An unhealthy new version is stopped and the old one started; if that is not healthy either, the copy is
put back first. A copy counts only with the running update's id in its file `complete`, written last. If the old
version is not healthy even then, `state/update` stays and the next run tries again.

**Tries.** A version that failed its test start or its real start is in `state/failed` and never tried again. A failed
download, checksum or build and a cut-off update count in `state/tries`, five at most. The first run (`VERDICT_TAG`
empty) has no limit, needs only the relay archive and leaves `updater.sh` alone, so it also installs a release from
before the kit.

**Log and secrets.** `state/updater.log` gets one line per run (cut to 1500 lines above 2000), `state/last-try.log` the
last try's output. `UPDATE_FAILED_COMMAND` names a program that gets the message of each failed try as its one argument,
for 60 seconds at most and without a shell (a failure of it adds a line to
`state/last-try.log`). `.env` is read as data; the value of each entry whose name ends in `KEY`,
`TOKEN`, `SECRET` or `PASSWORD` is replaced by `***` in the logs and the message.

**Trust.** The updater runs with Docker rights, so whoever can publish a release can run code on the host, as with the
relay's own update. `SHA256SUMS` comes from the same release: it catches a damaged or mismatched file, not a
changed or malicious release.

A new `updater.sh` finds the state files of the one before it, so their form (described at its top) must stay readable.

## Updates

The relay updates itself from the GitHub releases of `nothisisnotdaniel/Verdict` (job 717), with the same three
settings, defaults and channel rule as the desktop app ([update.md](update.md)), but without Velopack. The code is in
`src/Verdict.Relay/Updates/`.

**When.** `RelayUpdateService` decides at start: with `UpdatesEnabled=false` it logs `Updates are off.` and sends
nothing. Otherwise a build that cannot update logs once `Updates are not possible for this build: <reason>.` and
sends nothing; the reasons are `development build` (version `0.0.0-local`, the default of a local build in
`Verdict.Relay.csproj`, or a version that is not SemVer), `running in a container` (`DOTNET_RUNNING_IN_CONTAINER`, so
the Docker image never updates itself; the hosting kit's updater replaces it, any other image is rebuilt by hand),
`not a single-file executable` (`dotnet run`, a normal publish,
`dotnet verdict-relay.dll`, tests) and `unsupported runtime` (anything but `osx-arm64`, `win-x64`, `linux-x64`,
`linux-arm64`). An updatable relay checks 5 minutes after start and then every `UpdateIntervalHours`; each check
logs exactly one line (a failed move of the older rollback copy, under **Failures**, adds one warning before it).

**A check.** One `GET https://api.github.com/repos/nothisisnotdaniel/Verdict/releases?per_page=100` with
`User-Agent: verdict-relay/<version>` and no token. Drafts and tags other than `vX.Y.Z` / `vX.Y.Z-develop.N` are
ignored. The effective channel is `UpdateChannel`, or when empty the build's: `develop` for a version with a SemVer
prerelease label (the `+commit` part dropped first), `release` otherwise. The highest version of that channel is
taken when it is above the running version (compared without `+commit`), or below it when the effective channel
differs from the build's (a channel switch); otherwise the log says
`Update check: no newer version than <v> on <channel>.`

**An update.** The release must list `verdict-relay-<v>-<rid>.tar.gz` (`.zip` on `win-x64`) and `SHA256SUMS`. The
relay then makes `.update/` next to its executable (this is the check that the folder is writable, before any
download), downloads `SHA256SUMS` (at most 1 MiB; the release list too) and the archive (at most 256 MiB) from
`https://github.com/nothisisnotdaniel/Verdict/releases/download/<tag>/<name>`, checks the archive's SHA-256 against
the one `<64 hex>  <name>` line for it, and copies the single entry `verdict-relay-<v>-<rid>/verdict-relay[.exe]`
into `.update/`. It gets the old file mode (Unix). Then the running executable is renamed to
`verdict-relay.previous[.exe]` (replacing an older one) and the new one takes its name; `appsettings.json` and the
data folder are not touched. A `verdict-relay.older[.exe]` left by an earlier failure is deleted (a delete that fails
is left for the next successful update). `.update/` is deleted, the log says
`Updated from <old> to <new>, restarting.`, and the relay stops gracefully.

**Failures.** A network error or timeout, a non-2xx answer, a redirect off HTTPS, an unreadable list, a missing
archive or `SHA256SUMS`, no or two lines for the archive, a hash mismatch, an archive without the entry, a body over
its cap, a folder that is not writable or a rename that fails: the running executable stays (a failed rename is
undone), `.update/` is deleted, and one warning `Update failed: <reason>; keeping <v>.` is logged with a fixed reason
(never a URL, header or server text). The next interval checks again. A leftover `.update/` (a crash mid-update) is
deleted at the next start. Only a successful update deletes `verdict-relay.older[.exe]`; a failure leaves it as it is.

When the new executable cannot take the old one's place and the old one cannot be moved back either, the old
executable is only at `verdict-relay.previous[.exe]` and `verdict-relay[.exe]` is missing. The older rollback copy
(the `verdict-relay.previous[.exe]` from before this update, moved into `.update/previous` for the swap) is then moved
next to it as `verdict-relay.older[.exe]`, replacing a left-over one, and the warning is `Update failed: the
executable cannot be replaced or put back; it is only at verdict-relay.previous, rename it by hand; the older copy is
at verdict-relay.older; keeping <v>.` (the text names `verdict-relay.older` without `.exe` on Windows too, like
`verdict-relay.previous`). With no older copy (no `verdict-relay.previous` before the update) the text ends after
`rename it by hand`. When the move of the older copy fails, the log first holds the fixed warning `Update: the older
rollback copy cannot be moved next to verdict-relay.previous; it is deleted with .update.`, then the text without the
older copy; the copy goes with `.update/`. No restart in either case.

The file moves of the swap go through an internal hook, `RelayUpdateService.MoveFile` (default `File.Move`), so a test
makes renames fail; the path where the undo fails too (only `verdict-relay.previous` is left, the older copy at
`verdict-relay.older`) is tested, and so is a failed move of the older copy to `verdict-relay.older`.

**Restart.** After an update `Program.Run` returns exit code 75 under a service manager, which starts the new
executable: systemd (`Restart=always`), launchd (`KeepAlive`; detected by `XPC_SERVICE_NAME=com.verdict.relay`) and
the Windows service (failure actions with `sc.exe failureflag VerdictRelay 1`, which the install script sets, so a
non-zero exit counts as a failure). Without a service manager the relay starts the new executable itself, with the
same arguments and working directory, and exits 0.

**Setup.** The executable folder must be writable by the relay's account: `sudo chown verdict-relay
/opt/verdict-relay` (the systemd unit has `ReadWritePaths=/opt/verdict-relay`), `sudo chown _verdictrelay
/usr/local/verdict-relay` on a Mac; the Windows service runs as LocalSystem. A relay installed before job 717 needs
these changes once; until then its checks log `the executable folder is not writable`.

**Turning it off.** `Relay__UpdatesEnabled=false` (or `"UpdatesEnabled": false` in `appsettings.json`). Then the
executable folder can stay owned by root and read-only to the relay (drop `ReadWritePaths` from the unit).

**Rollback.** Stop the service, rename `verdict-relay.previous[.exe]` back to `verdict-relay[.exe]`, set
`UpdatesEnabled=false` so it does not update again, and start the service. To go back one version further, or when
`verdict-relay.previous[.exe]` does not start, rename `verdict-relay.older[.exe]` (kept only after an update whose
undo failed, see **Failures**) to `verdict-relay[.exe]` in the same way; on Unix check that it is still executable
(`chmod +x`). Nothing rolls back by itself when a new version fails to start.

**Trust model.** Anyone who can publish a release in the repository can run code on every relay that updates. The
relay builds every URL itself from fixed parts and the checked tag (asset names from the JSON are only compared,
never followed), uses HTTPS only, sends no token, caps every body and takes one entry by its exact name (no path from
the archive is used). It checks no signature or attestation. A writable executable folder also means that a
compromised relay process could change its own executable and also replace the root-owned `appsettings.json` in
that folder (the folder's owner can rename or delete any file in it); `UpdatesEnabled=false` with a read-only folder
avoids that, or keep the settings out of the folder (`Relay__...` environment settings in the unit, plist or
service) when it is writable. A repository renamed or made private stops all updates (the checks then fail and say so).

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
- A sixth constructor argument names the **channel**: `null` (and the five-argument constructor) is the default
  mailbox, with exactly the requests of before; `RelayClient.ContextChannel` (`"context"`) posts to
  `mailboxes/<recipient>/context`, fetches `mailboxes/<own key>/context` and deletes
  `mailboxes/<own key>/context/messages/<id>`, each signed over that path. Any other text is an
  `ArgumentException` ("The channel is not known."). `Channel` reads it back. One client has one channel; an app
  that needs both mailboxes uses two clients. A channel post answered `404` (a relay that was not updated) is
  `RelayPostOutcome.Retry`, so the outbox keeps the item and tries again with its usual waits.
- Invites (job 743, neither call is signed): `PutInviteAsync(id, card)` never throws for an answer or a transport
  fault and returns a `RelayInviteOutcome`: `Stored` (`201`), `Full` (`429`, `507`), `NotOffered` (`404`, `405`:
  a relay from before invites) or `Failed` (every other status, for example `400`, `409`, `413`, `415`, `500`; a
  network error; a timeout). `TakeInviteAsync(id)` returns a `RelayInviteTake` (job 815): `Taken` with the bytes for a `200` of at most 512
  bytes, `NotFound` for `404` and `Refused` for every other status (for example `400`, `403`, `409`, `429`, `5xx`),
  none of them thrown; it throws `RelayException` for a longer `200` body ("The relay answer is too large."), a
  network error ("The relay could not be reached.") and a timeout ("The relay did not answer in time."). The desktop
  reads `Refused` as "The relay refused the invite. Try again later."; only a network error or a timeout reads "The
  relay could not be reached.". Both let a cancellation through as `OperationCanceledException`.
- `RelayOutbox` with `IOutboxStore` (`InMemoryOutboxStore`, and the desktop's durable `FileOutboxStore` in
  `outbox.json`, see [desktop.md](desktop.md)): items are
  `NotYetDelivered` until a post returns 201 (`Delivered`) or 400/413 (`Failed`, never retried). After a network
  error, timeout, 5xx, 429 or any other answer the next attempt waits 30 s, 60 s, 120 s ... at most 1 h.
- `RelayPoller`: polls at its interval (default 60 s), hands each message to `IRelayInbox`, deletes it only after
  the inbox accepted it (a refusing or throwing inbox leaves it on the relay), then sends due outbox items. A
  failed poll is counted (`FailedPolls`) and the next one runs as planned; cancellation stops `RunAsync`.
  `PollFinished` (`Action<bool>`, job 721) is raised once at the end of every finished poll, on the polling thread:
  true when the poll reached the relay (the fetch succeeded, or at least one outbox item came back `Delivered`),
  false otherwise (for example the fetch failed with a connection error or a 5xx and nothing was delivered). A
  cancelled poll raises nothing. The desktop shows it as the relay state ([desktop.md](desktop.md)).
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
- Bounded waits: `Waits` (`tests/Shared/Waits.cs`, one file linked into `Verdict.Core.Tests` and
  `Verdict.Desktop.Tests`) has three members. `BackgroundWorkLimit` is the 10 s limit, `Until(condition, what)` polls
  an observable state, and `Within(work, what)` runs the work on a pool thread and returns its result (an exception
  of the work comes through unchanged). At the limit both fail the test with
  `Timed out after <n> s waiting for <what>.` `Until` and `Within` each have an overload with the limit as a last
  `TimeSpan` argument; only the helper's own tests (`WaitsTests`) pass another limit.
- Updates (`tests/Verdict.Relay.Tests/Updates/`): `UpdateRig` starts a `RelayHost` with service overrides: a
  `FakeInstall` (version, runtime, single-file flag, an executable in its own temp folder), `FakeGitHub` (an
  `HttpMessageHandler` that serves the release list, `SHA256SUMS` and archives built in the test and records every
  request), `FakeRestarter` and `LogCapture` (an `ILoggerProvider`). Checks are fired with the fake clock; the tests
  wait for an outcome line in the log. `RestartModeTests` checks the restart choice without restarting anything,
  `RelayUpdateContractTests` reads `release.yml`.
- Hosting kit (`tests/Verdict.Relay.Tests/Kit/`, not on Windows): `KitRig` packs the real kit with `relay-kit.sh` and
  runs the real `updater.sh` in a temp folder, with the scripts in `Kit/Fakes/` (`docker`, `curl`, `crontab`, `flock`,
  `timeout`, `sleep`, `sync`) first in `PATH`; they must stay committed as executable. The fake `docker` can kill the
  updater before or after a chosen call. `KitFilesTests` also follows the guide's commands.
