import { defineConfig, devices } from '@playwright/test'
import { SETUP_CODE } from './screenshots/sample'

/**
 * Takes the screenshots of the guides and the website (docs/screenshots) with `pnpm screenshots`: a server of its own with an
 * empty database, filled with the sample notes, and then every shot of screenshots/shots.ts. The server is the one of the
 * end-to-end tests (playwright.config.ts) on other ports, so that a server those left running is not the one in the pictures.
 *
 * With names after it, only those shots: `pnpm screenshots page todos`.
 */
process.env.E2E_PORT ??= '5190'
// The due dates in the sample are at an hour of the day, and the browser shows them in this zone.
process.env.TZ = 'Europe/Amsterdam'

const { default: base } = await import('./playwright.config')
const servers = [base.webServer ?? []].flat()

export default defineConfig({
  ...base,
  testDir: './screenshots',
  retries: 0,
  reporter: [['list']],
  use: {
    ...base.use,
    trace: 'off',
    locale: 'en-GB',
    timezoneId: 'Europe/Amsterdam',
    colorScheme: 'dark',
  },
  projects: [
    {
      name: 'seed',
      testMatch: /seed\.setup\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1280, height: 800 },
        deviceScaleFactor: 1.5,
      },
    },
    {
      name: 'desktop',
      testMatch: /take\.shots\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1280, height: 800 },
        deviceScaleFactor: 1.5,
      },
      dependencies: ['seed'],
    },
    {
      name: 'phone',
      testMatch: /take\.shots\.ts/,
      use: { ...devices['Pixel 7'], viewport: { width: 390, height: 780 }, deviceScaleFactor: 2 },
      dependencies: ['seed'],
    },
  ],
  webServer: servers.map((server) =>
    server.env?.Sidecar__ScriptPath
      ? {
          ...server,
          env: {
            // Without single sign-on, as most servers are.
            ...Object.fromEntries(
              Object.entries(server.env).filter(([name]) => !name.startsWith('Oidc__')),
            ),
            Auth__SetupCode: SETUP_CODE,
            // The history of a page has to be there within seconds, not after two idle minutes.
            History__CaptureInterval: '00:00:01',
            History__CaptureIdleAfter: '00:00:01',
          },
        }
      : server,
  ),
})
