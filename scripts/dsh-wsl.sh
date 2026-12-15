#!/usr/bin/env bash
# dsh-wsl — WSL-side helper for the Windows "DeepSeek Harness (WSL)" tray app.
#
# This script is uploaded into WSL by the tray application and is also usable
# directly:
#
#   dsh-wsl prepare [--update]      install/update Node.js, DSH and pnpm
#   dsh-wsl check                   compare the installed DSH version with npm latest
#   dsh-wsl start --port N --profile web [--workspace PATH]
#   dsh-wsl status                  print machine-readable state (DSH_WSL:key=value)
#   dsh-wsl stop                    stop the DSH web process this helper started
#
# Only the process recorded in run/dsh-web.pid is ever stopped. Unrelated DSH
# instances in the same distro are left alone.

set -u -o pipefail

HELPER_VERSION="0.1.0"

STATE_DIR="${DSH_WSL_STATE_DIR:-$HOME/.local/share/dsh-wsl}"
NODE_ROOT="$STATE_DIR/node"
NODE_CURRENT="$NODE_ROOT/current"
NODE_BIN="$NODE_CURRENT/bin/node"
NPM_CLI="$NODE_CURRENT/lib/node_modules/npm/bin/npm-cli.js"
TOOLS_PREFIX="$STATE_DIR/tools"
DSH_PACKAGE_DIR="$TOOLS_PREFIX/lib/node_modules/@deepseek-ai/dsh"
DSH_PKG="$DSH_PACKAGE_DIR/package.json"
DSH_BIN="$DSH_PACKAGE_DIR/lib/bin.js"
RUN_DIR="$STATE_DIR/run"
LOG_DIR="$STATE_DIR/logs"
CACHE_DIR="$STATE_DIR/cache"
SERVER_LOG="$LOG_DIR/dsh-web.log"
INSTALL_LOG="$LOG_DIR/install.log"
HELPER_LOG="$LOG_DIR/helper.log"
PID_FILE="$RUN_DIR/dsh-web.pid"
META_FILE="$RUN_DIR/dsh-web.meta"
URL_FILE="$RUN_DIR/dsh-web.url"

# Make the managed Node.js/npm/pnpm available to npm lifecycle scripts and to
# the DSH process itself (plugins and shell tools often expect node/npm/pnpm).
export PATH="$NODE_CURRENT/bin:$TOOLS_PREFIX/bin:$PATH"

# Node.js is installed from nodejs.org into this state directory so the app does
# not depend on a distro's (often older) nodejs package. DSH 0.3.x requires
# ^24.22.3 || >=26.13.1; the v26 channel satisfies that with headroom.
NODE_CHANNEL="${DSH_WSL_NODE_CHANNEL:-latest-v26.x}"
NODE_MIRROR="${DSH_WSL_NODE_MIRROR:-https://nodejs.org/dist}"
NODE_MIN_VERSION="26.13.1"
NODE_MIRROR="${NODE_MIRROR%/}"

PROFILE="web"
PORT="3080"
WORKSPACE=""
UPDATE="0"

DSH_VERSION=""
LATEST_VERSION=""
DSH_UPDATED="0"
STOPPED="0"

say() {
  printf 'DSH_WSL:%s\n' "$*"
}

usage() {
  cat <<'EOF'
dsh-wsl — WSL-side helper for DeepSeek Harness (WSL)

Usage:
  dsh-wsl prepare [--update]
  dsh-wsl check
  dsh-wsl start --port <port> --profile <profile> [--workspace <path>]
  dsh-wsl status
  dsh-wsl stop
  dsh-wsl version

Output lines use the form DSH_WSL:key=value.
EOF
}

ensure_dirs() {
  umask 077
  mkdir -p "$NODE_ROOT" "$TOOLS_PREFIX" "$RUN_DIR" "$LOG_DIR" "$CACHE_DIR" \
    || die "cannot create state directory: $STATE_DIR"
  chmod 700 "$STATE_DIR" "$RUN_DIR" "$LOG_DIR" 2>/dev/null || true
}

log() {
  mkdir -p "$LOG_DIR" 2>/dev/null || true
  printf '%s %s\n' "$(date '+%Y-%m-%dT%H:%M:%S%z')" "$*" >> "$HELPER_LOG" 2>/dev/null || true
}

die() {
  say "error=$*"
  log "ERROR $*"
  printf 'dsh-wsl: %s\n' "$*" >&2
  exit 1
}

info() {
  log "INFO $*"
}

version_ge() { # version_ge A B  ->  A >= B
  [ "$(printf '%s\n%s\n' "$2" "$1" | sort -V | head -n 1)" = "$2" ]
}

node_ok() {
  [ -x "$NODE_BIN" ] || return 1
  [ -f "$NPM_CLI" ] || return 1
  local v
  v="$("$NODE_BIN" -p 'process.versions.node' 2>/dev/null)" || return 1
  version_ge "$v" "$NODE_MIN_VERSION"
}

ensure_node() {
  if node_ok; then
    return 0
  fi

  command -v curl >/dev/null 2>&1 || die "curl is required to install Node.js"
  command -v tar >/dev/null 2>&1 || die "tar is required to install Node.js"
  command -v sha256sum >/dev/null 2>&1 || die "sha256sum is required to install Node.js"

  local arch
  arch="$(uname -m)"
  case "$arch" in
    x86_64|amd64) arch="x64" ;;
    aarch64|arm64) arch="arm64" ;;
    *) die "unsupported CPU architecture: $arch" ;;
  esac

  local ext="tar.xz" tarflag="J"
  if ! command -v xz >/dev/null 2>&1; then
    ext="tar.gz"
    tarflag="z"
  fi

  info "installing Node.js from $NODE_MIRROR/$NODE_CHANNEL"
  local sums="$CACHE_DIR/SHASUMS256.txt"
  curl -fsSL --retry 3 --connect-timeout 20 --max-time 120 \
    -o "$sums.tmp" "$NODE_MIRROR/$NODE_CHANNEL/SHASUMS256.txt" \
    || { rm -f "$sums.tmp"; die "cannot download Node.js checksums from $NODE_MIRROR"; }
  mv -f "$sums.tmp" "$sums"

  local file sum suffix
  suffix="-linux-$arch.$ext"
  file="$(awk -v s="$suffix" 'substr($2, length($2) - length(s) + 1) == s { print $2; exit }' "$sums")"
  [ -n "$file" ] || die "no Node.js build for linux-$arch in channel $NODE_CHANNEL"
  sum="$(awk -v f="$file" '$2 == f { print $1; exit }' "$sums")"
  [ -n "$sum" ] || die "Node.js checksum missing for $file"

  local tarball="$CACHE_DIR/$file"
  if [ ! -f "$tarball" ]; then
    curl -fL --retry 3 --connect-timeout 20 --max-time 900 \
      -o "$tarball.download" "$NODE_MIRROR/$NODE_CHANNEL/$file" \
      || { rm -f "$tarball.download"; die "cannot download Node.js: $file"; }
    if ! printf '%s  %s\n' "$sum" "$tarball.download" | sha256sum -c - >/dev/null 2>&1; then
      rm -f "$tarball.download"
      die "Node.js checksum mismatch for $file"
    fi
    mv -f "$tarball.download" "$tarball"
  fi

  local base="${file%.tar.xz}"
  base="${base%.tar.gz}"
  local dest="$NODE_ROOT/$base"
  if [ ! -x "$dest/bin/node" ]; then
    local tmp
    tmp="$(mktemp -d "$NODE_ROOT/.extract.XXXXXX")" || die "cannot create Node.js extraction directory"
    if ! tar "-x${tarflag}f" "$tarball" -C "$tmp"; then
      rm -rf "$tmp"
      die "cannot extract $file"
    fi
    if [ ! -x "$tmp/$base/bin/node" ]; then
      rm -rf "$tmp"
      die "unexpected Node.js archive layout: $file"
    fi
    rm -rf "$dest"
    mv "$tmp/$base" "$dest" || { rm -rf "$tmp"; die "cannot install Node.js into $dest"; }
    rm -rf "$tmp"
  fi

  ln -sfn "$dest" "$NODE_CURRENT" || die "cannot activate Node.js $base"
  [ -f "$NPM_CLI" ] || die "the Node.js installation does not contain npm"
  node_ok || die "installed Node.js is older than $NODE_MIN_VERSION"
  rm -f "$tarball" "$sums"
  info "Node.js ready: $("$NODE_BIN" -v)"
}

npm_timeout() {
  local seconds="$1"
  shift
  timeout "$seconds" env \
    NPM_CONFIG_PREFIX="$TOOLS_PREFIX" \
    NPM_CONFIG_CACHE="$CACHE_DIR/npm-cache" \
    NPM_CONFIG_UPDATE_NOTIFIER=false \
    NPM_CONFIG_FUND=false \
    NPM_CONFIG_AUDIT=false \
    NO_COLOR=1 \
    "$NODE_BIN" "$NPM_CLI" "$@"
}

installed_version() {
  [ -f "$DSH_PKG" ] || return 0
  "$NODE_BIN" -e 'try { const p = require(process.argv[1]); process.stdout.write(String(p.version || "")) } catch {}' "$DSH_PKG" 2>/dev/null || true
}

remote_latest_version() {
  local out
  out="$(npm_timeout 30 view @deepseek-ai/dsh@latest version --silent 2>>"$INSTALL_LOG" || true)"
  printf '%s\n' "$out" | tr -d '\r' | sed -n 's/^[[:space:]]*\([0-9][^[:space:]]*\)[[:space:]]*$/\1/p' | tail -n 1
}

ensure_pnpm() {
  [ -e "$TOOLS_PREFIX/bin/pnpm" ] && return 0
  info "installing pnpm"
  if npm_timeout 300 install -g --prefix "$TOOLS_PREFIX" pnpm@latest --no-fund --no-audit --loglevel=error >>"$INSTALL_LOG" 2>&1; then
    info "pnpm ready"
  else
    say "warning=pnpm installation failed; plugin installation may be unavailable"
    log "WARN pnpm installation failed"
  fi
}

ensure_dsh() {
  local installed before latest=""
  installed="$(installed_version)"
  before="$installed"

  if [ "$UPDATE" = "1" ]; then
    latest="$(remote_latest_version)"
    if [ -z "$latest" ]; then
      if [ -z "$installed" ]; then
        die "cannot reach the npm registry to install @deepseek-ai/dsh"
      fi
      say "warning=cannot check for the latest DSH version; using installed $installed"
      log "WARN update check failed; using installed $installed"
    fi
  fi

  if [ -z "$installed" ] || { [ "$UPDATE" = "1" ] && [ -n "$latest" ] && [ "$installed" != "$latest" ]; }; then
    local spec="@deepseek-ai/dsh@latest"
    [ -n "$latest" ] && spec="@deepseek-ai/dsh@$latest"
    info "installing $spec (installed=${installed:-none})"
    printf '\n[%s] installing %s\n' "$(date '+%Y-%m-%dT%H:%M:%S%z')" "$spec" >>"$INSTALL_LOG"
    if ! npm_timeout 900 install -g --prefix "$TOOLS_PREFIX" "$spec" --no-fund --no-audit --loglevel=error >>"$INSTALL_LOG" 2>&1; then
      if [ -n "$before" ] && [ -f "$DSH_PKG" ]; then
        say "warning=update to $latest failed; using installed $before"
        log "WARN update to $latest failed; using installed $before"
      else
        local tail_log
        tail_log="$(tail -n 12 "$INSTALL_LOG" 2>/dev/null | tr '\n' ' ')"
        die "failed to install @deepseek-ai/dsh: $tail_log"
      fi
    fi
  fi

  [ -f "$DSH_BIN" ] || die "DSH entrypoint not found after install: $DSH_BIN"
  local after
  after="$(installed_version)"
  [ -n "$after" ] || die "cannot read the installed DSH version from $DSH_PKG"

  if [ -n "$before" ] && [ "$before" != "$after" ]; then
    DSH_UPDATED="1"
  fi
  if [ -n "$latest" ] && [ "$after" != "$latest" ]; then
    say "warning=installed DSH $after does not match latest $latest"
    log "WARN installed DSH $after does not match latest $latest"
  fi

  DSH_VERSION="$after"
  LATEST_VERSION="$latest"
  ensure_pnpm
  say "dsh_version=$after"
  [ -n "$latest" ] && say "latest_version=$latest"
  say "updated=$DSH_UPDATED"
  say "node_version=$("$NODE_BIN" -v)"
}

print_common() {
  say "distro=${WSL_DISTRO_NAME:-unknown}"
  say "home=$HOME"
  say "state_dir=$STATE_DIR"
  say "helper_version=$HELPER_VERSION"
}

meta_get() {
  [ -f "$META_FILE" ] || return 0
  awk -v k="$1" 'index($0, k "=") == 1 { print substr($0, length(k) + 2); exit }' "$META_FILE" 2>/dev/null || true
}

proc_starttime() {
  awk '{ print $22 }' "/proc/$1/stat" 2>/dev/null || true
}

proc_is_ours() {
  local pid="$1" cmd expect actual
  [ -n "$pid" ] && [ -d "/proc/$pid" ] || return 1
  cmd="$(tr '\0' ' ' <"/proc/$pid/cmdline" 2>/dev/null || true)"
  case "$cmd" in
    *"$DSH_BIN"*) ;;
    *) return 1 ;;
  esac
  expect="$(meta_get starttime)"
  actual="$(proc_starttime "$pid")"
  if [ -n "$expect" ] && [ "$expect" != "$actual" ]; then
    return 1
  fi
  return 0
}

stop_owned_process() {
  local stopped="0"
  if [ -s "$PID_FILE" ]; then
    local pid mode i
    pid="$(tr -d '[:space:]' <"$PID_FILE" 2>/dev/null || true)"
    if proc_is_ours "$pid"; then
      mode="$(meta_get setsid)"
      if [ "$mode" = "1" ]; then
        kill -TERM -- "-$pid" 2>/dev/null || kill -TERM "$pid" 2>/dev/null || true
      else
        kill -TERM "$pid" 2>/dev/null || true
      fi
      for i in $(seq 1 50); do
        kill -0 "$pid" 2>/dev/null || break
        sleep 0.1
      done
      if kill -0 "$pid" 2>/dev/null; then
        if [ "$mode" = "1" ]; then
          kill -KILL -- "-$pid" 2>/dev/null || kill -KILL "$pid" 2>/dev/null || true
        else
          kill -KILL "$pid" 2>/dev/null || true
        fi
        sleep 0.2
      fi
      stopped="1"
    fi
  fi
  rm -f "$PID_FILE" "$URL_FILE" "$META_FILE"
  STOPPED="$stopped"
}

do_prepare() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --update) UPDATE="1" ;;
      *) die "unknown prepare option: $1" ;;
    esac
    shift
  done
  ensure_dirs
  ensure_node
  ensure_dsh
  print_common
  log "prepare complete: dsh=$DSH_VERSION latest=${LATEST_VERSION:-} updated=$DSH_UPDATED"
}

do_check() {
  [ $# -eq 0 ] || die "check takes no arguments"
  ensure_dirs
  ensure_node
  local installed latest update_available="0"
  installed="$(installed_version)"
  latest="$(remote_latest_version)"
  [ -n "$latest" ] || die "cannot reach the npm registry to check for updates"
  if [ -z "$installed" ] || [ "$installed" != "$latest" ]; then
    update_available="1"
  fi
  print_common
  say "dsh_version=$installed"
  say "latest_version=$latest"
  say "update_available=$update_available"
  say "node_version=$("$NODE_BIN" -v)"
  log "check complete: installed=${installed:-none} latest=$latest update_available=$update_available"
}

do_start() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --port)
        shift
        [ $# -gt 0 ] || die "--port needs a value"
        PORT="$1"
        ;;
      --profile)
        shift
        [ $# -gt 0 ] || die "--profile needs a value"
        PROFILE="$1"
        ;;
      --workspace)
        shift
        [ $# -gt 0 ] || die "--workspace needs a value"
        WORKSPACE="$1"
        ;;
      *) die "unknown start option: $1" ;;
    esac
    shift
  done

  case "$PORT" in
    ''|*[!0-9]*) die "invalid port: $PORT" ;;
  esac
  [ "$PORT" -ge 1 ] && [ "$PORT" -le 65535 ] || die "invalid port: $PORT"
  case "$PROFILE" in
    ''|*[!A-Za-z0-9_.-]*) die "invalid profile name: $PROFILE" ;;
  esac
  [ "$PROFILE" != "desktop" ] || die "the desktop profile is reserved for the Electron app"
  [ -n "$WORKSPACE" ] || WORKSPACE="$HOME"
  [ -d "$WORKSPACE" ] || die "workspace directory does not exist: $WORKSPACE"
  [ -w "$WORKSPACE" ] || die "workspace directory is not writable: $WORKSPACE"

  ensure_dirs
  [ -x "$NODE_BIN" ] || die "Node.js is not ready; run prepare first"
  [ -f "$DSH_BIN" ] || die "DSH is not installed; run prepare first"

  stop_owned_process || true

  if [ -f "$SERVER_LOG" ] && [ "$(stat -c %s "$SERVER_LOG" 2>/dev/null || echo 0)" -gt 5242880 ]; then
    mv -f "$SERVER_LOG" "$SERVER_LOG.1"
  fi
  : >>"$SERVER_LOG" || die "cannot write DSH log: $SERVER_LOG"
  chmod 600 "$SERVER_LOG" 2>/dev/null || true
  local offset
  offset=$(( $(stat -c %s "$SERVER_LOG") + 1 ))

  rm -f "$PID_FILE" "$URL_FILE" "$META_FILE"

  local choose_setsid="0"
  command -v setsid >/dev/null 2>&1 && choose_setsid="1"

  if [ "$choose_setsid" = "1" ]; then
    nohup setsid bash -c 'pidfile=$1; workdir=$2; shift 2; printf "%s\n" "$$" > "$pidfile"; cd "$workdir" || exit 97; exec "$@"' \
      _ "$PID_FILE" "$WORKSPACE" "$NODE_BIN" "$DSH_BIN" --profile "$PROFILE" --host 127.0.0.1 --port "$PORT" --no-open \
      >>"$SERVER_LOG" 2>&1 </dev/null &
  else
    nohup bash -c 'pidfile=$1; workdir=$2; shift 2; printf "%s\n" "$$" > "$pidfile"; cd "$workdir" || exit 97; exec "$@"' \
      _ "$PID_FILE" "$WORKSPACE" "$NODE_BIN" "$DSH_BIN" --profile "$PROFILE" --host 127.0.0.1 --port "$PORT" --no-open \
      >>"$SERVER_LOG" 2>&1 </dev/null &
  fi
  local launcher=$!

  local pid="" i
  for i in $(seq 1 50); do
    if [ -s "$PID_FILE" ]; then
      pid="$(tr -d '[:space:]' <"$PID_FILE" 2>/dev/null || true)"
      [ -n "$pid" ] && break
    fi
    sleep 0.1
  done
  if [ -z "$pid" ]; then
    kill "$launcher" 2>/dev/null || true
    die "failed to launch DSH web (no pid file was written)"
  fi

  sleep 0.2
  if ! kill -0 "$pid" 2>/dev/null; then
    local tail_log
    tail_log="$(tail -n 15 "$SERVER_LOG" 2>/dev/null | sed -E 's/(token=)[^ &]+/\1***/g' | tr '\n' ' ')"
    rm -f "$PID_FILE"
    die "DSH exited immediately: $tail_log"
  fi

  local starttime version
  starttime="$(proc_starttime "$pid")"
  version="$(installed_version)"
  umask 077
  {
    printf 'pid=%s\n' "$pid"
    printf 'starttime=%s\n' "$starttime"
    printf 'port=%s\n' "$PORT"
    printf 'profile=%s\n' "$PROFILE"
    printf 'workspace=%s\n' "$WORKSPACE"
    printf 'log_offset=%s\n' "$offset"
    printf 'version=%s\n' "$version"
    printf 'started=%s\n' "$(date +%s)"
    printf 'setsid=%s\n' "$choose_setsid"
    printf 'distro=%s\n' "${WSL_DISTRO_NAME:-}"
    printf 'home=%s\n' "$HOME"
    printf 'log=%s\n' "$SERVER_LOG"
  } >"$META_FILE" || die "cannot write state file: $META_FILE"
  chmod 600 "$META_FILE" 2>/dev/null || true

  print_common
  say "state=running"
  say "ready=0"
  say "pid=$pid"
  say "port=$PORT"
  say "profile=$PROFILE"
  say "workspace=$WORKSPACE"
  say "version=$version"
  say "log=$SERVER_LOG"
  log "started DSH pid=$pid port=$PORT profile=$PROFILE workspace=$WORKSPACE version=$version"
}

do_status() {
  [ $# -eq 0 ] || die "status takes no arguments"

  local state="stopped" ready="0" pid="" url="" version="" port="" profile="" workspace="" log_offset="" started=""
  if [ -s "$PID_FILE" ]; then
    pid="$(tr -d '[:space:]' <"$PID_FILE" 2>/dev/null || true)"
    if proc_is_ours "$pid"; then
      state="running"
      version="$(meta_get version)"
      port="$(meta_get port)"
      profile="$(meta_get profile)"
      workspace="$(meta_get workspace)"
      log_offset="$(meta_get log_offset)"
      started="$(meta_get started)"

      if [ -s "$URL_FILE" ]; then
        url="$(head -n 1 "$URL_FILE" 2>/dev/null | tr -d '\r' || true)"
      fi
      if [ -z "$url" ] && [ -f "$SERVER_LOG" ]; then
        case "$log_offset" in ''|*[!0-9]*) log_offset="1" ;; esac
        url="$(tail -c "+$log_offset" "$SERVER_LOG" 2>/dev/null \
          | tr -d '\r' \
          | grep -aoE 'https?://[^[:space:]]*[?&]token=[^[:space:]]+' \
          | tail -n 1 || true)"
        if [ -z "$url" ]; then
          url="$(tail -c "+$log_offset" "$SERVER_LOG" 2>/dev/null \
            | tr -d '\r' \
            | grep -aoE 'dsh web: https?://[^[:space:]]+' \
            | tail -n 1 \
            | sed -E 's/^dsh web: //' || true)"
        fi
        url="$(printf '%s' "$url" | sed -E $'s/\x1b\\[[0-9;?]*[ -\\/]*[@-~]//g' | tr -d '\r')"
        if [ -n "$url" ]; then
          printf '%s\n' "$url" >"$URL_FILE" 2>/dev/null || true
          chmod 600 "$URL_FILE" 2>/dev/null || true
        fi
      fi
      [ -n "$url" ] && ready="1"
    else
      rm -f "$PID_FILE" "$URL_FILE" "$META_FILE" 2>/dev/null || true
      pid=""
    fi
  fi

  print_common
  say "state=$state"
  say "ready=$ready"
  [ -n "$url" ] && say "url=$url"
  [ "$state" = "running" ] && say "pid=$pid"
  say "port=${port:-$PORT}"
  say "profile=${profile:-$PROFILE}"
  say "workspace=${workspace:-$HOME}"
  [ -n "$version" ] && say "version=$version"
  [ -n "$started" ] && say "started=$started"
  say "log=$SERVER_LOG"
}

do_stop() {
  [ $# -eq 0 ] || die "stop takes no arguments"
  ensure_dirs
  stop_owned_process
  print_common
  say "state=stopped"
  say "stopped=$STOPPED"
  log "stop complete: stopped=$STOPPED"
}

command="${1:-}"
[ $# -gt 0 ] && shift
case "$command" in
  prepare) do_prepare "$@" ;;
  check) do_check "$@" ;;
  start) do_start "$@" ;;
  status) do_status "$@" ;;
  stop) do_stop "$@" ;;
  version)
    say "helper_version=$HELPER_VERSION"
    ;;
  help|-h|--help)
    usage
    ;;
  *)
    usage >&2
    exit 2
    ;;
esac
