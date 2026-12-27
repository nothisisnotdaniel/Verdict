# Verdict relay in Docker, with HTTPS through Tailscale

This kit sets up a Verdict relay on a Docker host and keeps it up to date. The relay gets its own name in your
tailnet, for example `https://verdict-relay.example.ts.net`. Only devices in your tailnet (or ones you share the
machine with) reach it, and no port is opened on the host.

| File | What it is |
| --- | --- |
| `updater.sh` | installs the relay, and later each new release |
| `check.sh` | tells the updater whether the relay answers under its public name |
| `compose.yaml`, `tailscale/serve.json` | the two containers: Tailscale and the relay |
| `image/Dockerfile` | the relay's image, made on your host from the released program |
| `.env.example` | the settings to fill in |

## What you need

- A Linux host (amd64 or arm64) that stays on, with Docker Engine 25 or newer, Docker Compose 2.24 or newer, bash,
  curl, tar with gzip, flock and cron. Your user must be allowed to run `docker`.
- A Tailscale account.

## 1. Prepare Tailscale

In the [admin console](https://login.tailscale.com/admin):

1. On the DNS page, turn on **MagicDNS** and **HTTPS Certificates**. Note your tailnet's name there
   (`example.ts.net`).
2. On the Keys page, generate an **auth key**: not reusable and not ephemeral (Tailscale deletes an ephemeral machine
   when it goes offline). If your tailnet's access rules use tags, give the key the tag they expect; otherwise other
   devices may not reach the relay.

## 2. Download, check and unpack

Set `VERSION` to the release you download, without the `v`. The checksum check must print `OK`; if it does not, nothing
is unpacked: delete the files. The kit then lives in `~/verdict-relay`; its path may hold only letters, digits, `/`, `.`, `_`
and `-`.

```sh
VERSION=X.Y.Z
curl -fLO "https://github.com/nothisisnotdaniel/Verdict/releases/download/v$VERSION/verdict-relay-docker-$VERSION.tar.gz"
curl -fLO "https://github.com/nothisisnotdaniel/Verdict/releases/download/v$VERSION/SHA256SUMS"
grep " verdict-relay-docker-$VERSION.tar.gz\$" SHA256SUMS | sha256sum -c - &&
  tar -xzf "verdict-relay-docker-$VERSION.tar.gz" &&
  mv "verdict-relay-docker-$VERSION" ~/verdict-relay
```

To also check where the file was built: `gh attestation verify <file> --repo nothisisnotdaniel/Verdict`.

## 3. Fill in the settings

```sh
cd ~/verdict-relay
cp .env.example .env
chmod 600 .env
nano .env
```

- `TS_HOSTNAME`: the machine name the relay gets in your tailnet, for example `verdict-relay`. No other machine may
  have it already.
- `RELAY_HOST`: the full name, `<TS_HOSTNAME>.<your tailnet's name>`, for example `verdict-relay.example.ts.net`.
- `TS_AUTHKEY`: the auth key from step 1.
- Leave `VERDICT_TAG` empty: the first run then installs the latest release and writes it there.

## 4. Install the relay

```sh
./updater.sh
```

This takes a few minutes, is quiet while it works and ends with `installed vX.Y.Z`. Any other first word names what to
fix: after `not-installed` the cause is in `state/last-try.log`, after `docker-error`, `lookup-error` or `state-error`
the line itself says it. Correct it and run `./updater.sh` again, as often as you need.

Then, from a device in your tailnet, ask the relay under its public name. The first answer can take a minute, because
Tailscale gets the certificate then:

```
curl https://<RELAY_HOST>/health
```

It must answer `ok`. If it does not, check that HTTPS Certificates is on (step 1).
`https://<RELAY_HOST>/` is the relay URL for Verdict.

## 5. Remove the auth key

The key is needed once; the login is now in a Docker volume. Empty `TS_AUTHKEY=` in `.env`, then run
`docker compose up -d` in `~/verdict-relay`, so the key is no longer in the container's settings either. In the admin
console, open the machine's menu and choose **Disable key expiry**; otherwise the relay drops out of your tailnet when
its login expires (after 180 days by default). `docker compose up -d` recreates the containers, so repeat
`curl https://<RELAY_HOST>/health` from step 4 afterwards.

## 6. Turn on the updates

```sh
./updater.sh install
```

This adds one line to your crontab, which runs `updater.sh` every hour. Running it again changes nothing. To take it
back, delete the line with `crontab -e`.

## What an update does

Each hour the updater looks for a newer full release (`vX.Y.Z`; never a development build or an older version). It
downloads the relay for your processor and the release's kit, and uses nothing whose checksum does not match the
release's `SHA256SUMS`. It tries the new version alone, without network or your data. Then it stops the relay, copies
the database, starts the new version and checks that it is healthy and answers under its public name. The relay is
away for about a minute.

The check of the public name asks inside the Tailscale container, so the updater does not test HTTPS or the
certificate. The `curl` in step 4 does.

If the new version is not healthy, the updater goes back to the previous one, with the database copy if needed. A
version that did not start is never tried again; a failed download or an interrupted update is tried again, five
times at most.

After a healthy update, `updater.sh` also replaces itself with the checked one from the new release. It never changes
`check.sh`, `compose.yaml`, `tailscale/`, `image/` or your other settings; when a release needs a change there, its
notes say so. Only the new and the previous image are kept. The Tailscale image is not updated: run
`docker compose pull tailscale && docker compose up -d` for that.

## Day to day

- **Log:** `state/updater.log` has one line per run, `state/last-try.log` what the last try printed.
- **Pause the updates:** `touch state/paused`; go on with `rm state/paused`. While paused, the updater touches
  nothing. If an update was cut off just before, the relay may stay stopped until the pause ends.
- **Stop the relay:** `docker compose stop relay`. The updater leaves a relay you stopped alone. Start it with
  `docker compose start relay`.
- **Get told about a failed update:** set `UPDATE_FAILED_COMMAND` in `.env` to the full path of a program, for example
  a small script that sends a mail. It runs after each failed try, with the log message as its only argument. It is
  one program, not a command line: no options, and no shell reads it. If it cannot run or exits with an error,
  `state/last-try.log` has a line that starts with `UPDATE_FAILED_COMMAND`.
- **Try a given-up version again:** the log then says `failed-before vX.Y.Z` each hour. Once the cause is fixed (for
  example an expired Tailscale key or a long outage), remove that version's line from `state/failed` and its lines from
  `state/tries`, where these files exist.
- **Backups:** the relay writes a copy of its database each day to `/data/backups` in the volume
  `verdict-relay_relay-data`. The copy from before the last update is in `/data/pre-update`.

## Security

- The updater runs by itself with your Docker rights, which are as good as root's. So whoever can publish a release in
  the Verdict repository can run code on this host. If you do not want that, skip step 6 and run `./updater.sh` when
  you choose.
- `SHA256SUMS` comes from the same release as the files. It catches a damaged or mismatched file, not a changed
  or malicious release.
- `.env` holds the auth key until you remove it: keep it readable by you only (`chmod 600 .env`). The updater leaves
  out the value of every setting whose name ends in `KEY`, `TOKEN`, `SECRET` or `PASSWORD` from its log files and
  messages.
