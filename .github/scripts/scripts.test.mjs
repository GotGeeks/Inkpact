// Tests of the CI scripts: `node --test .github/scripts`. No dependency.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { shouldAutoMerge } from './automerge.mjs';
import { findViolations, isAllowed, parseDotnetPackages, parseNuspecLicense, parsePnpmLicenses } from './check-licenses.mjs';
import { findVulnerabilities } from './nuget-audit.mjs';

const allowed = ['MIT', 'Apache-2.0', 'MPL-2.0', 'ISC'];
const policy = {
  allowed,
  packages: { 'nuget:xunit.abstractions': { license: 'Apache-2.0', reason: 'licence URL only' } },
};

test('licence: an allowed licence passes, an unknown one fails', () => {
  assert.equal(isAllowed('MIT', allowed), true);
  assert.equal(isAllowed('GPL-2.0-only', allowed), false);
  assert.equal(isAllowed('SSPL-1.0', allowed), false);
});

test('licence: OR passes when one side does, AND when both do', () => {
  assert.equal(isAllowed('(MPL-2.0 OR Apache-2.0)', allowed), true);
  assert.equal(isAllowed('GPL-2.0-only OR MIT', allowed), true);
  assert.equal(isAllowed('GPL-2.0-only OR BUSL-1.1', allowed), false);
  assert.equal(isAllowed('MIT AND ISC', allowed), true);
  assert.equal(isAllowed('MIT AND GPL-2.0-only', allowed), false);
  assert.equal(isAllowed('MIT AND (GPL-2.0-only OR ISC)', allowed), true);
});

test('licence: an exception, a missing licence and a broken expression fail', () => {
  assert.equal(isAllowed('MIT WITH Classpath-exception-2.0', allowed), false);
  assert.equal(isAllowed('', allowed), false);
  assert.equal(isAllowed(null, allowed), false);
  assert.equal(isAllowed('(MIT', allowed), false);
  assert.equal(isAllowed('MIT OR', allowed), false);
});

test('licence: a per-package entry stands in for a missing licence', () => {
  const packages = [
    { source: 'nuget', name: 'xunit.abstractions', version: '2.0.3', license: null },
    { source: 'nuget', name: 'other', version: '1.0.0', license: null },
  ];
  const violations = findViolations(packages, policy);
  assert.equal(violations.length, 1);
  assert.equal(violations[0].name, 'other');
  assert.match(violations[0].reason, /no licence/);
});

test('licence: a disallowed licence is reported with the package, version and licence', () => {
  const [v] = findViolations([{ source: 'npm', name: 'evil', version: '2.1.0', license: 'BUSL-1.1' }], policy);
  assert.equal(v.name, 'evil');
  assert.equal(v.version, '2.1.0');
  assert.equal(v.license, 'BUSL-1.1');
});

test('licence: pnpm output is flattened, "Unknown" counts as missing', () => {
  const parsed = parsePnpmLicenses({
    MIT: [{ name: 'a', versions: ['1.0.0', '2.0.0'] }],
    Unknown: [{ name: 'b', versions: ['3.0.0'] }],
  });
  assert.deepEqual(
    parsed.map((p) => [p.name, p.version, p.license]),
    [
      ['a', '1.0.0', 'MIT'],
      ['a', '2.0.0', 'MIT'],
      ['b', '3.0.0', null],
    ],
  );
});

test('licence: a nuspec gives an expression, but a bare URL gives nothing', () => {
  assert.equal(parseNuspecLicense('<package><metadata><license type="expression">MIT</license></metadata></package>'), 'MIT');
  assert.equal(parseNuspecLicense('<package><metadata><licenseUrl>https://example.com/l</licenseUrl></metadata></package>'), null);
});

test('licence: dotnet packages are de-duplicated across projects and frameworks', () => {
  const pkg = { id: 'Shouldly', resolvedVersion: '4.3.0' };
  const framework = { topLevelPackages: [pkg], transitivePackages: [{ id: 'X', resolvedVersion: '1.0.0' }] };
  const parsed = parseDotnetPackages({ projects: [{ frameworks: [framework] }, { frameworks: [framework] }] });
  assert.equal(parsed.length, 2);
});

const project = (path, severity) => ({
  path,
  frameworks: [
    {
      topLevelPackages: [
        { id: 'Some.Package', resolvedVersion: '1.0.0', vulnerabilities: [{ severity, advisoryurl: 'https://github.com/advisories/x' }] },
      ],
    },
  ],
});

test('nuget: a moderate advisory in the test project passes', () => {
  assert.deepEqual(findVulnerabilities({ projects: [project('C:/r/server/tests/Inkpact.Api.Tests/Inkpact.Api.Tests.csproj', 'Moderate')] }), []);
});

test('nuget: a moderate advisory in Inkpact.Api fails', () => {
  const found = findVulnerabilities({ projects: [project('C:/r/server/src/Inkpact.Api/Inkpact.Api.csproj', 'Moderate')] });
  assert.equal(found.length, 1);
  assert.equal(found[0].project, 'Inkpact.Api');
  assert.equal(found[0].package, 'Some.Package');
});

test('nuget: a low advisory passes everywhere, a high one fails in the test project too', () => {
  assert.deepEqual(findVulnerabilities({ projects: [project('C:/r/server/src/Inkpact.Data/Inkpact.Data.csproj', 'Low')] }), []);
  assert.equal(findVulnerabilities({ projects: [project('C:\\r\\server\\tests\\Inkpact.Api.Tests\\Inkpact.Api.Tests.csproj', 'High')] }).length, 1);
});

test('nuget: an unknown severity counts as the worst', () => {
  assert.equal(findVulnerabilities({ projects: [project('C:/r/server/tests/T.Tests/T.Tests.csproj', 'Strange')] }).length, 1);
});

const npm = 'npm_and_yarn';
const patch = 'version-update:semver-patch';
const minor = 'version-update:semver-minor';

test('automerge: a patch or a minor in each tooling group merges', () => {
  for (const group of ['web-lint', 'web-types', 'web-unit-tests', 'commitlint']) {
    assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: patch, group }), true, group);
    assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: minor, group }), true, group);
  }
});

test('automerge: yjs, playwright and other groups wait, also for a patch or a minor', () => {
  for (const group of ['yjs', 'tiptap', 'vue', 'vite', 'playwright', '']) {
    assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: patch, group }), false, group);
    assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: minor, group }), false, group);
  }
});

test('automerge: a major or an unknown update type in a tooling group waits', () => {
  assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: 'version-update:semver-major', group: 'web-lint' }), false);
  assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: '', group: 'web-lint' }), false);
});

test('automerge: a patch or a minor of the server test framework merges, its major waits', () => {
  assert.equal(shouldAutoMerge({ ecosystem: 'nuget', updateType: patch, group: 'test-framework' }), true);
  assert.equal(shouldAutoMerge({ ecosystem: 'nuget', updateType: minor, group: 'test-framework' }), true);
  assert.equal(shouldAutoMerge({ ecosystem: 'nuget', updateType: 'version-update:semver-major', group: 'test-framework' }), false);
});

test('automerge: other NuGet groups and ungrouped packages wait', () => {
  for (const group of ['dotnet-platform', 'test-libraries', '']) {
    assert.equal(shouldAutoMerge({ ecosystem: 'nuget', updateType: patch, group }), false, group);
  }
});

test('automerge: a group only merges in its own ecosystem', () => {
  assert.equal(shouldAutoMerge({ ecosystem: 'nuget', updateType: patch, group: 'web-lint' }), false);
  assert.equal(shouldAutoMerge({ ecosystem: npm, updateType: patch, group: 'test-framework' }), false);
  assert.equal(shouldAutoMerge({ ecosystem: 'constructor', updateType: patch, group: 'web-lint' }), false);
  assert.equal(shouldAutoMerge({ ecosystem: '', updateType: patch, group: 'web-lint' }), false);
});

test('automerge: GitHub Actions wait, they run with the repository token', () => {
  for (const group of ['actions', 'docker-actions', 'codeql-action', 'web-lint', 'test-framework']) {
    assert.equal(shouldAutoMerge({ ecosystem: 'github_actions', updateType: patch, group }), false, group);
  }
});

// ---- the shell scripts (run B.8), run as CI runs them: bash, in a throwaway repository or with a fake docker ----------

const scripts = dirname(fileURLToPath(import.meta.url));
const root = join(scripts, '..', '..');
const sh = (args, options) => spawnSync('bash', args, { encoding: 'utf8', ...options });

/** A repository with one commit per entry: its author, and whether it is signed off. Returns the base and head. */
function repository(commits) {
  const dir = mkdtempSync(join(tmpdir(), 'inkpact-dco-'));
  const git = (...args) => {
    const result = spawnSync('git', args, { cwd: dir, encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  };
  git('init', '-q');
  git('-c', 'user.name=Base', '-c', 'user.email=base@example.com', 'commit', '-q', '--allow-empty', '-m', 'chore: base', '-s');
  const base = git('rev-parse', 'HEAD');
  for (const [i, { name, email, signed }] of commits.entries()) {
    git('-c', `user.name=${name}`, '-c', `user.email=${email}`, 'commit', '-q', '--allow-empty', '-m', `chore: ${i}`, ...(signed ? ['-s'] : []));
  }
  return { dir, base, head: git('rev-parse', 'HEAD') };
}

const bot = 'inkpact-release[bot]';
const botCommit = { name: bot, email: `123+${bot}@users.noreply.github.com`, signed: false };
const person = (signed) => ({ name: 'Jos', email: 'jos@example.com', signed });

function dco(commits, botAuthor = '') {
  const { dir, base, head } = repository(commits);
  try {
    return sh([join(scripts, 'check-dco.sh'), base, head], { cwd: dir, env: { ...process.env, BOT_AUTHOR: botAuthor } });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

test('dco: signed-off commits pass, one without a sign-off fails', () => {
  assert.equal(dco([person(true), person(true)]).status, 0);
  const result = dco([person(true), person(false)]);
  assert.equal(result.status, 1);
  assert.match(result.stdout, /not signed off by its author \(Jos <jos@example\.com>\)/);
});

test('dco: on the release pull request, only the release bot\'s own commits are skipped', () => {
  assert.equal(dco([botCommit], bot).status, 0);
  // Someone else's commit pushed onto the release branch is checked as usual.
  assert.equal(dco([botCommit, person(false)], bot).status, 1);
  assert.equal(dco([botCommit, person(true)], bot).status, 0);
});

test('dco: the bot is known by its name and its noreply address both, and only when named', () => {
  assert.equal(dco([botCommit]).status, 1);
  assert.equal(dco([{ ...botCommit, email: 'jos@example.com' }], bot).status, 1);
  assert.equal(dco([{ ...botCommit, email: `123+other[bot]@users.noreply.github.com` }], bot).status, 1);
  assert.equal(dco([{ ...botCommit, name: 'Jos' }], bot).status, 1);
  assert.equal(dco([{ name: 'jos', email: '1+jos@users.noreply.github.com', signed: false }], 'jos').status, 1);
});

/** image-version.sh with a docker that has no `latest` (or has it), its outputs as a map. */
function imageVersion(env, latestExists = false) {
  const bin = mkdtempSync(join(tmpdir(), 'inkpact-docker-'));
  const out = join(bin, 'output');
  writeFileSync(join(bin, 'docker'), `#!/usr/bin/env bash\nexit ${latestExists ? 0 : 1}\n`, { mode: 0o755 });
  try {
    const result = sh([join(scripts, 'image-version.sh')], {
      cwd: root,
      env: { ...process.env, PATH: `${bin}${delimiter}${process.env.PATH}`, IMAGE: 'ghcr.io/gotgeeks/inkpact', SHA: 'abcdef1234567', GITHUB_OUTPUT: out, ...env },
    });
    if (result.status !== 0) return { status: result.status, stdout: result.stdout };
    const text = readFileSync(out, 'utf8');
    const values = Object.fromEntries([...text.matchAll(/^(\w+)=(.*)$/gm)].map((m) => [m[1], m[2]]));
    values.tags = text.split('tags<<TAGS\n')[1].split('\nTAGS')[0].split('\n');
    return { status: 0, ...values };
  } finally {
    rmSync(bin, { recursive: true, force: true });
  }
}

test('image version: a merge to main publishes edge, stamped with the next version', () => {
  const manifest = JSON.parse(readFileSync(join(root, '.release-please-manifest.json'), 'utf8'))['.'];
  const merge = imageVersion({ EVENT: 'push', REF: 'refs/heads/main' });
  assert.equal(merge.version, `${manifest}+edge.abcdef1`);
  assert.equal(merge.publish, 'true');
  assert.equal(merge.release, 'false');
  assert.deepEqual(merge.tags, ['ghcr.io/gotgeeks/inkpact:edge', 'ghcr.io/gotgeeks/inkpact:sha-abcdef1']);
  assert.equal(merge.from, 'ghcr.io/gotgeeks/inkpact:edge');
  assert.equal(imageVersion({ EVENT: 'push', REF: 'refs/heads/main' }, true).from, 'ghcr.io/gotgeeks/inkpact:latest');
});

test('image version: a release publishes x.y.z, x.y and latest', () => {
  const release = imageVersion({ EVENT: 'push', REF: 'refs/heads/main', RELEASE: '0.2.1' });
  assert.equal(release.version, '0.2.1');
  assert.equal(release.publish, 'true');
  assert.deepEqual(release.tags, ['ghcr.io/gotgeeks/inkpact:0.2.1', 'ghcr.io/gotgeeks/inkpact:0.2', 'ghcr.io/gotgeeks/inkpact:latest']);
  assert.equal(imageVersion({ EVENT: 'push', REF: 'refs/heads/main', RELEASE: '0.2.1;x' }).status, 1);
});

test("image version: today's date (UTC) for the Dockerfile's apt refresh", () => {
  const before = new Date().toISOString().slice(0, 10);
  const { apt_refresh: day } = imageVersion({ EVENT: 'pull_request', REF: 'refs/pull/1/merge' });
  const after = new Date().toISOString().slice(0, 10);
  assert.match(day, /^\d{4}-\d{2}-\d{2}$/);
  assert.ok(day === before || day === after, `${day} is not today`);
});

test('image version: only main publishes edge; a pull request and another branch build and check', () => {
  assert.equal(imageVersion({ EVENT: 'workflow_dispatch', REF: 'refs/heads/main', PUBLISH_INPUT: 'true' }).publish, 'true');
  assert.equal(imageVersion({ EVENT: 'workflow_dispatch', REF: 'refs/heads/main', PUBLISH_INPUT: 'false' }).publish, 'false');
  assert.equal(imageVersion({ EVENT: 'workflow_dispatch', REF: 'refs/heads/feat/x', PUBLISH_INPUT: 'true' }).publish, 'false');
  assert.equal(imageVersion({ EVENT: 'pull_request', REF: 'refs/pull/1/merge' }).publish, 'false');
});

test('image version: a release and a merge build the commit of the run', () => {
  assert.equal(imageVersion({ EVENT: 'push', REF: 'refs/heads/main' }).source, '');
  assert.equal(imageVersion({ EVENT: 'push', REF: 'refs/heads/main', RELEASE: '0.2.1' }).source, '');
});

test('image version: a manual rebuild builds the newest release again from its tag, with its tags', () => {
  const manifest = JSON.parse(readFileSync(join(root, '.release-please-manifest.json'), 'utf8'))['.'];
  const minor = manifest.split('.').slice(0, 2).join('.');
  const rebuild = imageVersion({ EVENT: 'workflow_dispatch', REF: 'refs/heads/main', REBUILD: 'true', PUBLISH_INPUT: 'true' }, true);
  assert.equal(rebuild.version, manifest);
  assert.equal(rebuild.release, 'true');
  assert.equal(rebuild.source, `v${manifest}`);
  assert.equal(rebuild.publish, 'true');
  assert.deepEqual(rebuild.tags, [
    `ghcr.io/gotgeeks/inkpact:${manifest}`,
    `ghcr.io/gotgeeks/inkpact:${minor}`,
    'ghcr.io/gotgeeks/inkpact:latest',
  ]);
  assert.equal(rebuild.from, 'ghcr.io/gotgeeks/inkpact:latest');
});

test('image version: a rebuild publishes only when asked, and only from main', () => {
  const run = (env) => imageVersion({ EVENT: 'workflow_dispatch', REBUILD: 'true', ...env }, true);
  assert.equal(run({ REF: 'refs/heads/main', PUBLISH_INPUT: 'false' }).publish, 'false');
  assert.equal(run({ REF: 'refs/heads/feat/x', PUBLISH_INPUT: 'true' }).publish, 'false');
});

test('image version: only a manual run rebuilds, and never together with a release', () => {
  assert.equal(imageVersion({ EVENT: 'push', REF: 'refs/heads/main', REBUILD: 'true' }).status, 1);
  assert.equal(imageVersion({ EVENT: 'schedule', REF: 'refs/heads/main', REBUILD: 'true' }).status, 1);
  assert.equal(imageVersion({ EVENT: 'workflow_dispatch', REF: 'refs/heads/main', REBUILD: 'true', RELEASE: '0.2.1' }).status, 1);
});

// ---- the shards of the server tests: every test runs in exactly one of ci.yml's server-tests jobs ------------------------

/** The shard count of ci.yml's server-tests matrix, which it also passes to the script. */
function serverTestShards() {
  const ci = readFileSync(join(root, '.github', 'workflows', 'ci.yml'), 'utf8');
  const job = ci.split('\n  server-tests:\n')[1].split(/\n {2}[a-z][\w-]*:\n/)[0];
  const matrix = job.match(/shard: \[([\d, ]+)\]/)[1].split(',').map(Number);
  const passed = Number(job.match(/"\$SHARD\/(\d+)"/)[1]);
  assert.deepEqual(matrix, Array.from({ length: passed }, (_, i) => i + 1), 'the matrix lists 1 to the count it passes');
  return passed;
}

const serverTestFilter = (arg) => sh([join(scripts, 'server-test-filter.sh'), arg]);

/** Whether a test's fully qualified name passes a `dotnet test --filter` of the kinds the script writes. */
function passes(filter, name) {
  return filter.split('|').some((all) =>
    all.split('&').every((condition) => {
      const [, not, value] = condition.match(/^FullyQualifiedName(!?)~(.+)$/);
      return name.includes(value) === !not;
    }),
  );
}

test('server test shards: every test namespace on disk, the root one and a new one run in exactly one shard', () => {
  const count = serverTestShards();
  const filters = Array.from({ length: count }, (_, i) => {
    const result = serverTestFilter(`${i + 1}/${count}`);
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  });
  const tests = join(root, 'server', 'tests', 'Inkpact.Api.Tests');
  const namespaces = readdirSync(tests, { withFileTypes: true })
    .filter((entry) => entry.isDirectory() && !['bin', 'obj'].includes(entry.name))
    .map((entry) => `Inkpact.Api.Tests.${entry.name}.`);
  assert.ok(namespaces.includes('Inkpact.Api.Tests.Import.'), tests);
  for (const namespace of [...namespaces, 'Inkpact.Api.Tests.', 'Inkpact.Api.Tests.Brandnew.', 'Inkpact.Api.Tests.AuthTokens.']) {
    const name = `${namespace}SomeTests.A_test_runs(value: 1)`;
    const shards = filters.flatMap((filter, i) => (passes(filter, name) ? [i + 1] : []));
    assert.equal(shards.length, 1, `${name} runs in shards [${shards}]`);
  }
  // A namespace outside the lists, and one that only starts like a listed one, fall to the last shard.
  assert.ok(passes(filters[count - 1], 'Inkpact.Api.Tests.AuthTokens.SomeTests.A_test'));
  assert.ok(!passes(filters[count - 1], 'Inkpact.Api.Tests.Auth.SomeTests.A_test'));
});

test('server test shards: a count other than the matrix has, a shard outside it or no argument fails', () => {
  const count = serverTestShards();
  for (const arg of [`1/${count + 1}`, `0/${count}`, `${count + 1}/${count}`, '1', '']) {
    const result = serverTestFilter(arg);
    assert.equal(result.status, 2, `${arg}: ${result.stdout}`);
    assert.equal(result.stdout, '', arg);
  }
});

// ---- main runs the slow suites only for a commit that the merge queue did not pass ---------------------------------------

/** passed-in-queue.sh with a gh that answers this, as its outputs and what it asked for. */
function passedInQueue(answer, { fails = false, sha = 'a'.repeat(40) } = {}) {
  const bin = mkdtempSync(join(tmpdir(), 'inkpact-gh-'));
  const out = join(bin, 'output');
  const asked = join(bin, 'asked');
  writeFileSync(join(bin, 'gh'), `#!/usr/bin/env bash\necho "$@" > "$ASKED"\necho '${answer}'\nexit ${fails ? 1 : 0}\n`, { mode: 0o755 });
  try {
    const result = sh([join(scripts, 'passed-in-queue.sh'), sha], {
      env: { ...process.env, PATH: `${bin}${delimiter}${process.env.PATH}`, ASKED: asked, GITHUB_REPOSITORY: 'gotgeeks/inkpact', GITHUB_OUTPUT: out },
    });
    if (result.status !== 0) return { status: result.status };
    return { status: 0, output: readFileSync(out, 'utf8').trim(), asked: readFileSync(asked, 'utf8') };
  } finally {
    rmSync(bin, { recursive: true, force: true });
  }
}

test('passed in queue: a commit with a passed run of the queue is tested, and only that commit and event are asked for', () => {
  const { output, asked } = passedInQueue('1');
  assert.equal(output, 'tested=true');
  assert.match(asked, new RegExp(`/workflows/ci\\.yml/runs\\?head_sha=${'a'.repeat(40)}&event=merge_group&status=success`));
});

test('passed in queue: no run, no answer or an odd one means that main runs everything', () => {
  assert.equal(passedInQueue('0').output, 'tested=false');
  assert.equal(passedInQueue('').output, 'tested=false');
  assert.equal(passedInQueue('null').output, 'tested=false');
  assert.equal(passedInQueue('1', { fails: true }).output, 'tested=false');
});

test('passed in queue: anything but a full commit sha fails', () => {
  for (const sha of ['', 'main', 'abc1234', `${'a'.repeat(40)}&status=failure`]) {
    assert.equal(passedInQueue('1', { sha }).status, 2, sha);
  }
});

test('passed in queue: only the slow suites are left out on main, and never when the answer is missing', () => {
  const ci = readFileSync(join(root, '.github', 'workflows', 'ci.yml'), 'utf8').replaceAll('\r\n', '\n');
  const jobs = ci.split('\njobs:\n')[1].split(/\n(?= {2}[a-z][\w-]*:\n)/);
  const reading = jobs.filter((job) => job.includes('needs.changes.outputs.tested'));
  assert.deepEqual(reading.map((job) => job.trim().split(':')[0]), ['server-tests', 'e2e-tests']);
  // Not 'true', rather than 'false': the output is empty when the step did not run.
  for (const job of reading) assert.ok(job.includes("needs.changes.outputs.tested != 'true' &&"));
});

/** What changed-areas.sh says about a branch that changes these files, in a repository of its own. */
function changedAreas(change) {
  const dir = mkdtempSync(join(tmpdir(), 'areas-'));
  const output = (result) => {
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  };
  const git = (...args) =>
    output(
      spawnSync('git', ['-c', 'user.name=Test', '-c', 'user.email=test@example.com', '-c', 'commit.gpgsign=false', ...args], {
        cwd: dir,
        encoding: 'utf8',
      }),
    );
  const write = (file, text) => {
    mkdirSync(dirname(join(dir, file)), { recursive: true });
    writeFileSync(join(dir, file), text);
  };
  try {
    git('init', '-q');
    write('docs/threat-model.md', '| S1 | [named.ts](../web/src/named.ts) | [named.test.ts](../web/src/named.test.ts): "works" |\n');
    write('web/src/named.ts', 'one\ntwo\nthree\n');
    git('add', '-A');
    git('commit', '-q', '-m', 'base');
    const base = git('rev-parse', 'HEAD');
    change({ write, git });
    git('add', '-A');
    git('commit', '-q', '-m', 'change');
    const areas = sh([join(scripts, 'changed-areas.sh'), base, git('rev-parse', 'HEAD')], { cwd: dir, env: { ...process.env, GITHUB_OUTPUT: '' } });
    return output(areas).replace('Changed areas: ', '');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

test('changed areas: each kind of file runs the jobs that test it, and no more', () => {
  const only = (file) => changedAreas(({ write }) => write(file, 'x\n'));
  assert.equal(only('docs/other.md'), 'server=false web=false e2e=false');
  assert.equal(only('docs/guides/install.md'), 'server=false web=false e2e=false');
  assert.equal(only('site/build.mjs'), 'server=false web=false e2e=false');
  assert.equal(only('web/screenshots/steps.ts'), 'server=false web=true e2e=false');
  assert.equal(only('web/src/other.ts'), 'server=false web=true e2e=true');
  assert.equal(only('server/src/A.cs'), 'server=true web=false e2e=true');
  assert.equal(only('pnpm-lock.yaml'), 'server=true web=true e2e=true');
});

test('changed areas: the files that server tests read run the server tests', () => {
  const only = (file) => changedAreas(({ write }) => write(file, 'x\n'));
  for (const file of ['Dockerfile', 'deploy/docker-compose.yml', '.github/workflows/image.yml', 'docs/threat-model.md']) {
    assert.equal(only(file), 'server=true web=false e2e=false', file);
  }
});

test('changed areas: a file the threat model names runs the server tests, also when it is renamed away', () => {
  assert.equal(changedAreas(({ write }) => write('web/src/named.ts', 'x\n')), 'server=true web=true e2e=true');
  assert.equal(changedAreas(({ git }) => git('mv', 'web/src/named.ts', 'web/src/moved.ts')), 'server=true web=true e2e=true');
});
