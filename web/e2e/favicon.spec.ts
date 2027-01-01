import { expect, test } from './fixtures'
import { newPage } from './syncClients'

/** The icon in the browser's tab (useFavicon): it is made in the page, so the policy has to allow it and a lost connection must not matter. */
test('the icon in the tab goes grey without a connection, and back', async ({ page }, testInfo) => {
  await newPage(page, `Tab icon-${testInfo.project.name}-${Date.now().toString(36)}`)
  const status = page.getByTestId('sync-status')
  const icon = page.locator('link[rel="icon"][type="image/svg+xml"]')
  /** Whether the browser can show what the link names now. */
  const drawn = () =>
    icon.evaluate(async (link: HTMLLinkElement) => {
      const image = new Image()
      image.src = link.href
      await image.decode()
      return link.href.startsWith('blob:')
    })
  await expect(status).toHaveAttribute('data-local', 'saved')
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => true))

  // Opening the page connects, which the icon shows for a moment.
  await page.reload()
  await expect(icon).toHaveAttribute('data-status', 'busy')
  await expect(status).toHaveAttribute('data-state', 'live')
  await expect(icon).toHaveAttribute('data-status', 'idle')
  expect(await drawn()).toBe(true)

  await page.context().setOffline(true)
  await expect(icon).toHaveAttribute('data-status', 'offline')
  expect(await drawn()).toBe(true)

  // Opened without a connection it says so too.
  await page.reload()
  await expect(icon).toHaveAttribute('data-status', 'offline')

  await page.context().setOffline(false)
  await expect(icon).toHaveAttribute('data-status', 'idle', { timeout: 15_000 })
})
