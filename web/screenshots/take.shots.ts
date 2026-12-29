import { SIGNED_OUT } from '../e2e/credentials'
import { test } from '../e2e/fixtures'
import { keep } from './picture'
import { SHOTS, type Device } from './shots'
import { readSample, OWNER_STATE } from './state'
import { STEPS, settle, type Stage } from './steps'

/** One test per shot, so that Playwright takes several at once, and `pnpm screenshots <name>` can pick one. */
for (const shot of SHOTS) {
  const steps = STEPS[shot.name]
  // The setup page: the seed takes it, before there is an account.
  if (!steps) continue

  test.describe(() => {
    test.use({ storageState: steps.signedOut ? SIGNED_OUT : OWNER_STATE })

    test(shot.name, async ({ page, browser }, testInfo) => {
      const device = testInfo.project.name as Device
      test.skip(!shot.devices.includes(device), 'not taken on this device')
      test.setTimeout(60_000)

      const stage: Stage = { page, browser, sample: readSample(), device }
      await steps.prepare(stage)
      await settle(stage)
      await keep(browser, page, `${device}-${shot.name}.webp`)
      if (!shot.light) return
      // The colours follow the system's at once, so the same state is taken again.
      await page.emulateMedia({ colorScheme: 'light' })
      await keep(browser, page, `${device}-${shot.name}-light.webp`)
    })
  })
}
