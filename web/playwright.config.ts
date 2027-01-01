import { createHash } from 'node:crypto'
import { statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { defineConfig, devices } from '@playwright/test'
import { ADMIN, AUTH_STATE_FILE } from './e2e/credentials'
import { OIDC_CLIENT } from './e2e/oidcProvider'

/**
 * The suite runs against the real server serving the production bundle, not the Vite dev server:
 * the Content-Security-Policy only exists there, and a change that Vite, the unit tests and the type
 * checker all accept can still break the shipped app.
 *
 * `pnpm e2e` builds the bundle and the server, and starts it on its own port, so a dev server on
 * :5036 can keep running. Needs Postgres:
 *   docker compose -f deploy/docker-compose.dev.yml up -d --wait
 */
const repoRoot = resolve(import.meta.dirname, '..')

/**
 * The first of the four ports of a run: 5090 in the main checkout, and one of its own in a git worktree (where .git is a
 * file), by its path. Two checkouts with the same port would test the server of whichever came first.
 */
function portOfCheckout(): number {
  const isWorktree = statSync(join(repoRoot, '.git'), { throwIfNoEntry: false })?.isFile()
  if (!isWorktree) return 5090
  return 15_000 + (createHash('sha256').update(repoRoot).digest().readUInt32BE() % 1000) * 10
}

// E2E_PORT moves all four, so that the screenshots (playwright.screenshots.config.ts) can be taken next to a run. Set
// here for the workers, which inherit it: mail.spec.ts looks for its mailbox there.
process.env.E2E_PORT ??= String(portOfCheckout())
const port = Number(process.env.E2E_PORT)
/** The identity provider people sign in through in oidc.spec.ts, next to the server. */
const providerPort = port + 1
/** The mail server of mail.spec.ts, and where the specs read what it got. */
const mailPort = port + 2
const mailboxPort = port + 3
// E2E_BASE_URL points the suite at a server that is already running, such as the container image (CI starts it
// with the setup code from e2e/credentials.ts). Nothing is built or started then.
const externalURL = process.env.E2E_BASE_URL
const baseURL = externalURL ?? `http://127.0.0.1:${port}`

// Every run starts from an empty installation: the setup project creates the administrator. The name is made
// once, in the process that starts the run, and the workers inherit it. The run's database and folders are removed
// when it ends, and an interrupted run's at the start of a later one (e2e/leftovers.ts).
process.env.E2E_RUN_ID ??= Date.now().toString(36)
const database =
  process.env.E2E_DATABASE ??
  `Host=127.0.0.1;Port=5432;Database=inkpact_e2e_${process.env.E2E_RUN_ID};Username=postgres;Password=postgres`
const keysDirectory = join(tmpdir(), `inkpact-e2e-keys-${process.env.E2E_RUN_ID}`)
const attachmentsDirectory = join(tmpdir(), `inkpact-e2e-attachments-${process.env.E2E_RUN_ID}`)
const importsDirectory = join(tmpdir(), `inkpact-e2e-imports-${process.env.E2E_RUN_ID}`)

const serverOutput = resolve(repoRoot, 'server/src/Inkpact.Api/bin/e2e')
// The server's content root is its output folder, which has no sidecar next to it as a published app has.
const sidecarScript = resolve(repoRoot, 'server/sidecar/src/main.ts')

// The same server under a name that is not localhost. Browsers treat localhost as a secure origin,
// so a policy that only breaks plain HTTP on a LAN address (upgrade-insecure-requests blanks every
// such install) never shows up there.
const plainHttpHost = 'inkpact.test'

const ignoredByDeviceProjects = /(auth\.setup|plain-http|logout-everywhere)\.(spec\.)?ts$/

export default defineConfig({
  testDir: './e2e',
  globalSetup: './e2e/global-setup.ts',
  globalTeardown: './e2e/global-teardown.ts',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['github'], ['html', { open: 'never' }]] : [['list']],
  use: {
    baseURL,
    trace: 'on-first-retry',
    screenshot: 'only-on-failure',
  },
  projects: [
    // Creates the administrator through the setup page, once, and saves the signed-in browser state. Its teardown,
    // lifecycle, runs when every project that depends on it is done.
    {
      name: 'setup',
      testMatch: /auth\.setup\.ts/,
      use: { ...devices['Desktop Chrome'] },
      teardown: 'lifecycle',
    },
    {
      name: 'desktop',
      testIgnore: ignoredByDeviceProjects,
      use: { ...devices['Desktop Chrome'], storageState: AUTH_STATE_FILE },
      dependencies: ['setup'],
    },
    {
      name: 'phone',
      testIgnore: ignoredByDeviceProjects,
      use: { ...devices['Pixel 7'], storageState: AUTH_STATE_FILE },
      dependencies: ['setup'],
    },
    {
      name: 'iphone',
      // WebKit is the slowest of the three by far when every core runs a browser: a test with two of them and a
      // reconnect takes over the usual thirty seconds then.
      timeout: 60_000,
      testIgnore: ignoredByDeviceProjects,
      use: { ...devices['iPhone 15'], storageState: AUTH_STATE_FILE },
      dependencies: ['setup'],
    },
    {
      // The narrowest screen reflow is judged at (WCAG 1.4.10, 320 CSS pixels), which is also a phone with large text.
      name: 'narrow',
      testMatch: /a11y\.spec\.ts$/,
      use: {
        ...devices['Pixel 7'],
        viewport: { width: 320, height: 640 },
        storageState: AUTH_STATE_FILE,
      },
      dependencies: ['setup'],
    },
    {
      name: 'plain-http',
      testMatch: /plain-http\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        baseURL: `http://${plainHttpHost}:${externalURL ? new URL(externalURL).port : port}`,
        launchOptions: {
          args: [
            `--host-resolver-rules=MAP ${plainHttpHost} ${externalURL ? new URL(externalURL).hostname : '127.0.0.1'}`,
          ],
        },
      },
      dependencies: ['setup'],
    },
    {
      // Ends every session of the administrator, so it runs when everything else is done: as the teardown of setup,
      // not as a project that depends on the others, which would make them its dependencies, and a sharded run (CI)
      // runs every dependency whole in each shard. A shard runs setup and this teardown itself.
      name: 'lifecycle',
      testMatch: /logout-everywhere\.spec\.ts/,
      use: { ...devices['Desktop Chrome'] },
    },
  ],
  // Never a server that is already there: it may be an older build or another checkout's, and the run would pass or fail
  // on code that is not here. A port in use stops the run and says so.
  webServer: externalURL
    ? undefined
    : [
        {
          command: `node e2e/oidcProvider.ts ${providerPort}`,
          url: `http://127.0.0.1:${providerPort}/.well-known/openid-configuration`,
          reuseExistingServer: false,
        },
        {
          command: `node e2e/mailServer.ts ${mailPort} ${mailboxPort}`,
          url: `http://127.0.0.1:${mailboxPort}/mails`,
          reuseExistingServer: false,
        },
        {
          // Build the bundle and the server (to its own folder, so a running dev server is not locked), then run it.
          command: [
            // Not `pnpm build`, which checks the types first: the lint and types step does that, on every change.
            'pnpm exec vite build',
            `dotnet build ../server/src/Inkpact.Api --configuration Release --output "${serverOutput}" --verbosity quiet`,
            `dotnet "${resolve(serverOutput, 'Inkpact.Api.dll')}"`,
          ].join(' && '),
          url: `${baseURL}/api/health`,
          timeout: 240_000,
          reuseExistingServer: false,
          stdout: 'pipe',
          stderr: 'pipe',
          env: {
            ASPNETCORE_ENVIRONMENT: 'Production',
            ASPNETCORE_URLS: baseURL,
            ASPNETCORE_CONTENTROOT: serverOutput,
            ASPNETCORE_WEBROOT: resolve(import.meta.dirname, 'dist'),
            ConnectionStrings__Inkpact: database,
            Database__BackupOnMigrate: 'false',
            // No pg_dump where the suite runs.
            Backup__Daily: 'false',
            Auth__SetupCode: ADMIN.setupCode,
            // The suite signs in about forty times from one address; the real limit (10 a minute) would stop it.
            // The lockout per email stays at its real value: one spec locks an address on purpose.
            Auth__Throttle__PerAddressPerMinute: '600',
            Oidc__Authority: `http://127.0.0.1:${providerPort}/`,
            Oidc__ClientId: OIDC_CLIENT.id,
            Oidc__ClientSecret: OIDC_CLIENT.secret,
            Oidc__Name: OIDC_CLIENT.name,
            App__PublicUrl: baseURL,
            Mail__Host: '127.0.0.1',
            Mail__Port: String(mailPort),
            Mail__Security: 'none',
            Mail__From: 'Inkpact <inkpact@example.com>',
            DataProtection__KeysDirectory: keysDirectory,
            Attachments__Directory: attachmentsDirectory,
            Import__Directory: importsDirectory,
            // The specs that export run next to each other; the real limit is three at once.
            Export__MaxAtOnce: '20',
            Sidecar__ScriptPath: sidecarScript,
            // Links and search follow compaction, which waits for two idle minutes: a few seconds here, so a spec that
            // needs a link in the index does not wait for minutes.
            Compaction__IdleAfter: '00:00:03',
            Compaction__PollInterval: '00:00:02',
            // The history's capture keeps its own pace (two idle minutes). At the pace above, other tests of the suite timed
            // out: one to four a run in three runs, none in a run without it (run B.5b). A capture replays a page three times
            // in the sidecar, which takes one request at a time; history.spec.ts answers for the versions itself instead.
          },
        },
      ],
})
