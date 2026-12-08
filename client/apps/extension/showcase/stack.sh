#!/usr/bin/env bash
# The local Pinmeld the showcase video records against, on ports of its own so it never touches a dev setup:
#   Dex (sign-in) on 5557, the Pinmeld server (with the web app) on 5058, the practice site on 5181.
# Usage: stack.sh up | down. "up" starts from an empty database every time.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../../.." && pwd)"
WORK="$HERE/../showcase-work"
EXTENSION_ID="ijoiodhgbgfnjaogjhnbfibnagjcbhjg" # fixed by the manifest's key

down() {
  docker rm -f pinmeld-showcase-dex >/dev/null 2>&1 || true
  for name in server site; do
    if [[ -f "$WORK/$name.pid" ]]; then
      # Started with setsid: its process group holds dotnet or vite and their children.
      kill -TERM -- "-$(cat "$WORK/$name.pid")" 2>/dev/null || true
      rm -f "$WORK/$name.pid"
    fi
  done
}

wait_for() { # url, name, log
  for _ in $(seq 1 120); do
    curl -sf -o /dev/null "$1" && return 0
    sleep 1
  done
  echo "$2 didn't start; see $3" >&2
  tail -20 "$3" >&2
  exit 1
}

up() {
  down
  mkdir -p "$WORK"
  rm -f "$WORK"/pinmeld.db*

  docker run -d --name pinmeld-showcase-dex -p 127.0.0.1:5557:5556 \
    -v "$HERE/dex.yaml:/etc/dex/config.yaml:ro" ghcr.io/dexidp/dex:v2.46.1 dex serve /etc/dex/config.yaml >/dev/null

  # The web app, served by the server from its wwwroot.
  (cd "$ROOT/client/apps/viewer" && pnpm build >"$WORK/viewer-build.log" 2>&1)

  env \
    ASPNETCORE_ENVIRONMENT=Development \
    ASPNETCORE_URLS=http://localhost:5058 \
    "ConnectionStrings__Database=Data Source=$WORK/pinmeld.db" \
    Pinmeld__PublicUrl=http://localhost:5058 \
    Pinmeld__Auth__AllowInsecureHttp=true \
    Pinmeld__Auth__Oidc__0__Id=dex \
    Pinmeld__Auth__Oidc__0__DisplayName=Dex \
    Pinmeld__Auth__Oidc__0__Authority=http://localhost:5557/dex \
    Pinmeld__Auth__Oidc__0__ClientId=pinmeld \
    Pinmeld__Auth__Oidc__0__ClientSecret=showcase-client-secret \
    "Pinmeld__Auth__Oidc__0__Scopes=openid email profile" \
    Pinmeld__Auth__BootstrapAdmins=maya@pinmeld.test \
    Pinmeld__Auth__AuthRequestsPerMinute=1000 \
    "Pinmeld__Auth__ExtensionRedirectUris=https://$EXTENSION_ID.chromiumapp.org/" \
    "Pinmeld__SiteMaps__DevCrawlerAllow=localhost:5181,127.0.0.1:5181" \
    setsid dotnet run --project "$ROOT/server/src/Pinmeld.Api" --no-launch-profile >"$WORK/server.log" 2>&1 &
  echo $! >"$WORK/server.pid"

  (cd "$ROOT/client/apps/site" && setsid pnpm exec vite --port 5181 --strictPort >"$WORK/site.log" 2>&1) &
  echo $! >"$WORK/site.pid"

  wait_for http://localhost:5557/dex/.well-known/openid-configuration Dex /dev/null
  wait_for http://localhost:5058/health/ready "The Pinmeld server" "$WORK/server.log"
  wait_for http://localhost:5181/try/shop/ "The practice site" "$WORK/site.log"
  echo "Showcase stack is up: server http://localhost:5058, practice shop http://localhost:5181/try/shop/"
}

case "${1:-}" in
  up) up ;;
  down) down ;;
  *) echo "usage: $0 up|down" >&2; exit 2 ;;
esac
