import type { Locator, Page } from '@playwright/test'
import { ADMIN, SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { csrf, openOwnWorkspace, rowFor } from './helpers'

/**
 * A session without the mouse, on the desktop: every step is reached with Tab, the arrow keys, Enter, Escape and the
 * shortcuts of the app, and each says where the focus is. A control that cannot be reached, or is reached without
 * showing where the focus is, fails here.
 */
test.beforeEach(({}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'a keyboard-only run belongs on the desktop')
})

const unique = (name: string) =>
  `${name} ${Date.now().toString(36)}${Math.random().toString(36).slice(2, 5)}`

const isFocused = (target: Locator) => target.evaluate((el) => el === document.activeElement)

/** Presses Tab until the target has the focus; fails if it is not reached within `max` presses. */
async function tabTo(page: Page, target: Locator, max = 60) {
  for (let i = 0; i < max; i++) {
    if (await isFocused(target)) return
    await page.keyboard.press('Tab')
  }
  expect(await isFocused(target), `Tab reached ${target}`).toBe(true)
}

/** The focus shows: an outline of at least 2 pixels, or a ring drawn as a shadow. */
async function expectFocusShown(target: Locator) {
  const shown = await target.evaluate((el) => {
    const style = getComputedStyle(el)
    return (
      (style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 2) ||
      style.boxShadow !== 'none'
    )
  })
  const detail = await target.evaluate((el) => {
    const style = getComputedStyle(el)
    return `${el.tagName} ${style.outlineStyle} ${style.outlineWidth} ${el.matches(':focus-visible')} ${el.className}`
  })
  expect(shown, `the focus has an outline: ${detail}`).toBe(true)
}

test('signing in, and out again, with the keyboard alone', async ({ browser }) => {
  const context = await browser.newContext({ storageState: { cookies: [], origins: [] } })
  const page = await context.newPage()
  await page.goto('/login')

  const email = page.getByLabel('Email')
  const password = page.getByLabel('Password')
  await tabTo(page, email)
  await page.keyboard.type(ADMIN.email)
  await page.keyboard.press('Tab')
  await expect(password).toBeFocused()
  await page.keyboard.type(ADMIN.password)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()

  // The account menu opens with Enter on its button, and its items are reached by typing their first letters.
  const account = page.getByRole('button', { name: /account menu$/ })
  await tabTo(page, account)
  await expectFocusShown(account)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('menu')).toBeVisible()
  await page.keyboard.type('Sign')
  await expect(page.getByRole('menuitem', { name: 'Sign out', exact: true })).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  await context.close()
})

test('skip link, a new page, rename, move, search, typing, export, trash and restore', async ({
  page,
}) => {
  const title = unique('Walk')
  const renamed = unique('Renamed')
  await page.goto('/')
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()

  // 1. The first Tab is the skip link; it shows where the focus is and takes it to the page.
  await page.keyboard.press('Tab')
  const skip = page.getByTestId('skip-link')
  await expect(skip).toBeFocused()
  await expectFocusShown(skip)
  expect((await skip.boundingBox())!.width).toBeGreaterThan(40)
  await page.keyboard.press('Enter')
  await expect(page.locator('main')).toBeFocused()

  // 2. A new page: the + and the first thing it offers, the title field it gives the focus to, and Enter.
  const newPage = page.getByTestId('add-menu-button')
  await page.keyboard.press('Shift+Tab')
  await tabTo(page, newPage)
  await expectFocusShown(newPage)
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('add-page')).toBeFocused()
  await page.keyboard.press('Enter')
  const field = page.getByRole('textbox', { name: 'Page title' })
  await expect(field).toBeFocused()
  await page.keyboard.type(title)
  await page.keyboard.press('Enter')

  // The tab knows which page is open.
  await expect(page).toHaveTitle(`${title} – Inkpact`)

  // 3. The row in the tree: renamed with F2, and the tab's title follows.
  const row = page.locator('[role="treeitem"]').filter({ hasText: title }).first()
  await tabTo(page, row)
  await expectFocusShown(row)
  await page.keyboard.press('F2')
  const rename = page.locator('[role="treeitem"] input[type="text"]')
  await expect(rename).toBeFocused()
  await page.keyboard.press('ControlOrMeta+a')
  await page.keyboard.type(renamed)
  await page.keyboard.press('Enter')
  await expect(page).toHaveTitle(`${renamed} – Inkpact`)

  // 4. The row's menu with Shift+F10, an item by typing, and the move dialog, closed with Escape.
  const renamedRow = page.locator('[role="treeitem"]').filter({ hasText: renamed }).first()
  await tabTo(page, renamedRow)
  await page.keyboard.press('Shift+F10')
  await expect(page.getByRole('menu')).toBeVisible()
  await page.keyboard.type('Move')
  await expect(page.getByRole('menuitem', { name: 'Move to…', exact: true })).toBeFocused()
  await page.keyboard.press('Enter')
  const moveDialog = page.getByRole('dialog', { name: /Move/ })
  await expect(moveDialog).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(moveDialog).toBeHidden()

  // 5. Search with the shortcut, from the start page (as after a reload): the field has the focus, Enter opens the page.
  await page.goto('/')
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()
  await page.keyboard.press('ControlOrMeta+k')
  const search = page.getByRole('combobox', { name: 'Search pages' })
  await expect(search).toBeFocused()
  await page.keyboard.type(renamed.split(' ')[1]!)
  await expect(page.getByTestId('search-results').getByRole('option').first()).toBeVisible()
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('search-dialog')).toBeHidden()
  await expect(page).toHaveURL(/\/p\//)
  // The focus is on its row in the sidebar, and a screen reader hears which page opened.
  await expect(renamedRow).toBeFocused()
  await expectFocusShown(renamedRow)
  await expect(page.getByTestId('announcer')).toHaveText(`Opened: ${renamed}`)

  // 6. Typing in the page: to the title field and, with Enter, into the text.
  const titleField = page.getByTestId('page-title')
  await tabTo(page, titleField)
  await expectFocusShown(titleField)
  await page.keyboard.press('Enter')
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toBeFocused()
  await page.keyboard.type('Written without a mouse')
  await expect(body).toContainText('Written without a mouse')

  // 7. The export in the workspace's settings, by way of the account menu, starts a download. No other spec exports as the administrator: one at a time.
  const account = page.getByRole('button', { name: /account menu$/ })
  await tabTo(page, account)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('menu')).toBeVisible()
  await page.keyboard.type('Settings')
  await expect(page.getByTestId('settings-item')).toBeFocused()
  await page.keyboard.press('Enter')
  const tab = page
    .getByRole('navigation', { name: 'Parts of the settings' })
    .getByRole('link', { name: 'Workspace' })
  await tabTo(page, tab)
  await expectFocusShown(tab)
  await page.keyboard.press('Enter')
  const exporting = page.getByRole('button', { name: 'Export everything', exact: true })
  await expect(exporting).toBeVisible()
  // The tab bar stays, and the focus on it.
  await expect(tab).toBeFocused()
  await tabTo(page, exporting)
  await expectFocusShown(exporting)
  const [download] = await Promise.all([
    page.waitForEvent('download'),
    page.keyboard.press('Enter'),
  ])
  expect(download.suggestedFilename()).toMatch(/\.zip$/)

  // 8. Delete asks, and puts the row in the trash; the trash link opens the list, and Restore brings the page back.
  await tabTo(page, renamedRow)
  await page.keyboard.press('Delete')
  const confirm = page
    .getByTestId('trash-page-dialog')
    .getByRole('button', { name: 'Move to trash' })
  await tabTo(page, confirm)
  await expectFocusShown(confirm)
  await page.keyboard.press('Enter')
  await expect(page.locator('[role="treeitem"]').filter({ hasText: renamed })).toHaveCount(0)
  const trash = page.getByRole('link', { name: /Trash/ })
  await tabTo(page, trash)
  await expectFocusShown(trash)
  await page.keyboard.press('Enter')
  await expect(page).toHaveTitle('Trash – Inkpact')
  const restore = page.getByRole('button', { name: `Restore ${renamed}` })
  await tabTo(page, restore)
  await expectFocusShown(restore)
  await page.keyboard.press('Enter')
  await expect(page.locator('[role="treeitem"]').filter({ hasText: renamed })).toHaveCount(1)
})

test('the palette with the keyboard alone: its tabs, a command, the shortcut help, and the focus back where it was', async ({
  page,
}) => {
  await page.goto('/')
  const opener = page.getByTestId('search-row')
  await expect(opener).toBeVisible()
  await tabTo(page, opener)
  await page.keyboard.press('Enter')
  const dialog = page.getByTestId('search-dialog')
  await expect(page.getByRole('combobox', { name: 'Search pages' })).toBeFocused()

  // Back from the field to the tabs, which the arrow keys move between.
  const pagesTab = page.getByRole('tab', { name: 'Pages' })
  for (let i = 0; i < 5 && !(await isFocused(pagesTab)); i++) await page.keyboard.press('Shift+Tab')
  await expect(pagesTab).toBeFocused()
  await expectFocusShown(pagesTab)
  await page.keyboard.press('ArrowRight')
  await expect(page.getByRole('tab', { name: 'Tags' })).toHaveAttribute('aria-selected', 'true')
  await page.keyboard.press('ArrowRight')
  const commandsTab = page.getByRole('tab', { name: 'Commands' })
  await expect(commandsTab).toHaveAttribute('aria-selected', 'true')

  const commands = page.getByRole('combobox', { name: 'Search commands' })
  await tabTo(page, commands, 5)
  await page.keyboard.type('shortcut')
  await expect(page.getByRole('option')).toHaveCount(1)
  await page.keyboard.press('Enter')
  const back = page.getByRole('button', { name: 'Back to the palette' })
  await expect(back).toBeFocused()
  await expect(dialog).toContainText('Ctrl+Alt+N')
  await page.keyboard.press('Enter')
  await expect(commands).toBeFocused()

  await page.keyboard.press('Escape')
  await expect(dialog).toBeHidden()
  await expect(opener).toBeFocused()
})

test.describe('the list of pages and the text', () => {
  // A workspace of its own: in the shared one the rows of other tests come and go between these.
  test.use({ storageState: SOLO_STATE_FILE })

  test('from the text to the list with one key: a to-do ticked, a folder made, the page put in it, and back to the caret', async ({
    page,
  }) => {
    const { workspaceId, pageId } = await openOwnWorkspace(page, unique('Keys'), 'Letter')
    for (const title of ['Milk', 'Stamps']) {
      const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
        headers: await csrf(page),
        data: { title, parentId: null, isTodo: true },
      })
      expect(made.status()).toBe(201)
    }
    await page.reload()
    const title = page.getByTestId('page-title')
    const text = page.getByTestId('editor').locator('.ProseMirror')
    const letter = rowFor(page, 'Letter')
    await expect(rowFor(page, 'Stamps')).toBeVisible()
    await tabTo(page, title)
    await page.keyboard.press('Enter')
    await expect(text).toBeFocused()
    await page.keyboard.type('Dear reader')
    // The caret between the two words.
    for (let i = 0; i < 'reader'.length; i++) await page.keyboard.press('ArrowLeft')
    // The editor learns of the last key from an event that comes a moment later, and no person is as fast as this.
    await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => setTimeout(done))))

    // 1. One key to the row of the page that is open.
    await page.keyboard.press('F6')
    await expect(letter).toBeFocused()
    await expectFocusShown(letter)

    // 2. A to-do is ticked in the list; the focus stays in the list, on the one that took its place.
    await page.keyboard.type('mi')
    await expect(rowFor(page, 'Milk')).toBeFocused()
    await page.keyboard.press('Space')
    await expect(rowFor(page, 'Stamps')).toBeFocused()
    await expect(rowFor(page, 'Milk')).toBeHidden()

    // 3. A folder, made with the + above the list.
    const add = page.getByTestId('add-menu-button')
    for (let i = 0; i < 3 && !(await isFocused(add)); i++) await page.keyboard.press('Shift+Tab')
    await expect(add).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(page.getByTestId('add-page')).toBeFocused()
    await page.keyboard.type('Fol')
    await expect(page.getByTestId('add-folder')).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(page.getByRole('textbox', { name: 'Page title' })).toBeFocused()
    await page.keyboard.type('Post')
    await page.keyboard.press('Enter')
    const folder = rowFor(page, 'Post')
    await expect(folder).toBeFocused()

    // 4. The page goes into it, with the menu of its row, and its row has the focus when that is done.
    await page.keyboard.press('Home')
    await expect(letter).toBeFocused()
    await page.keyboard.press('Shift+F10')
    await expect(page.getByRole('menu')).toBeVisible()
    await page.keyboard.type('Move')
    await expect(page.getByRole('menuitem', { name: 'Move to…', exact: true })).toBeFocused()
    await page.keyboard.press('Enter')
    const dialog = page.getByRole('dialog', { name: /Move/ })
    await expect(dialog.getByRole('button', { name: 'Top level' })).toBeFocused()
    await page.keyboard.press('ArrowDown')
    await expect(dialog.getByRole('button', { name: 'Post' })).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(dialog).toBeHidden()
    // The folder opens for it, and the focus went along.
    await expect(letter).toHaveAttribute('aria-level', '2')
    await expect(letter).toBeFocused()

    // 5. Back to where the caret was, with the same key; and once more with Escape.
    await page.keyboard.press('F6')
    await expect(text).toBeFocused()
    await page.keyboard.type('patient ')
    await expect(text).toHaveText('Dear patient reader')
    await page.keyboard.press('F6')
    await expect(letter).toBeFocused()
    await page.keyboard.press('Escape')
    await expect(text).toBeFocused()
    await page.keyboard.type('and kind ')
    await expect(text).toHaveText('Dear patient and kind reader')
    await expect(page).toHaveURL(new RegExp(pageId))

    // 6. Zoomed in, or in a narrow window, the list is in the menu: the key opens and closes it.
    await page.setViewportSize({ width: 600, height: 700 })
    await expect(page.locator('aside')).toHaveCount(0)
    await text.focus()
    await page.keyboard.press('F6')
    await expect(page.getByTestId('mobile-menu')).toBeVisible()
    await expect(letter).toBeFocused()
    await page.keyboard.press('F6')
    await expect(page.getByTestId('mobile-menu')).toBeHidden()
    await expect(text).toBeFocused()
  })

  test('the buttons of a table and of a link, from the text and back', async ({ page }) => {
    await openOwnWorkspace(page, unique('Bars'), 'Plan')
    const text = page.getByTestId('editor').locator('.ProseMirror')
    await tabTo(page, page.getByTestId('page-title'))
    await page.keyboard.press('Enter')
    await expect(text).toBeFocused()

    await page.keyboard.type('/table')
    await expect(page.getByRole('option').first()).toBeVisible()
    await page.keyboard.press('Enter')
    await expect(text.locator('tr')).toHaveCount(3)
    await page.keyboard.press('Alt+F10')
    const above = page.getByTestId('table-addRowBefore')
    await expect(above).toBeFocused()
    await expectFocusShown(above)
    await page.keyboard.press('ArrowRight')
    await expect(page.getByTestId('table-addRowAfter')).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(text.locator('tr')).toHaveCount(4)
    await expect(text).toBeFocused()
    await page.keyboard.press('Alt+F10')
    await page.keyboard.press('End')
    await expect(page.getByTestId('table-deleteTable')).toBeFocused()
    await page.keyboard.press('Escape')
    await expect(text).toBeFocused()
    await page.keyboard.type('Kept')
    await expect(text.locator('td, th').filter({ hasText: 'Kept' })).toHaveCount(1)
  })

  test('the to-dos and the trash with the arrow keys: one stop for Tab, and no lost focus when a row goes', async ({
    page,
  }) => {
    const { workspaceId } = await openOwnWorkspace(page, unique('Lists'), 'Notes')
    const make = async (data: object) => {
      const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
        headers: await csrf(page),
        data: { parentId: null, ...data },
      })
      expect(made.status()).toBe(201)
      return ((await made.json()) as { page: { id: string } }).page.id
    }
    for (const title of ['Bread', 'Milk', 'Tea']) await make({ title, isTodo: true })
    for (const title of ['Old plan', 'Old list', 'Old idea']) {
      const gone = await page.request.post(`/api/pages/${await make({ title })}/trash`, {
        headers: await csrf(page),
        data: {},
      })
      expect(gone.ok()).toBe(true)
    }

    await page.goto('/todos')
    const main = page.locator('main')
    const box = (title: string) => main.getByRole('checkbox', { name: `Done: ${title}` })
    await tabTo(page, box('Bread'))
    await expectFocusShown(box('Bread'))
    await page.keyboard.press('ArrowDown')
    await expect(box('Milk')).toBeFocused()
    await page.keyboard.press('Space')
    await expect(box('Tea')).toBeFocused()
    await page.keyboard.press('Tab')
    await expect(page.getByTestId('todos-completed-toggle')).toBeFocused()
    await page.keyboard.press('Shift+Tab')
    await expect(box('Tea')).toBeFocused()
    await page.keyboard.press('ArrowRight')
    await expect(main.getByRole('link', { name: 'Tea' })).toBeFocused()
    await expectFocusShown(main.getByRole('link', { name: 'Tea' }))

    await page.goto('/trash')
    const rows = main.getByTestId('trash-list').getByRole('listitem')
    await expect(rows).toHaveCount(3)
    const first = rows.nth(0).getByRole('button', { name: /^Restore/ })
    await tabTo(page, first)
    await page.keyboard.press('ArrowRight')
    await expect(rows.nth(0).getByRole('button', { name: /^Delete now/ })).toBeFocused()
    await page.keyboard.press('ArrowDown')
    await expect(rows.nth(1).getByRole('button', { name: /^Delete now/ })).toBeFocused()
    // Deleted for good: asked first, and then the focus is on the row that took its place.
    await page.keyboard.press('Enter')
    const sure = page.getByRole('dialog').getByRole('button', { name: /^Delete/ })
    await tabTo(page, sure)
    await page.keyboard.press('Enter')
    await expect(rows).toHaveCount(2)
    await expect(rows.nth(1).getByRole('button', { name: /^Delete now/ })).toBeFocused()
    await page.keyboard.press('ArrowLeft')
    await page.keyboard.press('Enter')
    await expect(rows).toHaveCount(1)
    await expect(first).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(main.getByRole('heading', { level: 1 })).toBeFocused()
  })
})
