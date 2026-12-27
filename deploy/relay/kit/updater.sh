#!/bin/bash
# Installs each new full Verdict release on this relay, and goes back when it is not healthy (README.md).
#   ./updater.sh            one run (cron, hourly); the first run installs the relay
#   ./updater.sh install    adds the hourly line to your crontab
# It knows nothing about how the relay is reached: check.sh next to it answers "does the relay answer under its
# public name", and compose.yaml has the relay as the service "relay". Bash 3.2, curl, tar, flock, coreutils, Docker.
#
# Files in state/ (a new updater.sh finds the files of the one before it, so keep their form):
#   updater.log    one line per run            last-try.log   what the last try printed
#   paused         create it to stop updates   lock           held by the running updater
#   failed         versions never tried again  tries          one line per started try of a version
#   update         an unfinished update: "<old> <new> <id> <phase> <sha256 of the new updater.sh>"; the phases:
#                    stop      the old relay is stopped and its database copied; the new version has not run on it
#                    start     the new version may have changed the database; the copy is complete
#                    restore   the copy is being put back: the database may be half written, start nothing on it
#                    restored  the copy is back
#   work/          the downloads of the running try and the new updater.sh
set -u
set -o pipefail
export LC_ALL=C
umask 077
PATH=$PATH:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/snap/bin

SITE=https://github.com/nothisisnotdaniel/Verdict
IMAGE=localhost/verdict-relay
TRY_NAME=verdict-relay-try
TRIES=5
COPY=/data/pre-update

# The "x" keeps a line feed at the end of the folder's name.
here=.
case $0 in */*) here=${0%/*} ;; esac
kit=$(cd -- "${here:-/}" && pwd -P && printf x) || exit 2
kit=${kit%?x}
cd -- "$kit" || exit 2
state=$kit/state
log=$state/last-try.log

locked=''
relay_host=''
current=''
failed_command=''
secrets=()

# ---- Log, messages and secrets ----

# Every text that goes to a file in state/ or to the failure command passes here.
masked() { # <text>
  local text=$1 i
  for ((i = 0; i < ${#secrets[@]}; i++)); do text=${text//"${secrets[i]}"/***}; done
  printf '%s\n' "$text"
}
to_log() {
  local line
  while IFS= read -r line || [ -n "$line" ]; do masked "$line"; done >>"$log"
}
logged() { "$@" 2>&1 | to_log; return "${PIPESTATUS[0]}"; }

note() { # <message>
  local message
  message=$(masked "$1")
  printf '%s\n' "$message"
  printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$message" >>"$state/updater.log"
  if [ -n "$locked" ] && [ "$(wc -l <"$state/updater.log")" -gt 2000 ]; then
    tail -n 1500 "$state/updater.log" >"$state/updater.log.new" && mv -f "$state/updater.log.new" "$state/updater.log"
  fi
}
finish() { note "$*"; exit 0; }
stop_with() { note "$*"; exit 1; }
# A failed try: the command from .env gets the message as its one argument; no shell reads it.
fail() {
  note "$*"
  if [ -n "$failed_command" ]; then
    timeout -k 5 60 "$failed_command" "$(masked "$*")" </dev/null >/dev/null 2>&1 9>&- ||
      masked "UPDATE_FAILED_COMMAND did not succeed (exit $?)" >>"$log"
  fi
  exit 1
}

# ---- Settings: .env is data and is never sourced ----

# Splits a line of .env into name and value (without quotes or a comment); fails for any other line. quote is the
# quote a value of several lines leaves open; escaped is a quoted value read with \" as a quote in it.
name='' value='' quote='' escaped=''
split_entry() { # <line>
  local line=${1%$'\r'}
  name='' value='' quote='' escaped=''
  line=${line#"${line%%[![:space:]]*}"}
  case $line in '' | '#'*) return 1 ;; esac
  case $line in export[[:space:]]*) line=${line#export}; line=${line#"${line%%[![:space:]]*}"} ;; esac
  name=${line%%[=:]*}
  [ "$name" != "$line" ] || return 1
  value=${line#"$name"}
  value=${value#?}
  name=${name%"${name##*[![:space:]]}"}
  case $name in '' | *[!A-Za-z0-9_.-]*) return 1 ;; esac
  value=${value#"${value%%[![:space:]]*}"}
  case $value in
    \"* | \'*)
      quote=${value%"${value#?}"}
      value=${value#?}
      case $value in
        *"$quote"*)
          escaped=${value%"$quote"*}
          escaped=${escaped//\\/}
          value=${value%%"$quote"*} quote='' ;;
      esac ;;
    '#'*) value='' ;;
    *)
      value=${value%%[[:space:]]#*}
      value=${value%"${value##*[![:space:]]}"} ;;
  esac
}
# Longest first, so a secret that is part of another one leaves no rest of it.
add_secret() { # <text>
  local i
  [ -n "$1" ] || return 0
  for ((i = ${#secrets[@]}; i > 0; i--)); do
    [ "${#secrets[i - 1]}" -lt "${#1}" ] || break
    secrets[i]=${secrets[i - 1]}
  done
  secrets[i]=$1
}
# Docker Compose can read a secret differently: a "#" right after the "=" is part of the value, and \n in double
# quotes is a line break.
add_raw_secrets() { # <line of .env>
  local raw=${1%$'\r'} part
  raw=${raw#*[=:]}
  case $raw in '#'*) add_secret "${raw%%[[:space:]]#*}" ;; esac
  raw=${raw#"${raw%%[![:space:]]*}"}
  case $raw in \"*'\n'*) ;; *) return 0 ;; esac
  raw=${raw#\"}
  raw=${raw%\"*}'\n'
  while [ -n "$raw" ]; do
    part=${raw%%'\n'*}
    add_secret "$part"
    raw=${raw#*'\n'}
  done
}
load_settings() {
  local line secret
  while IFS= read -r line || [ -n "$line" ]; do
    split_entry "$line" || continue
    secret=''
    case $name in
      *[Kk][Ee][Yy] | *[Tt][Oo][Kk][Ee][Nn] | *[Ss][Ee][Cc][Rr][Ee][Tt] | *[Pp][Aa][Ss][Ss][Ww][Oo][Rr][Dd])
        secret=yes
        add_secret "$value"
        add_secret "$escaped"
        add_raw_secrets "$line" ;;
      RELAY_HOST) relay_host=$value ;;
      VERDICT_TAG) current=$value ;;
      UPDATE_FAILED_COMMAND) failed_command=$value ;;
    esac
    # A quoted value over several lines: each of its lines is a secret of its own.
    while [ -n "$quote" ] && { IFS= read -r line || [ -n "$line" ]; }; do
      line=${line%$'\r'}
      case $line in *"$quote"*) line=${line%%"$quote"*} quote='' ;; esac
      [ -z "$secret" ] || add_secret "$line"
    done
  done <.env
}
write_tag() { # <tag>
  local line found='' new=.env.new
  rm -f "$new"
  {
    while IFS= read -r line || [ -n "$line" ]; do
      if split_entry "$line" && [ "$name" = VERDICT_TAG ]; then
        line=VERDICT_TAG=$1 found=yes
      fi
      printf '%s\n' "$line" || return 1
    done <.env
    [ -n "$found" ] || printf 'VERDICT_TAG=%s\n' "$1" || return 1
  } >"$new" && chmod 600 "$new" && mv -f "$new" .env
}

# ---- Versions and state files ----

is_version() {
  local form='^v(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$'
  [[ $1 =~ $form ]]
}
is_newer() { # <a> <b>: a is numerically above b
  local IFS=. i a b
  a=(${1#v}) b=(${2#v})
  for i in 0 1 2; do
    if [ "${a[i]}" -ne "${b[i]}" ]; then
      [ "${a[i]}" -gt "${b[i]}" ]
      return
    fi
  done
  return 1
}
count() { # <value> <file>: lines that are exactly the value
  local line n=0
  if [ -f "$2" ]; then
    while IFS= read -r line; do [ "$line" != "$1" ] || n=$((n + 1)); done <"$2"
  fi
  printf '%s\n' "$n"
}
hash_of() {
  local sum
  if command -v sha256sum >/dev/null 2>&1; then sum=$(sha256sum <"$1"); else sum=$(shasum -a 256 <"$1"); fi || return 1
  printf '%s\n' "${sum%% *}"
}
old='' new='' id='' phase='' script_hash=''
mark() { # <phase>
  phase=$1
  printf '%s %s %s %s %s\n' "$old" "$new" "$id" "$phase" "$script_hash" >"$state/update.new" &&
    mv -f "$state/update.new" "$state/update"
}

# ---- Docker ----

dc() { # <seconds> <tag> <docker compose arguments>
  local limit=$1 tag=$2
  shift 2
  VERDICT_TAG=$tag timeout -k 30 "$limit" docker compose "$@" </dev/null
}
docker_up() { timeout -k 5 30 docker version >/dev/null 2>&1 </dev/null; }
# Up, healthy, on the wanted image, and answering under its public name.
is_healthy() { # <tag>
  local container seen i
  container=$(dc 60 "$1" ps -q relay 2>/dev/null) && [ -n "$container" ] || return 1
  seen=$(timeout -k 5 30 docker inspect --format '{{.Config.Image}} {{.State.Health.Status}}' "$container" \
    2>/dev/null </dev/null)
  if [ "$seen" != "$IMAGE:$1 healthy" ]; then
    masked "The relay is \"$seen\", not \"$IMAGE:$1 healthy\"." >>"$log"
    return 1
  fi
  for i in 1 2 3 4 5 6 7 8 9 10 11 12; do
    [ "$i" -eq 1 ] || sleep 5
    if RELAY_HOST=$relay_host VERDICT_TAG=$1 logged timeout -k 5 60 "$kit/check.sh" </dev/null; then return 0; fi
  done
  masked 'check.sh: the relay does not answer under its public name.' >>"$log"
  return 1
}
start() { # <tag> <seconds>
  logged dc "$2" "$1" up -d --no-build --wait --wait-timeout 90 relay
  is_healthy "$1" && return 0
  logged dc 60 "$1" logs --tail 100 relay
  return 1
}
# A shell on the relay's data, with the relay stopped.
on_data() { # <tag> <script>
  logged dc 600 "$1" run --rm --no-deps -T --entrypoint sh relay -c "$2"
}

# ---- Getting a release: nothing is used before its checksum matched ----

reason=''
download() { # <name> <largest size in bytes> <seconds>
  local file=$state/work/$1
  if ! curl -fsSL --proto '=https' --proto-redir '=https' --connect-timeout 20 --max-time "$3" --max-filesize "$2" \
    "$SITE/releases/download/$new/$1" 2>"$state/work/curl.txt" </dev/null | head -c "$(($2 + 1))" >"$file"; then
    to_log <"$state/work/curl.txt"
    reason="$1 could not be downloaded"
    return 1
  fi
  if [ "$(wc -c <"$file")" -gt "$2" ]; then
    reason="$1 is too large"
    return 1
  fi
}
checksum_ok() { # <name>: exactly one line of SHA256SUMS names the file, and its hash is the file's
  local line lines=0 wanted='' form='^[0-9a-f]{64}$'
  while IFS= read -r line || [ -n "$line" ]; do
    case $line in "$1" | *[[:space:]*]"$1" | *[[:space:]*]"$1"[[:space:]]*) ;; *) continue ;; esac
    lines=$((lines + 1))
    if [ "${line#*  }" = "$1" ] && [[ ${line%%  *} =~ $form ]]; then wanted=${line%%  *}; fi
  done <"$state/work/SHA256SUMS"
  if [ "$lines" -ne 1 ] || [ -z "$wanted" ]; then
    reason="SHA256SUMS does not have exactly one proper line for $1"
    return 1
  fi
  if [ "$(hash_of "$state/work/$1")" != "$wanted" ]; then
    reason="$1 does not match its checksum"
    return 1
  fi
}
take() { # <archive> <path in it> <file>: the one file, as bytes, so no name or link in the archive is followed
  if ! timeout -k 5 300 tar -xzOf "$state/work/$1" "$2" 2>/dev/null >"$3" </dev/null || [ ! -s "$3" ]; then
    reason="$1 has no $2"
    return 1
  fi
}
# Downloads and checks everything the run needs, then builds the image. The running relay is not touched.
prepare() { # <runtime>
  local version=${new#v} work=$state/work
  local relay=verdict-relay-$version-$1 hosting=verdict-relay-docker-$version
  rm -rf "$work"
  mkdir -p "$work/image" || { reason='state/work could not be written'; return 1; }
  download SHA256SUMS 1048576 60 && download "$relay.tar.gz" 209715200 900 || return 1
  if [ -n "$current" ]; then download "$hosting.tar.gz" 5242880 120 || return 1; fi
  checksum_ok "$relay.tar.gz" || return 1
  if [ -n "$current" ]; then
    checksum_ok "$hosting.tar.gz" && take "$hosting.tar.gz" "$hosting/updater.sh" "$work/updater.sh" || return 1
    script_hash=$(hash_of "$work/updater.sh")
  fi
  take "$relay.tar.gz" "$relay/verdict-relay" "$work/image/verdict-relay" &&
    take "$relay.tar.gz" "$relay/appsettings.json" "$work/image/appsettings.json" || return 1
  # The image keeps these modes, and the relay runs as another user in it.
  if ! cp image/Dockerfile "$work/image/Dockerfile" || ! chmod 755 "$work/image/verdict-relay" ||
    ! chmod 644 "$work/image/appsettings.json" "$work/image/Dockerfile"; then
    reason='the image could not be prepared'
    return 1
  fi
  if ! logged timeout -k 30 1800 docker build --pull -t "$IMAGE:$new" "$work/image" </dev/null; then
    reason='the image could not be built'
    return 1
  fi
}
# The new version alone: no network, no real data.
starts_alone() {
  local i ok=''
  timeout -k 5 60 docker rm -f -v "$TRY_NAME" >/dev/null 2>&1 </dev/null
  if logged timeout -k 5 120 docker run -d --name "$TRY_NAME" --network none -e Urls=http://127.0.0.1:5480 \
    -e Relay__UpdatesEnabled=false -e "Relay__HostNames__0=$relay_host" "$IMAGE:$new" </dev/null; then
    for i in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do
      sleep 2
      if timeout -k 5 15 docker exec "$TRY_NAME" ./verdict-relay --health-check >/dev/null 2>&1 </dev/null; then
        ok=yes
        break
      fi
      [ "$(timeout -k 5 15 docker inspect --format '{{.State.Running}}' "$TRY_NAME" 2>/dev/null </dev/null)" = true ] ||
        break
    done
    logged timeout -k 5 30 docker logs --tail 100 "$TRY_NAME" </dev/null
  fi
  timeout -k 5 60 docker rm -f -v "$TRY_NAME" >/dev/null 2>&1 </dev/null
  [ -n "$ok" ]
}

# ---- Going back and finishing ----

went_back=''
# Starts the old version; if it is not healthy, puts back the database copy of this update and starts it again.
# A copy counts only with this update's id in its file "complete", which is written last.
go_back() {
  local result
  went_back="back at $old"
  if [ "$phase" != restore ]; then
    start "$old" 180 && return 0
    [ "$phase" = start ] || return 1
    docker_up || return 1
  fi
  logged dc 90 "$old" stop relay || return 1
  mark restore || return 1
  on_data "$old" "[ \"\$(cat $COPY/complete 2>/dev/null)\" = '$id' ] && [ -f $COPY/relay.db ] || exit 3
rm -f /data/relay.db* && cp -p $COPY/relay.db* /data/ && sync"
  result=$?
  # 3: there is no copy of this update, and nothing was changed. Anything else may have left half a database.
  if [ "$result" -eq 0 ]; then
    went_back="$went_back, with the database from before the update"
  elif [ "$result" -ne 3 ]; then
    return 1
  fi
  mark restored
  start "$old" 180
}
# After a failed or cut-off update.
back_and_finish() { # <reason>
  local failed
  failed=$(count "$new" "$state/failed")
  if ! go_back; then
    docker_up || fail "docker-error $new $1; Docker stopped answering, the next run goes back to $old"
    fail "failed $new $1; $old is NOT healthy either, the next run tries to recover it"
  fi
  rm -f "$state/update"
  rm -rf "$state/work"
  if [ "$failed" -gt 0 ]; then
    logged timeout -k 5 60 docker image rm "$IMAGE:$new" </dev/null
    fail "failed $new $1; $went_back"
  fi
  fail "interrupted $new $1; $went_back (try $(count "$new" "$state/tries") of $TRIES)"
}
give_up() { # <reason>: this version is never tried again
  docker_up || back_and_finish 'Docker stopped answering'
  printf '%s\n' "$new" >>"$state/failed"
  back_and_finish "$1"
}
# The new version runs and VERDICT_TAG names it: what is left never touches the relay or its database.
complete() {
  local tag next=$kit/.updater.sh.new result="updated $new from $old"
  for tag in $(timeout -k 5 60 docker image ls --format '{{.Tag}}' "$IMAGE" 2>/dev/null </dev/null); do
    case $tag in
      "$new" | "$old" | '<none>') ;;
      *) logged timeout -k 5 60 docker image rm "$IMAGE:$tag" </dev/null ;;
    esac
  done
  if [ "$(hash_of "$kit/updater.sh")" != "$script_hash" ]; then
    if [ -f "$state/work/updater.sh" ] && [ "$(hash_of "$state/work/updater.sh")" = "$script_hash" ] &&
      cp "$state/work/updater.sh" "$next" && logged bash -n "$next" && chmod 755 "$next" &&
      mv -f "$next" "$kit/updater.sh"; then
      result="$result, updater.sh too"
    else
      rm -f "$next"
      result="$result, but its updater.sh could not be used, so the old one stays"
    fi
  fi
  rm -f "$state/update" "$state/tries"
  rm -rf "$state/work"
  finish "$result"
}

# ---- The runs ----

first_run() { # <runtime>
  local later='nothing is installed yet; correct the cause and run it again (state/last-try.log)'
  prepare "$1" || fail "not-installed $new $reason; $later"
  starts_alone || fail "not-installed $new does not start; $later"
  start "$new" 900 || fail "not-installed $new did not become healthy; $later"
  write_tag "$new" || fail "not-installed $new .env could not be written; $later"
  rm -rf "$state/work"
  finish "installed $new"
}
update() { # <runtime>
  local try
  try=$(count "$new" "$state/tries")
  if [ "$(count "$new" "$state/failed")" -gt 0 ] || [ "$try" -ge "$TRIES" ]; then
    finish "failed-before $new; still at $current"
  fi
  : >"$log"
  printf '%s\n' "$new" >>"$state/tries" || stop_with 'state-error state/tries could not be written'
  try=$((try + 1))
  prepare "$1" || fail "not-installed $new $reason (try $try of $TRIES); still at $current"
  if ! starts_alone; then
    docker_up || fail "docker-error $new Docker stopped answering (try $try of $TRIES); still at $current"
    printf '%s\n' "$new" >>"$state/failed"
    logged timeout -k 5 60 docker image rm "$IMAGE:$new" </dev/null
    rm -rf "$state/work"
    fail "failed $new does not start; still at $current"
  fi

  old=$current
  id=$new-$(date -u +%Y%m%dT%H%M%SZ)-$$
  mark stop || fail "state-error state/update could not be written; still at $current"
  logged dc 90 "$old" stop relay || back_and_finish 'the relay could not be stopped'
  on_data "$old" "rm -rf $COPY && mkdir -m 700 $COPY && cp -p /data/relay.db* $COPY/ && sync &&
printf '%s\\n' '$id' >$COPY/complete && sync" || back_and_finish 'the database could not be copied'
  mark start || back_and_finish 'state/update could not be written'
  start "$new" 180 || give_up 'did not become healthy'
  write_tag "$new" || back_and_finish '.env could not be written'
  complete
}
run() {
  local latest arch runtime unfinished tool
  mkdir -p "$state" || exit 2
  for tool in flock timeout curl tar gzip docker; do
    command -v "$tool" >/dev/null 2>&1 || stop_with "state-error $tool is not installed"
  done
  exec 9>>"$state/lock" || exit 2
  flock -n 9 || finish 'busy another run is at work'
  locked=yes
  [ ! -e "$state/paused" ] || finish 'paused remove state/paused to go on'
  [ -f .env ] || stop_with 'state-error there is no .env; copy .env.example'
  load_settings
  [ -n "$relay_host" ] || stop_with 'state-error .env has no RELAY_HOST'
  [ -z "$current" ] || is_version "$current" || stop_with 'state-error VERDICT_TAG in .env is not vX.Y.Z'
  docker_up || stop_with 'docker-error Docker does not answer'

  if [ -e "$state/update" ]; then
    read -r old new id phase script_hash <"$state/update"
    is_version "$old" && is_version "$new" || stop_with 'state-error state/update cannot be read'
    case $phase in stop | start | restore | restored) ;; *) stop_with 'state-error state/update cannot be read' ;; esac
    # The id goes into a script for a shell.
    case $id in '' | *[!A-Za-z0-9.-]*) stop_with 'state-error state/update cannot be read' ;; esac
    [[ $script_hash =~ ^[0-9a-f]{64}$ ]] || stop_with 'state-error state/update cannot be read'
    : >"$log"
    [ "$current" != "$new" ] || complete
    [ "$current" = "$old" ] ||
      stop_with "state-error VERDICT_TAG in .env is neither $old nor $new, the versions of the unfinished update"
    if [ "$(count "$new" "$state/failed")" -gt 0 ]; then unfinished='did not become healthy in an earlier run'
    else unfinished='was cut off'; fi
    back_and_finish "$unfinished"
  fi
  if [ -n "$current" ]; then
    runtime=$(dc 60 "$current" ps -q --status running --status restarting relay 2>/dev/null) ||
      stop_with 'docker-error the relay could not be looked up'
    [ -n "$runtime" ] || finish 'not-running the relay is stopped; start it by hand'
  fi

  latest=$(curl -fsS --proto '=https' --connect-timeout 20 --max-time 30 -o /dev/null -w '%{redirect_url}' \
    "$SITE/releases/latest" 2>/dev/null </dev/null) || latest=''
  case $latest in
    "$SITE/releases/tag/"*) new=${latest#"$SITE/releases/tag/"} ;;
    *) stop_with 'lookup-error the latest release could not be read' ;;
  esac
  is_version "$new" || stop_with 'lookup-error the latest release has no vX.Y.Z tag'
  if [ -n "$current" ] && ! is_newer "$new" "$current"; then finish "up-to-date $current"; fi

  arch=$(timeout -k 5 30 docker version --format '{{.Server.Arch}}' 2>/dev/null </dev/null)
  case $arch in
    amd64) runtime=linux-x64 ;;
    arm64) runtime=linux-arm64 ;;
    *) stop_with 'state-error there is no relay for this processor (only amd64 and arm64)' ;;
  esac
  if [ -n "$current" ]; then update "$runtime"; fi
  : >"$log"
  first_run "$runtime"
}

# Every other crontab line stays as it is, byte for byte; nothing is written when the crontab cannot be read.
install_cron() {
  local line script=$kit/updater.sh
  case $kit in
    *[!A-Za-z0-9/._-]*)
      echo 'Not installed: the path of this folder may hold only letters, digits, "/", ".", "_" and "-".' >&2
      exit 1 ;;
  esac
  cron_files=$(mktemp -d) || exit 1
  trap 'rm -rf "$cron_files"' EXIT
  if ! crontab -l >"$cron_files/tab" 2>"$cron_files/errors" </dev/null; then
    case $(cat "$cron_files/errors") in
      *'no crontab for '*) : >"$cron_files/tab" ;;
      *) echo 'Not installed: your crontab could not be read.' >&2; exit 1 ;;
    esac
  fi
  while IFS= read -r line || [ -n "$line" ]; do
    line=${line#"${line%%[![:space:]]*}"}
    case $line in '#'*) continue ;; esac
    case " ${line//$'\t'/ } " in *" $script "*) echo "Already installed: $line"; exit 0 ;; esac
  done <"$cron_files/tab"
  if [ -s "$cron_files/tab" ] && [ -n "$(tail -c 1 "$cron_files/tab")" ]; then echo >>"$cron_files/tab"; fi
  line="17 * * * * $script >/dev/null 2>&1"
  if ! printf '%s\n' "$line" >>"$cron_files/tab" || ! crontab "$cron_files/tab"; then
    echo 'Not installed: your crontab could not be written.' >&2
    exit 1
  fi
  echo "Installed: $line"
}

case ${1-} in
  '') run ;;
  install) install_cron ;;
  *) echo 'usage: updater.sh [install]' >&2; exit 2 ;;
esac
exit
