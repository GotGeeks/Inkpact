import type { Locator, Page, TestInfo } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import {
  backToPage,
  createPageNamed,
  goToSearch,
  openOwnWorkspace,
  openRowMenu,
  openSidebar,
  pageIdOf,
  rowFor,
  trashFromMenu,
} from './helpers'

// Each test has a workspace of its own: the start page lists the last ten pages the account opened, and in the workspace the
// specs share the pages of the other tests push this one's out.
test.use({ storageState: SOLO_STATE_FILE })

const suffix = (testInfo: TestInfo) => `${testInfo.project.name}-${Date.now().toString(36)}`

/** Picks an action from the menu of a row. */
async function chooseAction(page: Page, row: Locator, action: string) {
  await openRowMenu(row)
  await page.getByRole('menuitem', { name: action, exact: true }).click()
}

const favoritesNav = (page: Page) => page.getByRole('navigation', { name: 'Favorites' })

/** What the server lists, read the way the app reads it. */
async function listed(
  page: Page,
  workspaceId: string,
  what: 'favorites' | 'recent',
): Promise<string[]> {
  const answer = (await (
    await page.request.get(`/api/workspaces/${workspaceId}/${what}`)
  ).json()) as (string | { pageId: string })[]
  return answer.map((item) => (typeof item === 'string' ? item : item.pageId))
}

test('a page is starred from its header, is at the top of the sidebar after a reload, and is unstarred from its row menu', async ({
  page,
}, testInfo) => {
  const title = `Starred-${suffix(testInfo)}`
  const { workspaceId, pageId: id } = await openOwnWorkspace(page, title, title)

  const star = page.getByRole('button', { name: 'Favorite', exact: true })
  await expect(star).toHaveAttribute('aria-pressed', 'false')
  await star.click()
  await expect(star).toHaveAttribute('aria-pressed', 'true')

  await openSidebar(page)
  await expect(favoritesNav(page).getByRole('link', { name: title })).toBeVisible()

  // The server has it, so it is there after a reload (and on another device).
  await expect
    .poll(async () => (await listed(page, workspaceId, 'favorites')).includes(id))
    .toBe(true)
  await backToPage(page)
  await page.reload()
  await expect(page.getByRole('button', { name: 'Favorite', exact: true })).toHaveAttribute(
    'aria-pressed',
    'true',
  )
  await openSidebar(page)
  await expect(favoritesNav(page).getByRole('link', { name: title })).toBeVisible()
  expect(await listed(page, workspaceId, 'favorites')).toContain(id)

  // Taken away from the row menu.
  await chooseAction(
    page,
    page.locator(`[role="treeitem"][data-page-id="${id}"]`),
    'Remove from favorites',
  )
  await expect(favoritesNav(page).getByRole('link', { name: title })).toHaveCount(0)
  // The row goes at once, before the server has answered.
  await expect.poll(async () => await listed(page, workspaceId, 'favorites')).not.toContain(id)
})

test('a page is starred from its row menu with the keyboard', async ({ page }, testInfo) => {
  const title = `Keys-${suffix(testInfo)}`
  await openOwnWorkspace(page, title, title)
  await openSidebar(page)
  const row = rowFor(page, title)
  await row.focus()
  await page.keyboard.press('ContextMenu')
  await page.getByRole('menuitem', { name: 'Add to favorites', exact: true }).click()

  await expect(favoritesNav(page).getByRole('link', { name: title })).toBeVisible()
})

test('the pages opened last are on the start page or under the search, the last one first, and leave it with the trash', async ({
  page,
  isMobile,
}, testInfo) => {
  const first = `First-${suffix(testInfo)}`
  const second = `Second-${suffix(testInfo)}`
  const { workspaceId } = await openOwnWorkspace(page, first, first)
  const secondRow = await createPageNamed(page, second)
  const secondId = await pageIdOf(secondRow)
  await backToPage(page)
  await expect(page.getByTestId('page-title')).toHaveValue(second)

  // Each open is recorded when the page opens; wait for the server to have both.
  await expect
    .poll(async () => (await listed(page, workspaceId, 'recent')).includes(secondId))
    .toBe(true)

  await page.goto('/')
  // A phone has the list of pages for a start page, and offers them under its search field.
  if (isMobile) await goToSearch(page)
  const recent = page.getByTestId(isMobile ? 'search-recent' : 'recent-pages')
  await expect(recent.getByRole('link', { name: second })).toBeVisible()
  const lines = await recent.getByRole('link').allTextContents()
  const at = (title: string) => lines.findIndex((line) => line.includes(title))
  expect(at(second)).toBeGreaterThanOrEqual(0)
  expect(at(first)).toBeGreaterThan(at(second))

  // In the trash it is in neither list; Undo brings it back to both.
  await page.request.put(`/api/pages/${secondId}/favorite`, {
    headers: {
      'X-CSRF-Token': (
        (await (await page.request.get('/api/auth/state')).json()) as { csrfToken: string }
      ).csrfToken,
    },
    data: {},
  })
  await page.reload()
  await openSidebar(page)
  await expect(favoritesNav(page).getByRole('link', { name: second })).toBeVisible()

  await trashFromMenu(page, page.locator(`[role="treeitem"][data-page-id="${secondId}"]`))
  await expect.poll(async () => await listed(page, workspaceId, 'recent')).not.toContain(secondId)
  await expect
    .poll(async () => await listed(page, workspaceId, 'favorites'))
    .not.toContain(secondId)

  await page
    .getByRole('region', { name: /Notifications/ })
    .getByRole('button', { name: 'Undo' })
    .click()
  await expect.poll(async () => await listed(page, workspaceId, 'recent')).toContain(secondId)
  expect(await listed(page, workspaceId, 'favorites')).toContain(secondId)

  await page.goto('/')
  if (isMobile) await goToSearch(page)
  await expect(recent.getByRole('link', { name: second })).toBeVisible()
})
