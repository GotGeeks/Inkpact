#!/usr/bin/env bash
# Decides which CI jobs a pull request needs, from the files it changes, and writes server, web and e2e (true or false)
# to $GITHUB_OUTPUT. Anything that is not clearly one area (a lockfile, a workflow, the root config) runs everything,
# and so does a push to main, unless the merge queue tested it (passed-in-queue.sh). Usage: changed-areas.sh <base sha> <head sha>
set -euo pipefail

base="${1:-}"
head="${2:-}"

server=false
web=false
e2e=false

if [[ -z "$base" || -z "$head" ]]; then
  server=true web=true e2e=true
else
  while IFS= read -r file; do
    case "$file" in
      docs/threat-model.md) server=true ;;    # The server tests check that what it names exists.
      docs/* | *.md | site/*) ;;              # The guides and the website: the docs job checks them, on every change.
      # The image is built, checked and scanned by its own workflow (image.yml). The server tests read these too: every
      # image and action is named by its content, and the compose file and the Unraid template match.
      Dockerfile | deploy/* | .github/workflows/image.yml) server=true ;;
      .dockerignore | .trivyignore) ;;
      web/screenshots/* | web/playwright.screenshots.config.ts) web=true ;; # Takes the screenshots; no test runs it.
      web/*) web=true e2e=true ;;
      server/sidecar/*) server=true web=true e2e=true ;; # The web job also checks the sidecar.
      server/*) server=true e2e=true ;;
      *) server=true web=true e2e=true ;;
    esac
    # A file that the threat model names, as the place or the test of one of its points: it must not go or be renamed unseen.
    if grep -qsF "](../$file)" docs/threat-model.md; then
      server=true
    fi
  done < <(git diff --name-only --no-renames "$base...$head") # A renamed file counts under its old name too.
fi

echo "Changed areas: server=$server web=$web e2e=$e2e"
{
  echo "server=$server"
  echo "web=$web"
  echo "e2e=$e2e"
} >> "${GITHUB_OUTPUT:-/dev/null}"
