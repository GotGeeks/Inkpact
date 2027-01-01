#!/usr/bin/env bash
# Starts the demo as docs/guides/demo.md says, and checks what someone who tries it finds: the notes are there, and both people
# can sign in with what the sign-in page says. Run by .github/workflows/image.yml on the image it built, and by hand:
#   INKPACT_IMAGE=inkpact:local deploy/test-demo.sh
# Needs Docker with Compose, curl and node.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
export COMPOSE_PROJECT_NAME="inkpact-demo-test-$$"
export INKPACT_IMAGE="${INKPACT_IMAGE:?Set INKPACT_IMAGE to the image to test}"
export INKPACT_PORT="${INKPACT_TEST_PORT:-18081}"
base="http://127.0.0.1:$INKPACT_PORT"

compose() { docker compose -f "$here/docker-compose.demo.yml" "$@"; }

cleanup() {
  status=$?
  if [[ $status != 0 ]]; then
    echo "--- the logs ---" >&2
    compose logs --tail 60 app fill >&2 || true
  fi
  compose down -v --remove-orphans >/dev/null 2>&1 || true
  rm -rf "$work"
  exit "$status"
}
trap cleanup EXIT

# What a JavaScript expression makes of the JSON on standard input, called `v`.
json() { node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>console.log(new Function("v","return "+process.argv[1])(JSON.parse(s))))' "$1"; }

expect() {
  [[ "$2" == "$3" ]] || { echo "$1: expected '$3', got '$2'" >&2; return 1; }
  echo "ok: $1"
}

echo "== Start the demo"
compose up -d
expect "the notes went in" "$(docker wait "$(compose ps -aq fill)")" 0

state="$(curl -fsS "$base/api/auth/state")"
expect "the sign-in page can offer the accounts" "$(json 'v.demo.ready && !v.setupRequired' <<<"$state")" true

for person in 0 1; do
  jar="$work/$person"
  token="$(curl -fsS -b "$jar" -c "$jar" "$base/api/auth/state" | json v.csrfToken)"
  login="$(json "JSON.stringify({ email: v.demo.accounts[$person].email, password: v.demo.password })" <<<"$state")"
  curl -fsS -b "$jar" -c "$jar" -X POST "$base/api/auth/login" -H "X-CSRF-Token: $token" -H 'Content-Type: application/json' -d "$login"
  workspace="$(curl -fsS -b "$jar" "$base/api/workspaces" | json 'v.find((w) => w.name === "Home").id')"
  pages="$(curl -fsS -b "$jar" "$base/api/workspaces/$workspace/pages" | json 'v.pages.some((p) => p.title === "What to try") && v.pages.length > 15')"
  expect "person $((person + 1)) is in and sees the notes" "$pages" true
done

echo "== Fill it again"
compose run --rm -T fill | tee "$work/again"
grep -q 'filled already' "$work/again"

echo "== Stop it"
compose down >/dev/null 2>&1
expect "nothing is left on the disk" "$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME" | wc -l | tr -d ' ')" 0
