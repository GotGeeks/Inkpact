#!/usr/bin/env node
// The checks before a push (`pnpm check:push`): only what the change touches, next to each other where that is safe.
// The merge queue runs everything the change touches, so this is for finding most mistakes fast, not for proving there
// are none.
//
// Usage: pnpm check:push [--base <ref>] [--dry-run]
//   --base <ref>  what to compare with, origin/main when left out. For a fix after a review: origin/<your branch>.
//   --dry-run     says what would run.
//
// Compared are the files as they are now, so what is not committed yet counts too.
import { spawn, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { availableParallelism } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';
import { areasOf, gitFiles, readThreatModel } from './changed-areas.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const API = 'server/src/Inkpact.Api';
const TESTS = 'server/tests/Inkpact.Api.Tests';

/** Server tests that guard the whole server, whatever the change: headers, log lines, the threat model, the test app itself. */
const ALWAYS = ['Deploy', 'Logging', 'Security', 'Testing'];

/** Which areas of the server (the folders of Inkpact.Api) use each area, by their `using` lines. */
export function usersOf(sources) {
  const users = new Map();
  for (const { area, text } of sources) {
    for (const [, used] of text.matchAll(/\bInkpact\.Api\.(\w+)/g)) {
      if (used !== area) users.set(used, (users.get(used) ?? new Set()).add(area));
    }
  }
  return users;
}

/**
 * The server test folders a change needs: those of the areas it touches and of the areas that use them, or 'all' when it
 * touches what everything rests on (the database, Program.cs, the sidecar, the tests' own tools, a package). `users` is
 * what usersOf says, `folders` the test folders there are.
 */
export function serverTests(files, users, folders) {
  const needed = new Set();
  for (const file of files) {
    if (!file.startsWith('server/')) {
      // A file that every part rests on, such as the lockfile. Any other file here is one that a test of ALWAYS reads.
      const { server, web } = areasOf([file]);
      if (server && web) return 'all';
      continue;
    }
    const source = file.match(/^server\/src\/Inkpact\.Api\/(\w+)\/.+\.cs$/)?.[1];
    const tests = file.match(/^server\/tests\/Inkpact\.Api\.Tests\/(\w+)\/.+\.cs$/)?.[1];
    if (source && folders.includes(source)) {
      for (const area of [source, ...(users.get(source) ?? [])]) {
        // An area without tests of its own is tested through others, and which ones is not known here.
        if (!folders.includes(area)) return 'all';
        needed.add(area);
      }
    } else if (tests && tests !== 'Testing' && tests !== 'Fixtures') {
      // A folder that is gone has no tests left to run.
      if (folders.includes(tests)) needed.add(tests);
    } else {
      return 'all';
    }
  }
  return [...new Set([...needed, ...ALWAYS.filter((area) => folders.includes(area))])].sort();
}

/** The filter for `dotnet test`. The timing tests stay out: they only mean something on a quiet machine. */
export function serverFilter(tests) {
  const quick = 'Category!=Slow';
  if (tests === 'all') return quick;
  return `(${tests.map((area) => `FullyQualifiedName~Inkpact.Api.Tests.${area}`).join('|')})&${quick}`;
}

/**
 * Where ESLint keeps its cache. ESLint remembers the result of a file as long as that file is the same, but whether a
 * translation key exists depends on the locales: each state of those gets a cache of its own.
 */
export function lintCache(locales) {
  const hash = createHash('sha256');
  for (const text of locales) hash.update(text).update('\0');
  return `node_modules/.cache/eslint/${hash.digest('hex').slice(0, 16)}`;
}

const readFolders = (path) =>
  readdirSync(join(root, path), { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);

const readSources = () =>
  readFolders(API).flatMap((area) =>
    readdirSync(join(root, API, area), { recursive: true })
      .filter((file) => file.endsWith('.cs'))
      .map((file) => ({ area, text: readFileSync(join(root, API, area, file), 'utf8') })),
  );

/** What runs, in stages: the steps of one stage run next to each other. */
function plan(files) {
  const areas = areasOf(files, readThreatModel());
  const step = (name, command, cwd = '.') => ({ name, command, cwd });
  const locales = ['en', 'nl'].map((language) => readFileSync(join(root, `web/src/locales/${language}.json`), 'utf8'));
  // The sidecar's own files, and what every part rests on (the lockfile, a workflow).
  const sidecar = files.some((file) => !file.startsWith('web/') && areasOf([file]).web);
  const stages = [[step('guides', 'pnpm docs:check')], [], [], []];

  if (areas.web) {
    const cached = `--cache --cache-strategy content`;
    stages[0].push(
      step('web: eslint', `pnpm exec eslint . ${cached} --cache-location ${lintCache(locales)} --ignore-pattern src/locales`, 'web'),
      // Never from the cache: whether a key is still used depends on every other file.
      step('web: eslint, locales', 'pnpm exec eslint src/locales', 'web'),
      step('web: prettier', `pnpm exec prettier --check . ${cached}`, 'web'),
      step('web: types', 'pnpm exec vue-tsc --noEmit --incremental --tsBuildInfoFile node_modules/.cache/check.tsbuildinfo', 'web'),
    );
    stages[1].push(step('web: unit tests', 'pnpm test', 'web'));
  }
  if (sidecar) {
    stages[0].push(
      step('sidecar: prettier', 'pnpm lint', 'server/sidecar'),
      step('sidecar: types', 'pnpm typecheck', 'server/sidecar'),
    );
    // Alone: some of these have a limit of five seconds, which they pass when the other suites take every core.
    stages[2].push(step('sidecar: unit tests', 'pnpm test', 'server/sidecar'));
  }
  if (areas.server) {
    const tests = serverTests(files, usersOf(readSources()), readFolders(TESTS));
    const sources = files.filter((file) => file.endsWith('.cs') && existsSync(join(root, file)));
    // A few files are checked in half the time. With many, or when a rule or a package changed, the whole server is.
    const narrow = sources.length > 0 && sources.length <= 100 && sources.every((file) => /^[\w./-]+$/.test(file)) && !files.some((file) => /\.(csproj|props|targets|editorconfig)$|global\.json$/.test(file));
    stages[0].push(step('server: build', 'dotnet build server'));
    if (narrow || tests === 'all') {
      const include = narrow ? ` --include ${sources.join(' ')}` : '';
      stages[1].push(step('server: format', `dotnet format server --verify-no-changes --no-restore${include}`));
    }
    stages[3].push(
      step(`server: tests (${tests === 'all' ? 'all' : tests.join(', ')})`, `dotnet test server --no-build --filter "${serverFilter(tests)}"`),
    );
  }
  return { areas, stages: stages.filter((stage) => stage.length > 0) };
}

const seconds = (since) => `${((performance.now() - since) / 1000).toFixed(0)} s`;

/** Runs a step and says how it went. Its output goes to a file, and to the screen when it failed. */
function run({ name, command, cwd }, logs) {
  const start = performance.now();
  return new Promise((done) => {
    // Through the shell: pnpm is a .cmd file on Windows.
    const child = spawn(command, { cwd: join(root, cwd), shell: true, stdio: ['ignore', 'pipe', 'pipe'] });
    const output = [];
    child.stdout.on('data', (data) => output.push(data));
    child.stderr.on('data', (data) => output.push(data));
    child.on('error', (error) => output.push(Buffer.from(String(error))));
    child.on('close', (code) => {
      const text = Buffer.concat(output).toString();
      const log = join(logs, `${name.replace(/ \(.*/, '').replace(/\W+/g, '-')}.log`);
      writeFileSync(log, text);
      // A filter that fits nothing is a mistake here, and dotnet test calls it a success.
      const passed = code === 0 && !text.includes('No test matches the given testcase filter');
      console.log(`${passed ? 'ok    ' : 'FAILED'} ${name}, ${seconds(start)}`);
      if (!passed) console.log(`${text.split('\n').slice(-60).join('\n')}\nAll of it: ${log}`);
      done(passed);
    });
  });
}

async function main() {
  const { values } = parseArgs({ options: { base: { type: 'string', default: 'origin/main' }, 'dry-run': { type: 'boolean' } } });
  process.chdir(root);
  const mergeBase = spawnSync('git', ['merge-base', values.base, 'HEAD'], { encoding: 'utf8' });
  if (mergeBase.status !== 0) throw new Error(`No common commit with ${values.base}: ${mergeBase.stderr.trim()}`);
  const files = [
    ...new Set([
      ...gitFiles('diff', '--name-only', '--no-renames', mergeBase.stdout.trim()),
      ...gitFiles('ls-files', '--others', '--exclude-standard'),
    ]),
  ];
  const { areas, stages } = plan(files);
  console.log(`${files.length} files changed since ${values.base}`);
  if (values['dry-run']) {
    for (const [index, stage] of stages.entries()) for (const { name, command } of stage) console.log(`${index + 1}. ${name}: ${command}`);
    return;
  }
  const logs = join(root, '.llm-tmp/check-push');
  mkdirSync(logs, { recursive: true });
  const start = performance.now();
  for (const stage of stages) {
    // On a small machine one after another. A stage that failed ends the run: the next ones take longest.
    const results = [];
    if (availableParallelism() < 8) for (const step of stage) results.push(await run(step, logs));
    else results.push(...(await Promise.all(stage.map((step) => run(step, logs)))));
    if (results.includes(false)) {
      process.exitCode = 1;
      break;
    }
  }
  console.log(`${process.exitCode ? 'Failed' : 'Passed'} in ${seconds(start)}.`);
  if (!process.exitCode && areas.e2e) console.log('Not run: Playwright. Run the spec of a screen you changed: pnpm --filter web e2e e2e/<name>.spec.ts --project=desktop');
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
