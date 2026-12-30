#!/bin/bash
# The setup's part of an update: exit 0 when the relay answers under its public name, anything else when not.
# updater.sh runs it after each start (several times, until it succeeds) with RELAY_HOST and VERDICT_TAG set; what it
# prints goes to state/last-try.log. For another way to reach the relay, replace this file; updater.sh stays as it is.
set -u
export LC_ALL=C
cd -- "$(dirname -- "$0")" || exit 1
host=$(printf '%s' "${RELAY_HOST:?is set by updater.sh}" | tr 'A-Z' 'a-z')

status=$(docker compose exec -T tailscale tailscale status --json --peers=false </dev/null) || exit 1
status=${status//[[:space:]]/}
case $status in
  *'"BackendState":"Running"'*) ;;
  *) echo 'Tailscale is not connected: check TS_AUTHKEY, and the key expiry of this machine.'; exit 1 ;;
esac
case $status in
  *"\"DNSName\":\"$host.\""*) ;;
  *) echo "This machine's name in Tailscale is not RELAY_HOST ($host): check TS_HOSTNAME and MagicDNS."; exit 1 ;;
esac

# The relay answers only to its own names, so the request carries the public one.
answer=$(docker compose exec -T tailscale \
  wget -T 10 -qO- --header "Host: $host" http://127.0.0.1:5480/health </dev/null) || exit 1
[ "$answer" = ok ]
