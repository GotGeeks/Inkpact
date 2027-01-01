import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { goToSearch, openAdvancedSearch, openOwnWorkspace, searchField } from './helpers'

// Every test here has a workspace of its own: its tags and the pages opened last are listed, and the commands act on it.
test.use({ storageState: SOLO_STATE_FILE })

const unique = (project: string) => `advanced-${project}-${Date.now().toString(36)}`

test('the field offers the pages opened last until something is typed', async ({
  page,
  isMobile,
}, testInfo) => {
  const title = unique(testInfo.project.name)
  const visit = page.waitForResponse(
    (r) => r.url().endsWith('/visit') && r.request().method() === 'POST',
  )
  const { pageId } = await openOwnWorkspace(page, title, title)
  await visit
  const recent = page.getByTestId('search-recent')
  const opened = recent.locator(`[data-page-id="${pageId}"]`)
  await goToSearch(page)
  await expect(page.getByTestId('search-scopes')).toBeHidden()
  // Not the page that is open already. On a phone the list took its place, and it is offered as a way back.
  if (isMobile) await expect(opened).toBeVisible()
  else await expect(recent).toBeHidden()
  await page.goto('/')
  // The start page of a wide screen; a phone has the list there.
  await expect(page.getByTestId('recent-pages').or(page.getByTestId('home-list'))).toBeVisible()
  await goToSearch(page)
  await expect(opened).toBeVisible()

  await searchField(page).fill(title)
  await expect(recent).toBeHidden()
  await expect(page.getByRole('treeitem')).toHaveCount(1)
  // Who takes it away again wants the list, and not something over it.
  await page.getByTestId('search-clear').click()
  await expect(searchField(page)).toBeFocused()
  await expect(recent).toBeHidden()

  // Coming back to it offers them again, and a press on one opens it.
  await searchField(page).blur()
  await goToSearch(page)
  await opened.click()
  await expect(page).toHaveURL(new RegExp(`/p/${pageId}$`))
  await expect(recent).toBeHidden()
})

test('tags and commands are found in the same field', async ({ page }, testInfo) => {
  const title = unique(testInfo.project.name)
  const tagName = `${title}-tag`
  await openOwnWorkspace(page, title, title)
  await page.getByTestId('add-tag-button').click()
  await page.getByTestId('tags-field').fill(tagName)
  await page.getByRole('option', { name: `Create tag “${tagName}”` }).click()
  await page.keyboard.press('Escape')

  await goToSearch(page)
  await openAdvancedSearch(page)
  await page.getByRole('radio', { name: 'Tags' }).click()
  // Typing is next, without another press.
  await expect(searchField(page)).toBeFocused()
  await expect(page.getByRole('textbox', { name: 'Search tags' })).toBeFocused()
  await page.keyboard.type(tagName.toUpperCase())
  await page.getByTestId('search-tags').getByRole('link', { name: tagName }).click()
  await expect(page).toHaveURL(/\/tags\/[^/]+$/)
  await expect(page.getByLabel('Tag name')).toHaveValue(tagName)

  // The list of pages is back, and the advanced part is still there.
  await goToSearch(page)
  await expect(page.getByRole('radio', { name: 'Pages' })).toBeChecked()
  await expect(page.getByRole('treeitem')).toHaveCount(1)
  await page.getByRole('radio', { name: 'Commands' }).click()
  await page
    .getByTestId('search-commands')
    .getByRole('button', { name: /Create new page/ })
    .click()
  await expect(page).toHaveURL(/\/p\/[^/]+$/)
  await expect(page.getByTestId('page-title')).toBeFocused()
})

test('the command and new-page shortcuts open their intended actions', async ({
  page,
}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop')
  const name = unique(testInfo.project.name)
  await openOwnWorkspace(page, name, name)
  await page.goto('/')
  // Until the workspace is there the shortcuts have nothing to act on; the + is shown once it is.
  await expect(page.getByTestId('add-menu-button')).toBeVisible()

  await page.keyboard.press('Control+Alt+k')
  await expect(page.getByTestId('search-commands')).toBeVisible()
  await expect(page.getByRole('radio', { name: 'Commands' })).toBeChecked()
  await expect(searchField(page)).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('search-commands')).toBeHidden()
  // It was there for the commands only.
  await expect(page.getByTestId('search-scopes')).toBeHidden()

  await page.keyboard.press('Control+Alt+n')
  await expect(page.getByTestId('page-title')).toBeFocused()
})

test('tags that cannot be read say so with Try again, and the titles still work', async ({
  page,
}, testInfo) => {
  const title = unique(testInfo.project.name)
  await openOwnWorkspace(page, title, title)
  let fail = true
  await page.route('**/api/workspaces/*/tags', (route) =>
    fail && route.request().method() === 'GET'
      ? route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: '{"code":"server_error"}',
        })
      : route.continue(),
  )

  await goToSearch(page)
  await openAdvancedSearch(page)
  await page.getByRole('radio', { name: 'Tags' }).click()
  const failed = page.getByRole('alert').filter({ hasText: 'Tags could not be loaded.' })
  await expect(failed).toBeVisible()
  fail = false
  await failed.getByRole('button', { name: 'Try again' }).click()
  await expect(failed).toBeHidden()
  await expect(page.getByTestId('search-tags')).toContainText('No tags yet.')

  await page.getByRole('radio', { name: 'Pages' }).click()
  await searchField(page).fill(title)
  await expect(page.getByRole('treeitem')).toHaveCount(1)
})
