#!/bin/sh
# Packs the relay hosting kit (deploy/relay/kit/, docs/relay.md "Hosting kit") into the release file
# <output folder>/verdict-relay-docker-<version>.tar.gz, with one top folder of the same name.
# Usage: sh .github/scripts/relay-kit.sh <version> <output folder>
# It takes exactly the files named here, sets their modes and makes root their owner, so nothing else that lies in
# the folder (a .env, a state/ folder) can get into a release. It fails (exit 1) when a file is missing.
set -eu
export LC_ALL=C

fail() {
  printf 'relay-kit: %s\n' "$1" >&2
  exit 1
}

[ "$#" -eq 2 ] || fail "usage: relay-kit.sh <version> <output folder>"
VERSION="$1"
OUT="$2"
case "$VERSION" in
  '' | [!0-9]* | *[!0-9A-Za-z.-]*) fail "the version is not X.Y.Z or X.Y.Z-pre" ;;
esac
if [ ! -d "$OUT" ] || [ -L "$OUT" ]; then
  fail "the output folder is missing"
fi

KIT=$(cd "$(dirname "$0")/../../deploy/relay/kit" && pwd)
NAME="verdict-relay-docker-$VERSION"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

mkdir "$WORK/$NAME" "$WORK/$NAME/image" "$WORK/$NAME/tailscale"
for FILE in .env.example README.md check.sh compose.yaml image/Dockerfile tailscale/serve.json updater.sh; do
  if [ ! -f "$KIT/$FILE" ] || [ -L "$KIT/$FILE" ]; then
    fail "$FILE is missing"
  fi
  cp "$KIT/$FILE" "$WORK/$NAME/$FILE"
  chmod 644 "$WORK/$NAME/$FILE"
done
chmod 755 "$WORK/$NAME" "$WORK/$NAME/image" "$WORK/$NAME/tailscale" "$WORK/$NAME/check.sh" "$WORK/$NAME/updater.sh"

# GNU tar and bsdtar (macOS, where the tests run too) name the owner options differently.
case $(tar --version) in
  *GNU*) set -- --owner=0 --group=0 --numeric-owner ;;
  *) set -- --uid 0 --gid 0 ;;
esac
COPYFILE_DISABLE=1 tar -czf "$WORK/kit.tar.gz" "$@" -C "$WORK" "$NAME"
mv "$WORK/kit.tar.gz" "$OUT/$NAME.tar.gz"
