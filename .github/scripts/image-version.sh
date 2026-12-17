#!/usr/bin/env bash
# What image.yml builds and publishes (run B.8), written to $GITHUB_OUTPUT (or printed without it):
#   version  the version stamped into the image: a release's x.y.z, or <manifest version>+edge.<short sha> for main
#   release  true for a release, and for a rebuild of one
#   tags     the tags to publish, one per line: x.y.z, x.y and latest for a release; edge and sha-<short sha> otherwise
#   publish  true when the images are pushed: a release, a push to main, or a manual run on main that asks for it
#   source   the git ref to build: the release's tag for a rebuild, empty for the commit the run is for
#   from     the image the upgrade test starts from: the newest release (latest), or edge while there is none
#   apt_refresh  the day (UTC), passed to the Dockerfile so its cached `apt-get upgrade` layer is run again once a day;
#            one value for the whole run, so the checked image and the published ones get the same packages
#
# Reads RELEASE (the release's version, empty otherwise), REBUILD (true for a manual run that rebuilds the newest
# release), EVENT (github.event_name), REF (github.ref), PUBLISH_INPUT (a manual run's choice), SHA (the commit) and IMAGE
# (ghcr.io/<owner>/<repository>, lower case).
set -euo pipefail

release="${RELEASE:-}"
rebuild="${REBUILD:-false}"
event="${EVENT:?Set EVENT}"
ref="${REF:?Set REF}"
sha="${SHA:?Set SHA}"
image="${IMAGE:?Set IMAGE}"
short="${sha:0:7}"
source=""

manifest="$(node -p "require('./.release-please-manifest.json')['.']")"
[[ "$manifest" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "::error::.release-please-manifest.json has no x.y.z for '.'"; exit 1; }

# A rebuild: the newest release (the manifest's version on main, the one latest points to) built again from its tag, so
# the Dockerfile's apt-get upgrade takes the security fixes Ubuntu published since. Same version, new digest.
if [[ "$rebuild" == true ]]; then
  [[ -z "$release" && "$event" == workflow_dispatch ]] || { echo "::error::Only a manual run rebuilds a release"; exit 1; }
  release="$manifest"
  source="v$manifest"
fi

if [[ -n "$release" ]]; then
  [[ "$release" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] \
    || { echo "::error::The release version '$release' is not x.y.z"; exit 1; }
  version="$release"
  tags="$image:$release"$'\n'"$image:${BASH_REMATCH[1]}.${BASH_REMATCH[2]}"$'\n'"$image:latest"
else
  version="$manifest+edge.$short"
  tags="$image:edge"$'\n'"$image:sha-$short"
fi

case "$event" in
  push) publish=true ;;
  workflow_dispatch) publish="${PUBLISH_INPUT:-false}" ;;
  *) publish=false ;;
esac
# A release (release.yml) always publishes. Otherwise main, and main only: a manual run on another branch builds and
# checks, and publishes nothing (its signature would name that branch, which the guide's cosign verify refuses).
if [[ -n "${RELEASE:-}" ]]; then
  publish=true
elif [[ "$publish" == true && "$ref" != refs/heads/main ]]; then
  echo "::notice::$ref is not main: built and checked, not published."
  publish=false
fi

# The newest release once there is one; its database is what a user upgrades from.
if docker manifest inspect "$image:latest" >/dev/null 2>&1; then
  from="$image:latest"
else
  from="$image:edge"
fi

out="${GITHUB_OUTPUT:-/dev/stdout}"
{
  echo "version=$version"
  if [[ -n "$release" ]]; then echo "release=true"; else echo "release=false"; fi
  echo "publish=$publish"
  echo "source=$source"
  echo "from=$from"
  echo "apt_refresh=$(date -u +%Y-%m-%d)"
  echo "tags<<TAGS"
  echo "$tags"
  echo "TAGS"
} >>"$out"
