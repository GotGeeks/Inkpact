#!/usr/bin/env bash
# Prints the `dotnet test --filter` of one shard of the server tests, which CI runs as parallel jobs (ci.yml, server-tests).
# Usage: server-test-filter.sh <shard>/<shards>, such as 1/5.
#
# Each shard but the last is a list of test namespaces; the last is every test outside those lists, so a test in a new
# namespace still runs and no test runs twice. The lists are balanced by the time each namespace's test classes took in
# one run, from a class's first test starting to its last one ending, so the fixtures and the waits for Postgres count
# too (the tests' own durations leave those out, and a balance by them left the last shard with half the work). Each job
# also spends about a minute on the build, whatever its share. Move a namespace, or give a large one a shard, when a
# shard's job takes clearly longer than the others: every new namespace lands in the last shard, which had grown to 1,750
# of the 3,900 tests and 11 to 19 minutes (7 with 1,430 tests: a process slows down out of proportion as it runs more).
# The timing tests (Category=Slow, in Export, Import, Pages and Search) run at the end of their shard, alone.
set -euo pipefail

shards=(
  "Import Crdt Account"
  "Auth Search Security Logging"
  "History Sync Attachments Compaction"
  "Pages Permissions"
)
count=$((${#shards[@]} + 1))

if [[ ! "${1:-}" =~ ^([0-9]+)/([0-9]+)$ ]]; then
  echo "usage: $0 <shard>/<shards>" >&2
  exit 2
fi
shard="${BASH_REMATCH[1]}"
if [[ "${BASH_REMATCH[2]}" != "$count" ]]; then
  echo "$0 splits the tests into $count shards, not ${BASH_REMATCH[2]}: give ci.yml's server-tests matrix $count entries" >&2
  exit 2
fi
if ((shard < 1 || shard > count)); then
  echo "$0: shard $shard does not exist, there are $count" >&2
  exit 2
fi

# The trailing dot keeps Inkpact.Api.Tests.Auth from matching a namespace such as Inkpact.Api.Tests.AuthTokens.
filter=""
if ((shard < count)); then
  for namespace in ${shards[shard - 1]}; do
    filter+="${filter:+|}FullyQualifiedName~Inkpact.Api.Tests.$namespace."
  done
else
  for list in "${shards[@]}"; do
    for namespace in $list; do
      filter+="${filter:+&}FullyQualifiedName!~Inkpact.Api.Tests.$namespace."
    done
  done
fi
echo "$filter"
