#!/bin/sh
# Pinmeld's updater: installs new releases of Pinmeld when the server says to (Admin → Updates). Runs in its own
# container (docker:cli) with the Docker socket, started only with `docker compose --profile updates up -d`.
#
# Every few minutes it asks the server what to do (POST /api/updater/plan, with the key the server keeps in the volume
# they share). When the answer is "install=<version>", it:
#   1. has the server back up its database (POST /api/updater/backup),
#   2. pulls ghcr.io/.../pinmeld-server:<version> (the same image name the server runs, with the new version),
#   3. sets PINMELD_IMAGE to it in .env and runs `docker compose up -d` (the server and the crawler restart on it),
#   4. waits for the server to be healthy and on that version; if it isn't within a few minutes, puts the old image back
#      and starts that again,
#   5. tells the server how it went (POST /api/updater/result), which tells the administrators.
# It only ever touches this compose project's services that use PINMELD_IMAGE, and never itself.
set -u

SERVER="${PINMELD_URL:-http://server:8080}"
KEY_FILE="${PINMELD_UPDATER_KEY_FILE:-/updater-key/key}"
EVERY="${PINMELD_UPDATER_EVERY:-600}"
HEALTHY_WITHIN="${PINMELD_UPDATER_HEALTHY_WITHIN:-300}"

log() { echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) updater: $*"; }

# The compose project's folder as the host knows it (Docker resolves the compose file's relative paths there). It's
# mounted at /project; a link from the host's path to it lets compose run here with the host's paths unchanged.
self="$(hostname)"
project_dir="$(docker inspect -f '{{ index .Config.Labels "com.docker.compose.project.working_dir" }}' "$self" 2>/dev/null)"
if [ -z "$project_dir" ]; then
  log "can't find my compose project (run me with docker compose --profile updates)"
  exit 1
fi
if [ "$project_dir" != /project ] && [ ! -e "$project_dir" ]; then
  mkdir -p "$(dirname "$project_dir")" && ln -s /project "$project_dir"
fi
cd "$project_dir" || exit 1

until [ -s "$KEY_FILE" ]; do
  log "waiting for the server to make the updater's key"
  sleep 10
done
KEY="$(cat "$KEY_FILE")"

# POST to the server's updater API; prints the answer.
call() { # path [json]
  body="${2:-}"
  [ -n "$body" ] || body='{}'
  wget -q -O - -T 30 \
    --header "X-Pinmeld-Updater-Key: $KEY" --header "X-Pinmeld-Csrf: 1" --header "Content-Type: application/json" \
    --post-data "$body" "$SERVER$1"
}

# Characters that can't break the JSON the updater sends: quotes, backslashes and newlines go.
# shellcheck disable=SC1003 # deletes " and \, it doesn't escape a quote
plain() { printf '%s' "$1" | tr -d '"\\' | tr '\n\r\t' '   ' | cut -c1-900; }

server_image() {
  id="$(docker compose ps -q server 2>/dev/null | head -n1)"
  [ -n "$id" ] && docker inspect -f '{{ .Config.Image }}' "$id"
}

server_version() {
  wget -q -O - -T 10 "$SERVER/api/system/version" | sed -n 's/.*"version": *"\([^"+]*\).*/\1/p'
}

# What stops this install updating itself, if anything.
problem_with() { # image
  case "$1" in
    "") echo "The server's container isn't running." ;;
    *@sha256:*) echo "The server's image is pinned to one build (PINMELD_IMAGE=...@sha256:...). Use a version tag, such as ghcr.io/kanyes/pinmeld-server:0.6.0, to let the updater install releases." ;;
    */*) ;;
    *) echo "The server's image ($1) was built on this machine, so there's nothing to pull. Set PINMELD_IMAGE to the registry's image, such as ghcr.io/kanyes/pinmeld-server:0.6.0." ;;
  esac
}

# PINMELD_IMAGE=<image> in .env, replacing the line there or adding one.
set_image() { # image
  touch .env
  grep -v '^PINMELD_IMAGE=' .env > .env.updater.tmp || true
  echo "PINMELD_IMAGE=$1" >> .env.updater.tmp
  cat .env.updater.tmp > .env && rm -f .env.updater.tmp
}

healthy_on() { # version
  waited=0
  while [ "$waited" -lt "$HEALTHY_WITHIN" ]; do
    if wget -q -O /dev/null -T 5 "$SERVER/health/ready" && [ "$(server_version)" = "$1" ]; then
      return 0
    fi
    sleep 5
    waited=$((waited + 5))
  done
  return 1
}

report() { # from to ok message
  call /api/updater/result "{\"from\":\"$(plain "$1")\",\"to\":\"$(plain "$2")\",\"ok\":$3,\"message\":\"$(plain "$4")\"}" >/dev/null \
    || log "couldn't tell the server how it went"
}

install() { # current-image version
  old="$1"
  version="$2"
  # The same image name with the new version as its tag (a registry's port isn't a tag).
  tag="${old##*:}"
  case "$tag" in
    */*) repo="$old" ;;
    *) repo="${old%:*}" ;;
  esac
  new="$repo:$version"
  from="$(server_version)"
  log "installing $version ($new) over ${from:-?} ($old)"

  if ! call /api/updater/backup >/dev/null; then
    report "$from" "$version" false "The database couldn't be backed up, so nothing was changed."
    return
  fi
  if ! pulled="$(docker pull "$new" 2>&1)"; then
    report "$from" "$version" false "Couldn't pull $new: $(echo "$pulled" | tail -n1)"
    return
  fi

  set_image "$new"
  if docker compose up -d >/dev/null 2>&1 && healthy_on "$version"; then
    log "now on $version"
    report "$from" "$version" true "Installed $new."
    return
  fi

  log "$version didn't start properly; going back to $old"
  set_image "$old"
  docker compose up -d >/dev/null 2>&1
  healthy_on "$from" || log "the old version isn't healthy either; check docker compose logs server"
  report "$from" "$version" false "$version didn't become healthy within $HEALTHY_WITHIN seconds, so $old is running again. See docker compose logs server."
}

log "watching $project_dir every ${EVERY}s"
while true; do
  image="$(server_image)"
  problem="$(problem_with "$image")"
  plan="$(call /api/updater/plan "{\"image\":\"$(plain "$image")\",\"problem\":\"$(plain "$problem")\"}" 2>/dev/null)"
  case "$plan" in
    install=*) install "$image" "${plan#install=}" ;;
    wait*) ;;
    *) log "the server didn't answer (it may be restarting)" ;;
  esac
  sleep "$EVERY"
done
