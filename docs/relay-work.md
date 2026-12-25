# Relay at work (Docker behind company HTTPS)

`deploy/relay/work/` runs the relay on a company server with Docker, behind Caddy with the company's certificate on
port 443, reachable on the internal network or VPN only. IT supplies a DNS name and a certificate; the folder holds
everything else. This is setup 4 in [relay.md](relay.md), "Setups". The step-by-step handbook for IT is
`handbooks/verdict-relay-work-setup.md` in the factory root.

**Status: untested.** Docker is not installed on the machine that builds Verdict, so this setup is untested until
someone runs it. It is written from the relay's code and settings, and `DeployFilesTests` (Relay.Tests) only parses
the files. Run the test below before giving colleagues the URL.

## Files

- `compose.yaml`: two services.
  - `relay` builds the image from the repo root (`context: ../../..`, `dockerfile: deploy/relay/Dockerfile`), sets
    `Urls: "http://127.0.0.1:5480"` (loopback only; it overrides the image's `0.0.0.0`), `Relay__TrustForwardedFor:
    "true"`, `Relay__UpdatesEnabled: "false"` (the container never replaces itself; update by rebuilding) and
    `Relay__HostNames__0: "${RELAY_HOST}"` (the relay answers `421` to any other `Host`; Caddy passes the site name
    on), and mounts `./data:/data`. Its only port is `443:443`, which Caddy listens on; 5480 is never published.
  - `https` is `caddy:2` with `network_mode: "service:relay"`, gets `RELAY_HOST` from `.env`, mounts `Caddyfile`
    and `./certs` read-only, and has no ports of its own (it shares the relay's).
- `Caddyfile`: a global block with `auto_https disable_redirects` (Caddy uses the given certificate and never asks
  a public CA) and `admin off`; the site `{$RELAY_HOST}` with `tls /certs/relay.crt /certs/relay.key`, a 128 KB
  request body limit and `reverse_proxy 127.0.0.1:5480`. No path on `reverse_proxy` and no rewrite: clients sign the
  request path, so the relay must see it unchanged.
- `.env.example`: one `RELAY_HOST=` line with an example name; copy it to `.env` (ignored by git).
- `certs/` and `data/` are ignored by git, so the TLS private key and `relay.db` are never committed from this
  checkout (`.gitignore`, checked by `WorkIgnoreTests`).

## Why Caddy shares the relay's network namespace

With `TrustForwardedFor` on, the relay trusts the forwarded client address (`X-Forwarded-For`) only from loopback.
`network_mode: "service:relay"` puts Caddy on the relay container's loopback, so the relay sees each colleague's
real address and its per-client limits (`RequestsPerMinute`, `ClientMaxBytes`, invites) apply per person. A proxy in
a separate container would reach the relay from the bridge network, not loopback: the relay would then see one
address for everybody, and all colleagues together would share one client's limits.

## The image fixes this setup needs

`deploy/relay/Dockerfile` sets the unprefixed `Urls=http://0.0.0.0:5480` (unprefixed environment variables win over
`appsettings.json`'s loopback `Urls`; the earlier `ASPNETCORE_URLS` lost to it, so the relay listened only inside its
container), and creates `/data` owned by `$APP_UID` before `VOLUME` and `USER`, so a fresh volume is writable by the
relay's user. For the bind mount `./data` here, IT still gives the host folder to uid 1654 (`chown 1654:1654 data`).

## Setup in short

1. On the VM: clone the repo, `cd deploy/relay/work`, `mkdir certs data`.
2. Put `relay.crt` (PEM, full chain, server certificate first) and `relay.key` (PEM, no password, mode 600) in
   `certs/`; `sudo chown 1654:1654 data && sudo chmod 700 data` (1654 is the aspnet image's app user, the Dockerfile's `$APP_UID`).
3. `cp .env.example .env` and set `RELAY_HOST` to the internal DNS name. It is both Caddy's site and the relay's
   `HostNames` entry, so clients using another name (an IP address or an alias) get `421`.
4. `docker compose up -d --build`; both services run and `relay` turns healthy.
5. Test from the internal network: `curl -sS https://<name>/health` without `-k`; then two Verdict apps with the
   relay URL `https://<name>/` exchange a request. `docker compose logs relay` must not show every request from
   `127.0.0.1`.

Update: `git pull`, then `docker compose up -d --build`. Renew the certificate: replace the files in `certs/`, then
`docker compose restart https`. Back up `data/` (it holds `relay.db`). Other settings go under the relay's
`environment` as `Relay__<Name>: "<value>"` (see [relay.md](relay.md), "Settings").

If the company terminates TLS elsewhere (a load balancer or nginx, IIS, F5), leave out `https` and run the relay on
the proxy's own machine with the systemd unit instead of Docker, so the proxy's connections come from loopback.
Do not use `deploy/relay/compose.yaml` for this setup: it is for Tailscale or Caddy on the host and publishes the
relay on the host's loopback only.
