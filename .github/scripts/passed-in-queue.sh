#!/usr/bin/env bash
# Says whether the merge queue already ran CI on this commit, and all of it passed: writes tested (true or false) to
# $GITHUB_OUTPUT. The queue merges the very commit it tested, so main would run the slow suites a second time on the same
# code. Without a clear yes from GitHub (no such run, one that failed or still runs, no answer) it says false, and main
# runs everything. Usage: passed-in-queue.sh <sha>, with GH_TOKEN (actions: read) and GITHUB_REPOSITORY set.
set -euo pipefail

sha="${1:-}"
if [[ ! "$sha" =~ ^[0-9a-f]{40}$ ]]; then
  echo "usage: $0 <full commit sha>" >&2
  exit 2
fi

tested=false
query="head_sha=$sha&event=merge_group&status=success&per_page=1"
if runs="$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?$query" --jq .total_count)"; then
  if [[ "$runs" =~ ^[1-9][0-9]*$ ]]; then
    tested=true
  fi
else
  echo "::warning::GitHub did not say whether the merge queue tested $sha: running everything"
fi

echo "Tested in the merge queue: $tested"
echo "tested=$tested" >> "${GITHUB_OUTPUT:-/dev/null}"
