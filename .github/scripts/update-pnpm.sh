#!/usr/bin/env bash
# Moves the pnpm version that package.json pins (packageManager) to the newest release of the same major that is at least
# 3 days old, as long as Dependabot waits, and brings the lockfile along. pnpm looks the version up itself.
#
# Writes changed (true or false), and old and new when it changed, to $GITHUB_OUTPUT. Run it in the root of the
# repository, with the pinned pnpm on the PATH. Used by .github/workflows/pnpm.yml.
set -euo pipefail

cooldown_minutes=4320

pinned() {
  sed -nE 's/^ *"packageManager": "pnpm@([0-9]+\.[0-9]+\.[0-9]+)",?$/\1/p' package.json
}

old="$(pinned)"
if [[ -z "$old" ]]; then
  echo "::error::package.json pins no exact pnpm version in packageManager"
  exit 1
fi
major="${old%%.*}"

before="$(mktemp -d)"
trap 'rm -rf "$before"' EXIT
cp package.json pnpm-lock.yaml "$before/"

pnpm update --workspace-root "pnpm@$major" "--config.minimum-release-age=$cooldown_minutes"
new="$(pinned)"
if [[ -z "$new" || "${new%%.*}" != "$major" ]]; then
  echo "::error::pnpm changed its own version from $old to '$new', which is not a version of pnpm $major"
  exit 1
fi

# A major can change the settings and the lockfile, so it is moved by hand. Say so where someone looks.
latest="$(pnpm view pnpm version || true)"
if [[ "$latest" =~ ^([0-9]+)\. ]] && ((BASH_REMATCH[1] > major)); then
  echo "::warning::pnpm $latest is out. This only follows pnpm $major: a new major is moved by hand."
fi

# Older than the pin happens too: the pinned version was moved by hand while it was younger than 3 days.
if [[ "$(printf '%s\n' "$old" "$new" | sort -V | tail -n 1)" == "$old" ]]; then
  cp "$before/package.json" "$before/pnpm-lock.yaml" .
  echo "pnpm $old is up to date"
  echo "changed=false" >>"${GITHUB_OUTPUT:-/dev/null}"
  exit 0
fi

# Now the new pnpm runs (it switches to the pinned version by itself) and writes the lockfile as it wants it.
pnpm install --lockfile-only --no-frozen-lockfile

echo "pnpm $old -> $new"
{
  echo "changed=true"
  echo "old=$old"
  echo "new=$new"
} >>"${GITHUB_OUTPUT:-/dev/null}"
