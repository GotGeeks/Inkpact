import type { Page } from '@playwright/test'
import { expect } from '../e2e/fixtures'

/** Waits until everything in a page is in a version, of which there are at least `count`: the server makes one a moment after the last change (see the config). */
export async function allKept(page: Page, pageId: string, count = 1) {
  await expect
    .poll(
      async () => {
        const response = await page.request.get(`/api/pages/${pageId}/versions`)
        const { state, versions } = (await response.json()) as {
          state: string
          versions: unknown[]
        }
        return state === 'ready' && versions.length >= count
      },
      { timeout: 40_000, message: `${count} versions of the page, with nothing waiting` },
    )
    .toBe(true)
}
