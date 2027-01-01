#!/usr/bin/env node
// Decides which checks a change needs, from the files it touches: server, web and e2e. CI uses it for the jobs of a pull
// request and of the merge queue (ci.yml), and check-push.mjs for the checks before a push, so both follow one list.
// Anything that is not clearly one area (a lockfile, a workflow, the root config) runs everything, and so does a push to
// main, unless the merge queue tested it (passed-in-queue.sh).
//
// Usage: changed-areas.mjs <base sha> <head sha>. Writes server, web and e2e (true or false) to $GITHUB_OUTPUT.
import { spawnSync } from 'node:child_process';
import { appendFileSync, existsSync, readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const THREAT_MODEL = 'docs/threat-model.md';

/** The first rule that fits a file counts. */
const RULES = [
  [/^docs\/threat-model\.md$/, ['server']], // The server tests check that what it names exists.
  // The guides and the website: the docs job checks them, on every change.
  [/^(docs|site)\//, []],
  [/\.md$/, []],
  // The image is built, checked and scanned by its own workflow (image.yml). The server tests read these too: every image
  // and action is named by its content, and the compose file and the Unraid template match.
  [/^(Dockerfile$|deploy\/|\.github\/workflows\/image\.yml$)/, ['server']],
  [/^(\.dockerignore|\.trivyignore)$/, []],
  [/^web\/(screenshots\/|playwright\.screenshots\.config\.ts$)/, ['web']], // Takes the screenshots; no test runs it.
  [/^web\//, ['web', 'e2e']],
  [/^server\/sidecar\//, ['server', 'web', 'e2e']], // The web job also checks the sidecar.
  [/^server\//, ['server', 'e2e']],
  [/^/, ['server', 'web', 'e2e']],
];

/** Which areas these files touch. `threatModel` is the text of docs/threat-model.md. */
export function areasOf(files, threatModel = '') {
  const touched = new Set();
  for (const file of files) {
    for (const area of RULES.find(([pattern]) => pattern.test(file))[1]) touched.add(area);
    // A file that the threat model names, as the place or the test of one of its points: it must not go or be renamed unseen.
    if (threatModel.includes(`](../${file})`)) touched.add('server');
  }
  return { server: touched.has('server'), web: touched.has('web'), e2e: touched.has('e2e') };
}

/** The text of the threat model in the current folder, or nothing. */
export const readThreatModel = () => (existsSync(THREAT_MODEL) ? readFileSync(THREAT_MODEL, 'utf8') : '');

/** The lines a git command prints. -z and quotePath: a name with an accent comes through as it is. */
export function gitFiles(...args) {
  const result = spawnSync('git', ['-c', 'core.quotePath=false', ...args, '-z'], { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
  if (result.status !== 0) throw new Error(`git ${args.join(' ')}: ${result.stderr?.trim() || result.error}`);
  return result.stdout.split('\0').filter(Boolean);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [base, head] = process.argv.slice(2);
  const areas =
    base && head
      ? areasOf(gitFiles('diff', '--name-only', '--no-renames', `${base}...${head}`), readThreatModel()) // A renamed file counts under its old name too.
      : { server: true, web: true, e2e: true };
  const lines = Object.entries(areas).map(([area, needed]) => `${area}=${needed}`);
  console.log(`Changed areas: ${lines.join(' ')}`);
  if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, `${lines.join('\n')}\n`);
}
