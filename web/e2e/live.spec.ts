import type { BrowserContextOptions, Page } from '@playwright/test'
import { expect, test } from './fixtures'
import { csrf, sharedWorkspaceId } from './helpers'

/**
 * What is not in a page's document shows on the person's other devices by itself too. Two devices have the same page open, and
 * neither is reloaded, or left and shown again. To-dos and titles are in todos.spec.ts, a share for someone else in
 * sharing.spec.ts.
 */
test('a star, a tag and the bell of a page follow on another device by themselves', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const title = `Live-${testInfo.project.name}-${Date.now().toString(36)}`
  await page.goto('/')
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId: null },
  })
  expect(made.status()).toBe(201)
  const pageId = ((await made.json()) as { page: { id: string } }).page.id
  const context = await browser.newContext({
    ...(testInfo.project.use as BrowserContextOptions),
    baseURL,
  })
  const other = await context.newPage()
  for (const device of [page, other]) {
    await device.goto(`/p/${pageId}`)
    await expect(device.getByTestId('page-title')).toHaveValue(title)
  }

  const star = (device: Page) => device.getByRole('button', { name: 'Favorite', exact: true })
  await expect(star(other)).toHaveAttribute('aria-pressed', 'false')
  await star(page).click()
  await expect(star(other)).toHaveAttribute('aria-pressed', 'true')
  await star(other).click()
  await expect(star(page)).toHaveAttribute('aria-pressed', 'false')

  const tag = `tag-${Date.now().toString(36)}`
  const pill = (device: Page) => device.getByTestId('tag-pill').filter({ hasText: tag })
  await page.getByTestId('add-tag-button').click()
  await page.getByTestId('tags-field').fill(tag)
  await page.getByRole('option', { name: `Create tag “${tag}”` }).click()
  await page.getByTestId('tags-dialog').getByRole('button', { name: 'Close' }).click()
  await expect(pill(other)).toBeVisible()
  await pill(other).getByRole('button').click()
  await expect(pill(page)).toHaveCount(0)

  const bell = (device: Page) => device.getByRole('button', { name: 'Remind me' })
  const due = await page.request.patch(`/api/pages/${pageId}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true, dueAt: new Date(Date.now() + 86_400_000).toISOString() },
  })
  expect(due.ok()).toBe(true)
  for (const device of [page, other])
    await expect(bell(device)).toHaveAttribute('aria-pressed', 'true')
  await bell(page).click()
  await expect(bell(other)).toHaveAttribute('aria-pressed', 'false')

  await context.close()
})
