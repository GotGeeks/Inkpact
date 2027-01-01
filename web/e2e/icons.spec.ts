import type { Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import { closeDrawer, csrf, openSidebar, rowFor, sharedWorkspaceId } from './helpers'

/**
 * Page icons (issue 54): set on the page and from its row in the sidebar, shown before the title wherever the page is
 * listed, before a link to it in a text (and never written into that text), and to the guest of a share link.
 */

// Every project runs these at the same moment in the same workspace, so each test works with pages of its own.
const suffix = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`

async function makePage(
  page: Page,
  title: string,
  parentId: string | null = null,
  kind: 'page' | 'folder' = 'page',
) {
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId, kind },
  })
  expect(made.status()).toBe(201)
  return ((await made.json()) as { page: { id: string } }).page.id
}

async function setIcon(page: Page, id: string, icon: string) {
  const changed = await page.request.patch(`/api/pages/${id}/icon`, {
    headers: await csrf(page),
    data: { icon },
  })
  expect(changed.status()).toBe(200)
}

/** A page's icon as the server has it. */
async function iconOf(page: Page, id: string) {
  const detail = (await (await page.request.get(`/api/pages/${id}`)).json()) as {
    page: { icon?: string }
  }
  return detail.page.icon
}

test('an icon is set on the page, shown in the sidebar, and taken away from its row', async ({
  page,
}, testInfo) => {
  const title = `Compass-${suffix(testInfo)}`
  await page.goto('/')
  const folder = await makePage(page, `Icons-${suffix(testInfo)}`, null, 'folder')
  const id = await makePage(page, title, folder)

  await page.goto(`/p/${id}`)
  await page.getByTestId('add-icon-button').click()
  const dialog = page.getByRole('dialog', { name: `Icon of “${title}”` })
  const field = dialog.getByLabel('Emoji', { exact: true })
  await field.fill('north')
  await field.press('Enter')
  await expect(dialog.getByRole('alert')).toHaveText('Fill in one emoji, and nothing else.')
  expect(await iconOf(page, id)).toBeUndefined()

  await field.fill('🧭')
  await field.press('Enter')
  await expect(dialog).toBeHidden()
  await expect(page.getByTestId('page-icon-button')).toHaveText('🧭')
  await expect(page.getByTestId('add-icon-button')).toHaveCount(0)
  expect(await iconOf(page, id)).toBe('🧭')

  // Still there after a reload, and in the sidebar.
  await page.reload()
  await expect(page.getByTestId('page-icon-button')).toHaveText('🧭')
  await openSidebar(page)
  const row = rowFor(page, title)
  await expect(row.getByTestId('page-icon')).toHaveText('🧭')

  // Taken away from the menu of its row.
  await row.getByRole('button', { name: `Actions for ${title}` }).click()
  await page.getByRole('menuitem', { name: 'Icon…', exact: true }).click()
  await dialog.getByRole('button', { name: 'Remove icon' }).click()
  await expect(row.getByTestId('page-icon')).toHaveCount(0)
  await closeDrawer(page)
  await expect(page.getByTestId('add-icon-button')).toBeVisible()
  expect(await iconOf(page, id)).toBeUndefined()
})

test('a link shows the icon of its page, and so does the page of a share link', async ({
  page,
  browser,
}, testInfo) => {
  const targetTitle = `Harbour-${suffix(testInfo)}`
  await page.goto('/')
  const folder = await makePage(page, `Trip-${suffix(testInfo)}`, null, 'folder')
  const linkingTitle = `Route-${suffix(testInfo)}`
  const linking = await makePage(page, linkingTitle, folder)
  const target = await makePage(page, targetTitle, folder)
  await setIcon(page, folder, '🧳')
  await setIcon(page, target, '⚓')

  await page.goto(`/p/${linking}`)
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await body.click()
  await page.keyboard.type('see [[' + targetTitle)
  const option = page
    .getByTestId('page-link-menu')
    .getByRole('option', { name: targetTitle, exact: true })
  await expect(option.getByTestId('page-icon')).toHaveText('⚓️')
  await page.keyboard.press('Enter')

  // Before the link, and not in it.
  await expect(body.locator('[data-link-icon]')).toHaveText('⚓️')
  await expect(body.locator('a')).toHaveText(targetTitle)
  await page.keyboard.type('today')
  await expect(body).toContainText('today')
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')

  const link = await page.request.post(`/api/pages/${folder}/links`, {
    headers: await csrf(page),
    data: { role: 'viewer' },
  })
  expect(link.ok()).toBe(true)
  const { url } = (await link.json()) as { url: string }
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const guest = await context.newPage()
  const { violations, errors } = await watchPage(guest)
  await guest.goto(`/s${new URL(url).hash}`)
  await expect(guest.getByTestId('guest-title').getByTestId('page-icon')).toHaveText('🧳')
  await expect(
    guest.getByTestId('guest-tree-page').filter({ hasText: targetTitle }).getByTestId('page-icon'),
  ).toHaveText('⚓️')
  await guest.getByRole('link', { name: linkingTitle }).click()
  await expect(guest.getByTestId('editor').locator('[data-link-icon]')).toHaveText('⚓️')
  expect(violations, 'CSP violations of the guest').toEqual([])
  expect(errors, 'errors of the guest').toEqual([])
  await context.close()
})
