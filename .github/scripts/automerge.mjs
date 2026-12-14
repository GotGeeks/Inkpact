// Decides whether a Dependabot pull request may be merged without the maintainer: only a patch or minor update of
// tooling whose whole effect the checks of a pull request test: web dev tooling (lint, types, Vitest, commitlint) and
// the server's test framework (xunit, the test SDK), which a Dependabot pull request runs the whole server suite with.
// A major waits: it may need changes to the config or the tests.
// Called by .github/workflows/auto-merge.yml with the outputs of dependabot/fetch-metadata.
import { appendFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

// The Dependabot groups of .github/dependabot.yml that hold only tooling, by fetch-metadata's ecosystem.
export const AUTOMERGE_GROUPS = {
  npm_and_yarn: ['web-lint', 'web-types', 'web-unit-tests', 'commitlint'],
  nuget: ['test-framework'],
};

// fetch-metadata gives a grouped pull request the largest update type of its dependencies.
const AUTOMERGE_UPDATE_TYPES = ['version-update:semver-patch', 'version-update:semver-minor'];

/**
 * @param meta {{ ecosystem: string, updateType: string, group: string }}
 *   ecosystem is fetch-metadata's `package-ecosystem` (npm_and_yarn, nuget, github_actions, ...),
 *   updateType its `update-type` (version-update:semver-patch, ...), group its `dependency-group`.
 */
export function shouldAutoMerge({ ecosystem, updateType, group }) {
  const groups = Object.hasOwn(AUTOMERGE_GROUPS, ecosystem) ? AUTOMERGE_GROUPS[ecosystem] : [];
  return AUTOMERGE_UPDATE_TYPES.includes(updateType) && groups.includes(group);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const merge = shouldAutoMerge({
    ecosystem: process.env.ECOSYSTEM ?? '',
    updateType: process.env.UPDATE_TYPE ?? '',
    group: process.env.GROUP ?? '',
  });
  console.log(merge ? 'Patch or minor of tooling: auto-merge.' : 'Not auto-merged: left for the maintainer.');
  if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `merge=${merge}\n`);
}
