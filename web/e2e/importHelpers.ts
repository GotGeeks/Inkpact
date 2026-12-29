import type { Page } from '@playwright/test'
import { expect, test } from './fixtures'
import { openSettings } from './helpers'
import type { GeneratedJex, LargeJex, LinkedJex } from './jex'

/** From the workspace's settings, the way a person gets there. */
export async function openImportPage(page: Page) {
  await page.goto('/')
  await openSettings(page, 'Workspace')
  await page.getByRole('button', { name: 'Import from Joplin', exact: true }).click()
  await expect(page).toHaveURL(/\/import\/joplin$/)
  await expect(page.getByTestId('import-choose')).toBeVisible()
}

/**
 * Picks the file and waits for the report. The devices of the suite share one workspace, and a workspace takes one
 * import at a time: when another device's import is running, the server says so and this tries again a moment later. The
 * test gets the time for that wait, which is longer than a test's usual thirty seconds.
 */
export async function importJex(page: Page, jex: GeneratedJex | LinkedJex | LargeJex) {
  test.setTimeout(Math.max(test.info().timeout, 240_000))
  await expect(async () => {
    await page.getByTestId('import-file').setInputFiles({
      name: 'export.jex',
      mimeType: 'application/octet-stream',
      buffer: jex.file,
    })
    const result = page.getByTestId('import-result')
    const error = page.getByTestId('import-error')
    await expect(result.or(error)).toBeVisible({ timeout: 60_000 })
    await expect(error).toBeHidden({ timeout: 1_000 })
  }).toPass({ timeout: 180_000, intervals: [1_000, 2_000, 4_000] })
}
