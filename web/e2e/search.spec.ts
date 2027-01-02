import type { Page } from '@playwright/test'
import { expect, test } from './fixtures'
import {
  chooseLanguage,
  backToPage,
  createPageNamed,
  csrf,
  goToSearch,
  openAdvancedSearch,
  pageIdOf,
  rowFor,
  searchField,
  trashFromMenu,
} from './helpers'

// Every project runs at the same moment on the same workspace, so each test searches for a word of its own.
const word = () => `zq${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`

const rows = (page: Page) => page.getByRole('treeitem')
/** What was found in texts and tags. */
const hits = (page: Page) => page.getByTestId('search-hits').getByRole('link')

async function makePage(page: Page, title: string) {
  await page.goto('/')
  const row = await createPageNamed(page, title)
  const id = await pageIdOf(row)
  await backToPage(page)
  return id
}

test('a page is found by its title while typing, marked, and opens with Enter', async ({
  page,
  isMobile,
}) => {
  const token = word()
  const title = `Alpha ${token} notes`
  const id = await makePage(page, title)
  await page.goto('/')

  await goToSearch(page)
  await searchField(page).pressSequentially(token)

  await expect(rows(page)).toHaveCount(1)
  await expect(rowFor(page, title).locator('mark')).toHaveText(token)

  await page.keyboard.press('Enter')
  if (isMobile) {
    // It puts the keyboard of the phone away, and the list has the room.
    await expect(rowFor(page, title)).toBeFocused()
    await rowFor(page, title).click()
  }
  await expect(page).toHaveURL(new RegExp(`/p/${id}$`))
  await expect(page.getByTestId('page-title')).toHaveValue(title)
})

test('case and accents do not matter, and half a word is enough', async ({ page }) => {
  const token = word()
  await makePage(page, `Café ${token}`)

  await goToSearch(page)
  await searchField(page).fill(`${token.slice(0, 9).toUpperCase()} CAFE`)

  await expect(rowFor(page, `Café ${token}`)).toBeVisible()
})

test('Ctrl+K goes to the search from inside the text, and Escape back to the caret', async ({
  page,
}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'a keyboard shortcut')
  const title = `Typing ${word()}`
  await makePage(page, title)
  const editor = page.getByTestId('editor').locator('.ProseMirror')
  await expect(editor).toHaveAttribute('contenteditable', 'true')
  await editor.click()
  await page.keyboard.type('some text')
  for (let i = 0; i < 'text'.length; i++) await page.keyboard.press('ArrowLeft')
  // The editor learns of the last key from an event that comes a moment later, and no person is as fast as this.
  await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => setTimeout(done))))

  await page.keyboard.press('Control+k')
  await expect(searchField(page)).toBeFocused()
  await page.keyboard.type(title)
  await expect(rows(page)).toHaveCount(1)
  await page.keyboard.press('Escape')
  await expect(searchField(page)).toHaveValue('')
  await page.keyboard.press('Escape')

  await expect(editor).toBeFocused()
  await page.keyboard.type('more ')
  await expect(editor).toHaveText('some more text')
})

test('the arrow keys go through what was found, and the search stays for the next page', async ({
  page,
}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'a keyboard')
  const token = word()
  const first = await makePage(page, `First ${token}`)
  const second = await makePage(page, `Second ${token}`)
  await page.goto('/')

  await goToSearch(page)
  await page.keyboard.type(token)
  await expect(rows(page)).toHaveCount(2)
  // Which one Enter opens is shown.
  await expect(rows(page).first().getByTestId('enter-hint')).toBeVisible()
  await page.keyboard.press('ArrowDown')
  await expect(rowFor(page, `First ${token}`)).toBeFocused()
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(new RegExp(`/p/${second}$`))

  await expect(rows(page)).toHaveCount(2)
  await page.keyboard.press('ArrowUp')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(new RegExp(`/p/${first}$`))
  await page.keyboard.press('ArrowUp')
  await expect(searchField(page)).toBeFocused()
  await expect(searchField(page)).toHaveValue(token)
})

test('what no title has is found by its tag, in the advanced part, which says when there is nothing', async ({
  page,
}) => {
  const tag = word()
  const title = `Tagged ${word()}`
  const id = await makePage(page, title)
  const tagged = await page.request.post(`/api/pages/${id}/tags`, {
    headers: await csrf(page),
    data: { add: [tag], remove: [] },
  })
  expect(tagged.ok()).toBe(true)
  await page.goto('/')

  await goToSearch(page)
  await searchField(page).fill(tag)
  await expect(page.getByTestId('tree-empty')).toContainText('No title has')
  await page.getByTestId('search-further').click()
  await expect(searchField(page)).toBeFocused()
  await expect(hits(page)).toHaveCount(1)
  await expect(hits(page)).toContainText(title)

  // By its title as well: then it is in the list above, and not twice.
  await searchField(page).fill(title)
  await expect(rows(page)).toHaveCount(1)
  await expect(page.getByTestId('search-note')).toHaveText('Nothing else found.')
  await searchField(page).fill('z')
  await expect(page.getByTestId('search-note')).toHaveText(
    'Type at least 2 letters to search the text too.',
  )

  // The advanced part is still open after a reload.
  await page.reload()
  await goToSearch(page)
  await searchField(page).fill(tag)
  await hits(page).click()
  await expect(page).toHaveURL(new RegExp(`/p/${id}$`))
  await expect(page.getByTestId('page-title')).toHaveValue(title)
})

test('the field can be used as soon as the workspace is there', async ({ page }) => {
  let answer = () => {}
  const held = new Promise<void>((resolve) => (answer = resolve))
  await page.route('**/api/workspaces', async (route) => {
    await held
    await route.continue()
  })
  await page.goto('/')
  const way = page.getByTestId('search-open').or(searchField(page))
  await expect(way).toBeVisible()
  await expect(way).toBeDisabled()

  // The click waits for it, as a person does who sees it is not ready yet.
  const there = goToSearch(page)
  answer()
  await there
})

test('a page in the trash is not found, by its title or by its tag', async ({ page }) => {
  const token = word()
  const title = `Doomed ${token}`
  const id = await makePage(page, title)
  const headers = await csrf(page)
  const tag = `tag${token}`
  await page.request.post(`/api/pages/${id}/tags`, { headers, data: { add: [tag], remove: [] } })

  await goToSearch(page)
  await openAdvancedSearch(page)
  await searchField(page).fill(tag)
  await expect(hits(page)).toHaveCount(1)
  await searchField(page).fill(title)
  await trashFromMenu(page, rowFor(page, title))
  await expect(rows(page)).toHaveCount(0)
  await searchField(page).fill(tag)
  await expect(page.getByTestId('search-note')).toHaveText('Nothing else found.')

  expect((await page.request.post(`/api/pages/${id}/restore`, { headers, data: {} })).ok()).toBe(
    true,
  )
  await page.goto('/')
  await goToSearch(page)
  await searchField(page).fill(tag)
  await expect(hits(page)).toHaveCount(1)
})

test('on a phone it is on the home screen: nothing runs off the side, and Pages ends it', async ({
  page,
}, testInfo) => {
  test.skip(testInfo.project.name === 'desktop', 'the phone viewports')
  const token = word()
  const title = `Phone ${token}`
  const id = await makePage(page, title)
  await page.goto('/')

  await goToSearch(page)
  await openAdvancedSearch(page)
  await searchField(page).fill(token)
  await expect(rowFor(page, title)).toBeVisible()
  expect(
    await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth),
  ).toBeLessThanOrEqual(0)
  // Safari zooms in on a field with smaller text, and does not zoom out again.
  expect(
    await searchField(page).evaluate((field) => parseFloat(getComputedStyle(field).fontSize)),
  ).toBeGreaterThanOrEqual(16)

  await rowFor(page, title).click()
  await expect(page.getByTestId('home-list')).toBeHidden()
  await expect(page).toHaveURL(new RegExp(`/p/${id}$`))

  // Not the right one? The others are still there, also for who goes back.
  await goToSearch(page)
  await expect(searchField(page)).toHaveValue(token)
  await rowFor(page, title).click()
  await expect(page).toHaveURL(new RegExp(`/p/${id}$`))
  await page.goBack()
  await expect(searchField(page)).toHaveValue(token)
  await expect(rowFor(page, title)).toBeVisible()

  await page.getByTestId('bar-pages').click()
  await expect(searchField(page)).toHaveCount(0)
  await expect(page.getByTestId('search-open')).toBeVisible()

  // The arrow beside the field does the same.
  await goToSearch(page)
  await searchField(page).fill(token)
  await page.getByTestId('search-close').click()
  await expect(searchField(page)).toHaveCount(0)
  await expect(page.getByTestId('search-open')).toBeFocused()
})

test('the search is in Dutch for someone who chose Dutch', async ({ page }, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'the language is the same on every device')
  await page.goto('/')
  await chooseLanguage(page, 'Nederlands')

  await page.keyboard.press('Control+k')

  await expect(page.getByRole('textbox', { name: 'Pagina’s zoeken' })).toBeFocused()
  await page.keyboard.type(`niets${word()}`)
  await expect(page.getByTestId('tree-empty')).toContainText('Geen titel met')
})
