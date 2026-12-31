#!/usr/bin/env bash
# Opens the pull request that moves pnpm to a new version, or moves the open one along to it. There is one at a time, on
# a branch that belongs to this script. A version that already had a pull request is left alone, so closing one declines
# that version and the next release is proposed again.
#
# Usage: propose-pnpm.sh <old version> <new version> <the new pnpm-lock.yaml>, in a checkout of main that may push, with
# GH_TOKEN, SLUG (the App's name) and GITHUB_REPOSITORY set. Used by .github/workflows/pnpm.yml.
set -euo pipefail

old="${1:-}"
new="${2:-}"
lockfile="${3:-}"
branch=deps/pnpm

# They come from a job that ran the new pnpm: nothing but two versions gets into the commands below.
version='^[0-9]+\.[0-9]+\.[0-9]+$'
if [[ ! "$old" =~ $version || ! "$new" =~ $version || ! -f "$lockfile" ]]; then
  echo "usage: $0 <old version> <new version> <pnpm-lock.yaml>" >&2
  exit 2
fi

title="build(deps): bump pnpm from $old to $new"
body="Moves pnpm from $old to [$new](https://github.com/pnpm/pnpm/releases/tag/v$new) in \`packageManager\` and the lockfile. \
Developers' machines, CI and the Docker image all take the version from there.

Made by \`.github/workflows/pnpm.yml\`. Close this pull request to skip this version."

# This repository's own branch only: a fork can have a branch of the same name. State, number and title per line.
known="$(gh pr list --repo "$GITHUB_REPOSITORY" --head "$branch" --state all --limit 200 \
  --json state,number,title,isCrossRepository \
  --jq '.[] | select(.isCrossRepository | not) | "\(.state) \(.number) \(.title)"')"
if grep -qE " to ${new//./\\.}$" <<<"$known"; then
  echo "::notice::pnpm $new already has a pull request, open or closed."
  exit 0
fi
open="$(sed -nE 's/^OPEN ([0-9]+) .*/\1/p' <<<"$known" | head -n 1)"

sed -i -E "s/^( *\"packageManager\": \"pnpm@)${old//./\\.}\"/\1$new\"/" package.json
grep -qF "\"pnpm@$new\"" package.json || { echo "::error::package.json does not pin pnpm $old"; exit 1; }
cp "$lockfile" pnpm-lock.yaml

# As the App's bot, signed off by it, which the commits job checks.
bot="${SLUG}[bot]"
id="$(gh api "/users/${bot}" --jq .id)"
git config user.name "$bot"
git config user.email "${id}+${bot}@users.noreply.github.com"
git switch -q -C "$branch"
git add package.json pnpm-lock.yaml
git commit -q -s -m "$title"
git push --force origin "$branch"

if [[ -n "$open" ]]; then
  gh api --method PATCH "repos/$GITHUB_REPOSITORY/pulls/$open" -f "title=$title" -f "body=$body" --jq .html_url
else
  gh pr create --repo "$GITHUB_REPOSITORY" --base main --head "$branch" --title "$title" --body "$body" --label dependencies
fi
