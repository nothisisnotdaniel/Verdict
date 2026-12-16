#!/bin/sh
# Moves the files vpk wrote (the desktop app's update packages, docs/update.md) into the upload folder and prints
# "<sha256>  <name>" for each, one per line, for the build job's vpk_sha256 output (docs/release.md).
# Usage: sh .github/scripts/vpk-files.sh <vpk output folder> <upload folder>
# It fails (exit 1) before moving anything when vpk wrote nothing, when an entry is not a regular file (a link, a
# folder), when a name has a character outside A-Z a-z 0-9 . _ -, or when the upload folder already holds the name.
set -eu
export LC_ALL=C

fail() {
  printf 'vpk-files: %s\n' "$1" >&2
  exit 1
}

[ "$#" -eq 2 ] || fail "usage: vpk-files.sh <vpk output folder> <upload folder>"
OUT="$1"
DIST="$2"
if [ ! -d "$OUT" ] || [ -L "$OUT" ]; then
  fail "the vpk output folder is missing"
fi
if [ ! -d "$DIST" ] || [ -L "$DIST" ]; then
  fail "the upload folder is missing"
fi

hash_of() {
  if command -v sha256sum > /dev/null 2>&1; then
    sha256sum "$1"
  else
    shasum -a 256 "$1"
  fi
}

ALL=$(find "$OUT" -mindepth 1 | wc -l | tr -d ' ')
FILES=$(find "$OUT" -mindepth 1 -maxdepth 1 -type f | wc -l | tr -d ' ')
[ "$ALL" -gt 0 ] || fail "vpk wrote no files"
[ "$ALL" -eq "$FILES" ] || fail "vpk wrote something that is not a regular file"

# First every check, then the moves: a refused name moves nothing.
COUNT=0
for FILE in "$OUT"/* "$OUT"/.[!.]* "$OUT"/..?*; do
  if [ ! -e "$FILE" ] && [ ! -L "$FILE" ]; then
    continue
  fi
  NAME=${FILE##*/}
  case "$NAME" in
    '' | *[!A-Za-z0-9._-]*) fail "a vpk file name has a character outside A-Z a-z 0-9 . _ -" ;;
  esac
  if [ ! -f "$FILE" ] || [ -L "$FILE" ]; then
    fail "$NAME is not a regular file"
  fi
  if [ -e "$DIST/$NAME" ] || [ -L "$DIST/$NAME" ]; then
    fail "$NAME is already in the upload folder"
  fi
  COUNT=$((COUNT + 1))
done
[ "$COUNT" -eq "$FILES" ] || fail "a vpk file name could not be read"

for FILE in "$OUT"/* "$OUT"/.[!.]* "$OUT"/..?*; do
  if [ ! -f "$FILE" ]; then
    continue
  fi
  NAME=${FILE##*/}
  # No pipe, so a failed hash fails the script itself.
  LINE=$(hash_of "$FILE")
  HASH=${LINE%% *}
  case "$HASH" in
    '' | *[!0-9a-f]*) fail "the hash of $NAME is not lowercase hex" ;;
  esac
  [ "${#HASH}" -eq 64 ] || fail "the hash of $NAME is not 64 characters"
  mv "$FILE" "$DIST/$NAME"
  printf '%s  %s\n' "$HASH" "$NAME"
done
