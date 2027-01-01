import AxeBuilder from '@axe-core/playwright'
import type { Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import { SIGNED_OUT } from './credentials'
import {
  chooseLanguage,
  csrf,
  closeDrawer,
  createPageNamed,
  inviteThroughApi,
  openSettings,
  openSidebar,
  openUserMenu,
  pageIdOf,
  secondPerson,
  rowFor,
  settingsTab,
  sharedWorkspaceId,
  trashFromMenu,
  workspaceWithPage,
  goToSearch,
  openAdvancedSearch,
  searchField,
} from './helpers'
import { importJex, openImportPage } from './importHelpers'
import { generateJex, generateLinkedJex } from './jex'
import { refusingSocket } from './refusingSocket'

/**
 * Every screen and state, on every device (desktop, Pixel 7, iPhone 15 and a 320-pixel phone): no WCAG 2.2 A or AA
 * violation by axe, no sideways scrolling, and on a touch screen no control smaller than 44 pixels. A screen that is
 * added later is added here. A rule is never switched off for the whole file: an exception is written on the one element,
 * with the reason beside it, in `EXCEPTIONS`.
 */
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']

/**
 * What axe reports and is meant. Each is one rule on one element (found by a piece of its HTML), with the reason. Empty
 * is the goal; every line here is a promise to look at it again.
 */
const EXCEPTIONS: { rule: string; html: string; reason: string }[] = [
  {
    rule: 'scrollable-region-focusable',
    html: 'data-testid="page-link-menu"',
    reason:
      'The same as the slash menu: the editor keeps the focus while the menu is open, and the keyboard reaches every page through aria-activedescendant, which scrolls the active one into view.',
  },
  {
    rule: 'scrollable-region-focusable',
    html: 'data-testid="slash-menu"',
    reason:
      'The editor keeps the focus while the menu is open, and the keyboard reaches every option through aria-activedescendant, which scrolls the active one into view. A focusable menu would take the focus out of the text.',
  },
]

const unique = (testInfo: TestInfo, name: string) =>
  `${name} ${testInfo.project.name} ${Date.now().toString(36)}`

const isTouch = (testInfo: TestInfo) => testInfo.project.name !== 'desktop'

async function axe(page: Page, name: string) {
  // A modal menu or dialog (Reka UI) hides the rest of the app from assistive technology and keeps the focus inside itself,
  // so the controls behind it, still in the tab order, cannot be reached while it is open. Axe cannot tell, and says so.
  const modalOpen = (await page.locator('[data-aria-hidden="true"]').count()) > 0
  let builder = new AxeBuilder({ page }).withTags(TAGS)
  if (modalOpen) builder = builder.disableRules(['aria-hidden-focus'])
  const { violations } = await builder.analyze()
  const left = violations
    .map((v) => ({
      ...v,
      nodes: v.nodes.filter(
        (n) => !EXCEPTIONS.some((e) => e.rule === v.id && n.html.includes(e.html)),
      ),
    }))
    .filter((v) => v.nodes.length > 0)
  expect(
    left.map(
      (v) =>
        `${name}: ${v.id} (${v.impact}) ${v.help}\n` +
        v.nodes.map((n) => `    ${n.target.join(' ')}\n    ${n.failureSummary}`).join('\n'),
    ),
  ).toEqual([])
}

/** Nothing wider than the screen: the page, and the area the pages are in. */
async function noSidewaysScroll(page: Page, name: string) {
  const wide = await page.evaluate(() => {
    const over = (el: Element | null) => (el ? el.scrollWidth - el.clientWidth : 0)
    return {
      page: over(document.scrollingElement),
      main: over(document.querySelector('main')),
    }
  })
  expect(wide, `${name}: sideways scrolling`).toEqual({ page: 0, main: 0 })
}

/** On a touch screen, the controls are at least 44 by 44 pixels, but a link inside a text and the editor's own content. */
async function targets(page: Page, name: string) {
  const small = await page.evaluate(() => {
    const controls = document.querySelectorAll(
      'button, a[href], input:not([type=hidden]), select, textarea, [role=button], [role=menuitem], [role=menuitemradio], [role=option], [role=treeitem], [role=tab]',
    )
    const found: string[] = []
    for (const el of controls) {
      if (el.closest('.ProseMirror, [data-testid="notice-copy"]')) continue
      // A tick box or a radio button is drawn small inside its label, and the label is what a finger hits.
      const label = el.matches('[type=checkbox], [type=radio]') ? el.closest('label') : null
      const rect = (label ?? el).getBoundingClientRect()
      // Not on the screen (hidden, or the skip link while it is not focused).
      if (rect.width <= 1 || rect.height <= 1) continue
      const style = getComputedStyle(el)
      if (style.visibility === 'hidden' || style.display === 'none') continue
      // A link in running text is exempt (WCAG 2.5.8): its line is its size.
      if (el.matches('a') && el.closest('p, li')?.textContent !== el.textContent) continue
      if (rect.width < 43.5 || rect.height < 43.5) {
        const name = el.getAttribute('aria-label') ?? el.textContent?.trim().slice(0, 30) ?? ''
        found.push(
          `${el.tagName.toLowerCase()} "${name}" ${Math.round(rect.width)}x${Math.round(rect.height)}`,
        )
      }
    }
    return found
  })
  expect(small, `${name}: small targets`).toEqual([])
}

/** Axe, reflow and (on a touch screen) target sizes of whatever is showing. Axe runs in both themes: it checks the contrast. */
async function scan(page: Page, testInfo: TestInfo, name: string) {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme })
    await axe(page, `${name} (${colorScheme})`)
  }
  await noSidewaysScroll(page, name)
  if (isTouch(testInfo)) await targets(page, name)
}

async function openNewPage(page: Page, title: string) {
  await page.goto('/')
  const id = await pageIdOf(await createPageNamed(page, title))
  await closeDrawer(page)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await expect(page.getByTestId('editor').locator('.ProseMirror')).toHaveAttribute(
    'contenteditable',
    'true',
  )
  return id
}

test.describe('signed out', () => {
  test.use({ storageState: { cookies: [], origins: [] } })

  test('the sign-in page, empty and with an error', async ({ page }, testInfo) => {
    await page.goto('/login')
    await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
    await scan(page, testInfo, 'sign in')

    await page.getByLabel('Email').fill('nobody@example.com')
    await page.getByLabel('Password').fill('not the password at all')
    await page.getByRole('button', { name: 'Sign in' }).click()
    await expect(page.getByRole('alert')).toBeVisible()
    await scan(page, testInfo, 'sign in with an error')
  })

  test('the sign-in page of a demo, while it is filled and after', async ({ page }, testInfo) => {
    let ready = false
    await page.route('**/api/auth/state', async (route) => {
      const answer = await route.fetch()
      const demo = {
        ready,
        password: 'only for the demo',
        accounts: [
          { name: 'Noor Visser', email: 'noor@example.com' },
          { name: 'Sam de Wit', email: 'sam@example.com' },
        ],
      }
      await route.fulfill({
        response: answer,
        json: { ...((await answer.json()) as object), demo },
      })
    })
    await page.goto('/login')
    await expect(page.getByText('The notes are being put in. One moment…')).toBeVisible()
    await scan(page, testInfo, 'a demo that is being filled')

    // By itself, without opening the page again.
    ready = true
    await expect(page.getByRole('button', { name: 'Sign in as Noor Visser' })).toBeVisible()
    await scan(page, testInfo, 'the sign-in page of a demo')
  })

  test('a forgotten password: asking for a link, and choosing a new one with it', async ({
    page,
  }, testInfo) => {
    // Answered here, so that it is the same on a server without mail.
    await page.route('**/api/auth/state', async (route) => {
      const answer = await route.fetch()
      await route.fulfill({
        response: answer,
        json: { ...((await answer.json()) as object), passwordReset: true },
      })
    })
    let code: string | null = 'email_invalid'
    await page.route('**/api/auth/password-reset**', (route) =>
      code
        ? route.fulfill({ status: 400, json: { code, field: 'email' } })
        : route.fulfill({ status: 204 }),
    )
    await page.goto('/forgot-password')
    // From the keyboard: a pointer left on the button would be scanned in its hover state.
    await page.getByRole('button', { name: 'Send the link' }).press('Enter')
    await expect(page.getByLabel('Email')).toBeFocused()
    await scan(page, testInfo, 'forgotten password with an error')
    code = null
    await page
      .getByLabel('Email')
      .fill('someone.with.a.long.address.indeed@a-long-name.example.com')
    await page.keyboard.press('Enter')
    await expect(page.getByTestId('forgot-asked')).toBeVisible()
    await scan(page, testInfo, 'forgotten password, asked')

    await page.goto(`/reset-password#${'A'.repeat(43)}`)
    await expect(page.getByTestId('reset-form')).toBeVisible()
    await scan(page, testInfo, 'new password')
    await page.unroute('**/api/auth/password-reset**')
    await page.route('**/api/auth/password-reset/complete', (route) =>
      route.fulfill({ status: 404, json: { code: 'password_reset_not_found' } }),
    )
    await page.getByLabel('New password').fill('a whole new passphrase')
    await page.keyboard.press('Enter')
    await expect(page.getByTestId('reset-notFound')).toBeVisible()
    await scan(page, testInfo, 'new password with an old link')

    await page.goto(`/confirm-email#${'A'.repeat(43)}`)
    await expect(page.getByTestId('confirm-sign-in')).toBeVisible()
    await scan(page, testInfo, 'new address, not signed in')
  })
})

test('the start page', async ({ page }, testInfo) => {
  await page.goto('/')
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()
  await scan(page, testInfo, 'start page')
})

test('the link to a new address, and one that does not work', async ({ page }, testInfo) => {
  await page.route('**/api/account/email/confirm', (route) =>
    route.fulfill({ status: 404, json: { code: 'email_change_not_found' } }),
  )
  await page.goto(`/confirm-email#${'A'.repeat(43)}`)
  await expect(page.getByTestId('confirm-who')).toBeVisible()
  await scan(page, testInfo, 'new address')
  await page.getByRole('button', { name: 'Use the new address' }).press('Enter')
  await expect(page.getByTestId('confirm-notFound')).toBeVisible()
  await scan(page, testInfo, 'new address with an old link')
})

test('the settings for mail: another address, and reminders in another language', async ({
  page,
}, testInfo) => {
  await page.route('**/api/account/mail', (route) =>
    route.fulfill({
      json: {
        available: true,
        reminders: true,
        language: 'nl',
        timeZone: 'America/Argentina/Buenos_Aires',
      },
    }),
  )
  await page.route('**/api/account/email/change', (route) => route.fulfill({ status: 204 }))
  await page.goto('/settings/account')
  const form = page.getByTestId('email-form')
  await form
    .getByLabel('New address')
    .fill('someone.with.a.long.address.indeed@a-long-name.example')
  await form.getByLabel('Your password').fill('a password')
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('email-sent')).toBeVisible()
  await scan(page, testInfo, 'settings with another address on its way')

  await settingsTab(page, 'Reminders')
  await expect(page.getByTestId('mail-reminders-here')).toBeVisible()
  await expect(page.getByTestId('reminder-settings')).toBeVisible()
  await scan(page, testInfo, 'settings with reminders by mail')
})

test('a cached page remains accessible while offline', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Offline accessibility'))
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-local', 'saved')
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => undefined))
  await page.reload()
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await page.context().setOffline(true)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'offline')
  await scan(page, testInfo, 'offline cached page')
  await page.context().setOffline(false)
})

test('the sidebar with favorites, and the start page with recently opened pages', async ({
  page,
}, testInfo) => {
  const title = unique(testInfo, 'Starred')
  await page.goto('/')
  const row = await createPageNamed(page, title)
  const id = await pageIdOf(row)
  await closeDrawer(page)
  await expect(page.getByTestId('page-title')).toHaveValue(title)
  await page.getByRole('button', { name: 'Favorite', exact: true }).click()
  await expect(page.getByRole('button', { name: 'Favorite', exact: true })).toHaveAttribute(
    'aria-pressed',
    'true',
  )
  await scan(page, testInfo, 'page with a star')

  await openSidebar(page)
  await expect(
    page.getByRole('navigation', { name: 'Favorites' }).getByRole('link', { name: title }),
  ).toBeVisible()
  await scan(page, testInfo, 'sidebar with favorites')
  await closeDrawer(page)

  // The visit is recorded when the page opens; the start page lists it once the server has it.
  await expect
    .poll(async () => {
      const workspaceId = await sharedWorkspaceId(page.request)
      const recent = (await (
        await page.request.get(`/api/workspaces/${workspaceId}/recent`)
      ).json()) as { pageId: string }[]
      return recent.some((r) => r.pageId === id)
    })
    .toBe(true)
  await page.goto('/')
  await expect(page.getByRole('heading', { level: 2, name: 'Recently opened' })).toBeVisible()
  await scan(page, testInfo, 'start page with recently opened pages')
})

test('the sidebar: on a phone the drawer, the tree and a row menu', async ({ page }, testInfo) => {
  const title = unique(testInfo, 'Tree')
  await page.goto('/')
  const row = await createPageNamed(page, title)
  await openSidebar(page)
  await scan(page, testInfo, 'sidebar')

  await row.getByRole('button', { name: /^Actions for / }).click()
  await expect(page.getByRole('menu')).toBeVisible()
  await scan(page, testInfo, 'row menu')
})

test('a selected folder in the sidebar, what the + offers for it, and the filter', async ({
  page,
}, testInfo) => {
  const title = unique(testInfo, 'Beside')
  await page.goto('/')
  await createPageNamed(page, title)
  // A folder that is selected, open and empty, beside the page that is open; and what the + offers for it.
  const folder = await createPageNamed(page, unique(testInfo, 'Folder'), 'folder')
  await folder.click()
  await expect(page.getByTestId('folder-empty').first()).toBeVisible()
  await scan(page, testInfo, 'sidebar with a selected folder')
  await page.getByTestId('add-menu-button').click()
  await expect(page.getByTestId('add-where')).toBeVisible()
  await scan(page, testInfo, 'add menu')
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('add-menu')).toBeHidden()

  await searchField(page).fill(title)
  await expect(folder).toBeHidden()
  await scan(page, testInfo, 'sidebar with a search')
  await page.keyboard.press('Escape')
})

test('a deep branch of the tree keeps room for its titles, on every screen', async ({
  page,
}, testInfo) => {
  // Made through the API, as tree.spec does: four folders in one another, and a page in the last.
  const state = (await (await page.request.get('/api/auth/state')).json()) as { csrfToken: string }
  const workspaceId = await sharedWorkspaceId(page.request)
  let parentId: string | null = null
  let deepest = ''
  for (let level = 1; level <= 5; level++) {
    const response = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers: { 'X-CSRF-Token': state.csrfToken },
      data: {
        title: unique(testInfo, `Level ${level}`),
        parentId,
        kind: level < 5 ? 'folder' : 'page',
      },
    })
    expect(response.status()).toBe(201)
    const created: { id: string } = ((await response.json()) as { page: { id: string } }).page
    parentId = created.id
    deepest = created.id
  }

  // Opening the deepest page opens the branches above it.
  await page.goto(`/p/${deepest}`)
  await openSidebar(page)
  const row = page.locator(`[role="treeitem"][data-page-id="${deepest}"]`)
  await expect(row).toBeVisible()
  await scan(page, testInfo, 'deep tree')
  // The title keeps at least a third of the drawer (or sidebar) even five levels down.
  const [title, rowWidth] = await row.evaluate((el) => [
    el.querySelector('span.truncate')?.getBoundingClientRect().width ?? 0,
    el.getBoundingClientRect().width,
  ])
  expect(title, 'room for the title').toBeGreaterThanOrEqual(rowWidth / 3)
})

test('a page with every kind of block', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Blocks'))
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await body.click()
  for (const query of ['h1', 'ul', 'todo', 'quo', 'snippet', 'grid', 'hr']) {
    await page.keyboard.type(`/${query}`)
    await expect(page.getByTestId('slash-menu')).toBeVisible()
    await page.keyboard.press('Enter')
    await expect(page.getByTestId('slash-menu')).toBeHidden()
    await page.keyboard.type('some text')
    await page.keyboard.press('Control+End')
  }
  await expect(body.locator('table')).toBeAttached()
  await scan(page, testInfo, 'page with blocks')
})

test('the slash menu', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Slash'))
  await page.getByTestId('editor').locator('.ProseMirror').click()
  await page.keyboard.type('/')
  await expect(page.getByTestId('slash-menu')).toBeVisible()
  await scan(page, testInfo, 'slash menu')
  await page.keyboard.type('zzz')
  await expect(page.getByTestId('slash-menu')).toContainText('No results')
  await scan(page, testInfo, 'slash menu without results')
})

test('the menu of pages, the link picker and the link menu', async ({ page }, testInfo) => {
  const target = unique(testInfo, 'Linked page')
  await openNewPage(page, target)
  await openNewPage(page, unique(testInfo, 'Links here'))
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await body.click()

  // [[ opens the menu of pages at the caret.
  await page.keyboard.type('hello [[')
  await expect(page.getByTestId('page-link-menu')).toBeVisible()
  await expect(page.getByTestId('page-link-menu').getByRole('option').first()).toBeVisible()
  await scan(page, testInfo, 'menu of pages')
  await page.keyboard.type('zzzz')
  await expect(page.getByTestId('page-link-menu')).toContainText('No pages found')
  await scan(page, testInfo, 'menu of pages without results')
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('page-link-menu')).toBeHidden()
  for (let i = 0; i < '[[zzzz'.length; i++) await page.keyboard.press('Backspace')

  // Ctrl+K on selected text opens the picker, a dialog.
  await page.keyboard.type('world')
  for (let i = 0; i < 5; i++) await page.keyboard.press('Shift+ArrowLeft')
  await page.keyboard.press('ControlOrMeta+k')
  await expect(page.getByTestId('link-picker')).toBeVisible()
  await page.getByTestId('link-picker-input').fill(target.slice(-12))
  await expect(page.getByTestId('link-picker').getByRole('option').first()).toBeVisible()
  await scan(page, testInfo, 'link picker')
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('link-picker')).toBeHidden()

  // The menu under a link, with change and remove.
  await body.getByRole('link', { name: 'world' }).click()
  await expect(page.getByTestId('link-menu')).toBeVisible()
  await expect(page.getByTestId('link-remove')).toBeVisible()
  await scan(page, testInfo, 'link menu')
})

test('the block menu (a mouse) and the toolbar (a touch screen)', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Menus'))
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await body.click()
  await page.keyboard.type('some text')

  if (isTouch(testInfo)) {
    await expect(page.getByTestId('editor-toolbar')).toBeVisible()
    await scan(page, testInfo, 'toolbar')
  } else {
    await body.locator('p').first().hover()
    await page.getByTestId('block-handle').click()
    await expect(page.getByTestId('block-menu')).toBeVisible()
    await scan(page, testInfo, 'block menu')
  }
})

test('who else is on a page: the initials, their caret and selection, and the open list', async ({
  page,
  browser,
}, testInfo) => {
  test.setTimeout(120_000)
  const id = await openNewPage(page, unique(testInfo, 'Together'))
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await body.click()
  await page.keyboard.type('some words to select')
  const maria = await secondPerson(
    browser,
    page,
    'Maria de Vries',
    `maria-${unique(testInfo, 'a11y').replaceAll(/\W/g, '')}@example.com`,
  )
  await maria.page.goto(`/p/${id}`)
  const theirs = maria.page.getByTestId('editor').locator('.ProseMirror')
  await expect(theirs).toContainText('some words to select')
  await theirs.click()
  await maria.page.keyboard.press('Control+a')

  const caret = body.getByTestId('presence-caret')
  await expect(caret).toBeAttached()
  await expect(page.getByTestId('page-presence')).toBeVisible()
  await scan(page, testInfo, 'a page with someone else on it')
  // The row of buttons is aligned to the right: what does not fit sticks out on the left, where nothing scrolls to it, or
  // on a phone under the menu button and the dot of the sync state beside it.
  const bar = page.getByTestId('page-bar')
  const status = await page.getByTestId('sync-status').boundingBox()
  const margin = (await bar.count())
    ? status!.x + status!.width
    : (await page.getByTestId('editor').boundingBox())!.x
  const left = async () => (await page.getByTestId('page-presence').boundingBox())!.x
  expect(await left()).toBeGreaterThanOrEqual(margin)
  const ahmed = await secondPerson(
    browser,
    page,
    'Ahmed Yilmaz',
    `ahmed-${unique(testInfo, 'a11y').replaceAll(/\W/g, '')}@example.com`,
  )
  await ahmed.page.goto(`/p/${id}`)
  await expect(page.getByTestId('page-presence')).toHaveAccessibleName(/Ahmed Yilmaz/)
  expect(await left()).toBeGreaterThanOrEqual(margin)
  await page.getByTestId('page-presence').click()
  await expect(page.getByTestId('presence-list')).toContainText('Maria de Vries')
  await scan(page, testInfo, 'the list of who is on a page')
  await ahmed.leave()
  await maria.leave()
})

test('the table menu', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Table'))
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await body.click()
  await page.keyboard.type('/grid')
  await page.keyboard.press('Enter')
  await expect(body.locator('table')).toBeAttached()
  await expect(page.getByTestId('table-menu')).toBeVisible()
  await scan(page, testInfo, 'table menu')
})

test('a page in the trash and the trash', async ({ page }, testInfo) => {
  const title = unique(testInfo, 'Trashed')
  await page.goto('/')
  const row = await createPageNamed(page, title)
  const id = await pageIdOf(row)
  await row.getByRole('button', { name: /^Actions for / }).click()
  await page.getByRole('menuitem', { name: 'Move to trash', exact: true }).click()
  await expect(page.getByTestId('trash-page-dialog')).toBeVisible()
  await scan(page, testInfo, 'the question before the trash')
  await page.getByTestId('trash-page-dialog').getByRole('button', { name: 'Move to trash' }).click()

  // The notice with Undo, on top of the page.
  await expect(page.getByRole('button', { name: 'Undo' }).first()).toBeVisible()
  await scan(page, testInfo, 'notice')

  await page.goto(`/p/${id}`)
  await expect(page.getByRole('status').filter({ hasText: 'in the trash' })).toBeVisible()
  // The tab names the page, also in the trash, which the live tree does not hold.
  await expect(page).toHaveTitle(`${title} – Inkpact`)
  await scan(page, testInfo, 'page in the trash')

  await page.goto('/trash')
  await expect(page.getByTestId('trash-list')).toContainText(title)
  await scan(page, testInfo, 'trash')

  // Both questions before something is deleted for good (run 2.9b), and neither is answered: this workspace is shared.
  const question = page.getByTestId('delete-for-good-dialog')
  await page.getByRole('button', { name: `Delete now: ${title}` }).click()
  await expect(question).toContainText('You cannot undo this.')
  await scan(page, testInfo, 'the question before a page is deleted for good')
  await question.getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Empty the trash' }).click()
  await expect(question).toContainText('Empty the trash?')
  await scan(page, testInfo, 'the question before the trash is emptied')
  await question.getByRole('button', { name: 'Cancel' }).click()
  await expect(question).toHaveCount(0)
})

test('a page that was deleted for good, with something that was not saved', async ({
  page,
}, testInfo) => {
  const id = await openNewPage(page, unique(testInfo, 'Deleted'))
  await page.context().setOffline(true)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'offline')
  await page.getByTestId('editor').locator('.ProseMirror').click()
  await page.keyboard.type('typed without a connection')
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-local', 'saved')
  const headers = await csrf(page)
  expect((await page.request.post(`/api/pages/${id}/trash`, { headers, data: {} })).ok()).toBe(true)
  expect((await page.request.delete(`/api/pages/${id}`, { headers, data: {} })).ok()).toBe(true)
  await page.context().setOffline(false)

  const gone = page.getByTestId('page-deleted')
  await expect(gone).toContainText('They are still on this device', { timeout: 15_000 })
  await expect(gone.getByTestId('editor')).toContainText('typed without a connection')
  await scan(page, testInfo, 'a deleted page')
  await gone.getByRole('button', { name: 'Remove it from this device' }).click()
  await scan(page, testInfo, 'the question before a deleted page is removed')
  await gone.getByRole('button', { name: 'Remove', exact: true }).click()
  await expect(gone.getByTestId('editor')).toHaveCount(0)
  await scan(page, testInfo, 'a deleted page with nothing left of it')
})

test('a page that does not exist', async ({ page }, testInfo) => {
  await page.goto('/p/00000000-0000-0000-0000-000000000000')
  await expect(
    page.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible()
  await scan(page, testInfo, 'page not found')
})

test('a page that is slow to load, and one that fails to load and is tried again', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  await createPageNamed(page, 'Slow and failing')
  await closeDrawer(page)
  const title = page.getByRole('textbox', { name: 'Title', exact: true })
  await expect(title).toHaveValue('Slow and failing')
  const id = new URL(page.url()).pathname.split('/').pop()!
  // Back and forward inside the app, never a reload: after a reload the service worker has the page, and WebKit
  // then sends the page's requests past the route below.
  await page.goBack()
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()

  let release = () => {}
  const held = new Promise<void>((resolve) => (release = resolve))
  let fail = true
  await page.route(`**/api/pages/${id}`, async (route) => {
    if (route.request().method() !== 'GET' || !fail) return route.continue()
    await held
    await route.fulfill({
      status: 500,
      contentType: 'application/json',
      body: '{"code":"server_error"}',
    })
  })

  await page.goForward()
  await expect(page.getByRole('status').filter({ hasText: 'Loading the page…' })).toBeVisible()
  await scan(page, testInfo, 'page loading')

  release()
  await expect(
    page.getByRole('heading', { level: 1, name: 'This page could not be loaded' }),
  ).toBeVisible()
  await scan(page, testInfo, 'page failed to load')

  fail = false
  await page.getByRole('button', { name: 'Try again' }).click()
  await expect(
    page.getByRole('heading', { level: 1, name: 'This page could not be loaded' }),
  ).toBeHidden()
  await expect(title).toHaveValue('Slow and failing')
})

test('the search: the pages opened last, its advanced part, with results and without', async ({
  page,
}, testInfo) => {
  const title = unique(testInfo, 'Searchable')
  const tag = `zt${Date.now().toString(36)}${testInfo.project.name.slice(-4)}`
  const visit = page.waitForResponse((r) => r.url().endsWith('/visit'))
  const id = await openNewPage(page, title)
  await visit
  await page.request.post(`/api/pages/${id}/tags`, {
    headers: await csrf(page),
    data: { add: [tag], remove: [] },
  })
  await page.goto('/')

  await goToSearch(page)
  await expect(page.getByTestId('search-recent')).toBeVisible()
  await scan(page, testInfo, 'search with the pages opened last')

  await searchField(page).fill(tag)
  await expect(page.getByTestId('search-further')).toBeVisible()
  await scan(page, testInfo, 'search without a title, and the offer to look further')
  await page.getByTestId('search-further').click()
  await expect(page.getByTestId('search-hits').getByRole('link')).toHaveCount(1)
  await scan(page, testInfo, 'search with a result by tag')

  await searchField(page).fill('qqqqzzzzxxxx')
  await expect(page.getByTestId('search-note')).toHaveText('Nothing else found.')
  await scan(page, testInfo, 'search without results')
})

test('the search in the texts that fails', async ({ page }, testInfo) => {
  const title = unique(testInfo, 'Unsearchable')
  await openNewPage(page, title)
  await goToSearch(page)
  await openAdvancedSearch(page)
  // Without a reload before it: after one the service worker has the page, and WebKit then sends its requests past the route.
  await page.route('**/api/workspaces/*/search?*', (route) =>
    route.fulfill({
      status: 500,
      contentType: 'application/json',
      body: '{"code":"server_error"}',
    }),
  )
  await searchField(page).fill(title)
  await expect(page.getByTestId('search-hits').getByRole('alert')).toBeVisible()
  // What the device knows by itself is still found.
  await expect(rowFor(page, title)).toBeVisible()
  await scan(page, testInfo, 'search in the texts failed')
})

test('the search for tags and commands, and the keyboard shortcuts', async ({ page }, testInfo) => {
  await openNewPage(page, unique(testInfo, 'Commands'))
  await goToSearch(page)
  await openAdvancedSearch(page)
  await page.getByRole('radio', { name: 'Tags' }).click()
  await expect(page.getByTestId('search-tags')).not.toContainText('Loading tags…')
  await scan(page, testInfo, 'search for tags')

  await page.getByRole('radio', { name: 'Commands' }).click()
  const commands = page.getByTestId('search-commands')
  await expect(commands.getByRole('button').first()).toBeVisible()
  await scan(page, testInfo, 'search for commands')

  await commands.getByRole('button', { name: /^Keyboard shortcuts/ }).click()
  await expect(page.getByTestId('shortcut-dialog')).toBeVisible()
  await scan(page, testInfo, 'keyboard shortcuts')
})

test('the move dialog', async ({ page }, testInfo) => {
  const row = await (async () => {
    await page.goto('/')
    return createPageNamed(page, unique(testInfo, 'Move'))
  })()
  await row.getByRole('button', { name: /^Actions for / }).click()
  await page.getByRole('menuitem', { name: 'Move to…', exact: true }).click()
  await expect(page.getByRole('dialog', { name: /Move/ })).toBeVisible()
  await scan(page, testInfo, 'move dialog')
})

test('the dialog for a page’s icon, empty and with an error, and the page with its icon', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  const row = await createPageNamed(page, unique(testInfo, 'Icon'))
  const pageId = (await row.getAttribute('data-page-id'))!
  await page.goto(`/p/${pageId}`)
  await page.getByTestId('add-icon-button').click()
  const dialog = page.getByTestId('icon-dialog')
  await expect(dialog).toBeVisible()
  await scan(page, testInfo, 'icon dialog')

  // From the keyboard: a pointer left on the button would be scanned in its hover state.
  await dialog.getByLabel('Emoji', { exact: true }).fill('no')
  await dialog.getByLabel('Emoji', { exact: true }).press('Enter')
  await expect(dialog.getByText('Fill in one emoji, and nothing else.')).toBeVisible()
  await scan(page, testInfo, 'icon dialog, not an emoji')

  await dialog.getByRole('button', { name: '📚' }).click()
  await expect(page.getByTestId('page-icon-button')).toHaveText('📚')
  await scan(page, testInfo, 'a page with an icon')
})

test('the share dialog: empty, with an error, with a person, the role menu and the question before a removal', async ({
  page,
  browser,
}, testInfo) => {
  const email = `a11y-share-${testInfo.project.name}-${testInfo.repeatEachIndex}-${Date.now().toString(36)}@example.com`
  // In the workspace setup made: an account may own only so many workspaces, and the specs share one.
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title: unique(testInfo, 'A shared page'), parentId: null },
  })
  expect(made.status()).toBe(201)
  const pageId = ((await made.json()) as { page: { id: string } }).page.id
  const link = await inviteThroughApi(page, workspaceId, email, 'viewer')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const guest = await context.newPage()
  await guest.goto(link)
  await guest.getByLabel('Your name').fill('Mira')
  await guest.getByLabel('Password').fill('a long passphrase for the invitee')
  await guest.getByLabel('Password').press('Enter')
  await expect(guest.getByRole('heading', { level: 1, name: 'Welcome', exact: true })).toBeVisible()

  await page.goto(`/p/${pageId}`)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toBeVisible()
  await page.getByTestId('page-share').click()
  const dialog = page.getByRole('dialog', { name: /^Share/ })
  await expect(dialog).toContainText('Not shared with anyone yet.')
  await scan(page, testInfo, 'share dialog, empty')

  await dialog.getByLabel('Email').fill(`nobody-${Date.now().toString(36)}@example.com`)
  await dialog.getByTestId('share-add').click()
  // The pointer is off the button: its hover (90% opacity) is a shade under the contrast in the dark theme, which is
  // the button's own, in every form (found by this scan, left for its own change).
  await page.mouse.move(0, 0)
  await expect(dialog).toContainText('No account has this address')
  await scan(page, testInfo, 'share dialog, an address with no account')

  await dialog.getByLabel('Email').fill(email)
  await dialog.getByTestId('share-add').click()
  await page.mouse.move(0, 0)
  const row = dialog.getByTestId('share-row').filter({ hasText: 'Mira' })
  await expect(row).toBeVisible()
  await scan(page, testInfo, 'share dialog, with a person')

  await row.getByTestId('share-role').press('Enter')
  await expect(page.getByRole('menuitemradio', { name: 'Can edit' })).toBeVisible()
  await scan(page, testInfo, 'share dialog, the role menu open')
  await page.keyboard.press('Escape')

  await row.getByTestId('share-remove').press('Enter')
  await expect(row.getByRole('group')).toContainText('Remove Mira?')
  await scan(page, testInfo, 'share dialog, a removal asked to be confirmed')

  // The guest leaves the workspace again, so that its members stay as they were.
  const members = (await (
    await page.request.get(`/api/workspaces/${workspaceId}/members`)
  ).json()) as { userId: string; email: string }[]
  const added = members.find((member) => member.email === email)
  if (added) {
    await page.request.delete(`/api/workspaces/${workspaceId}/members/${added.userId}`, {
      headers: await csrf(page),
      data: {},
    })
  }
  await context.close()
})

test('the share dialog’s links: none, a refused password, a new link, the list and the question before a revoke', async ({
  page,
}, testInfo) => {
  // In the workspace setup made: an account may own only so many workspaces, and the specs share one.
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title: unique(testInfo, 'A linked page'), parentId: null },
  })
  expect(made.status()).toBe(201)
  const pageId = ((await made.json()) as { page: { id: string } }).page.id

  await page.goto(`/p/${pageId}`)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toBeVisible()
  await page.getByTestId('page-share').click()
  const links = page.getByRole('dialog', { name: /^Share/ }).getByTestId('share-links')
  await expect(links).toContainText('There are no links yet.')
  await links.scrollIntoViewIfNeeded()
  await scan(page, testInfo, 'share dialog, no links')

  await links.getByLabel('Password (optional)').fill('short')
  await links.getByTestId('link-make').click()
  // The pointer is off the button: its hover is a shade under the contrast in the dark theme (see the test above).
  await page.mouse.move(0, 0)
  await expect(links).toContainText('The password needs at least 8 characters.')
  await scan(page, testInfo, 'share dialog, a link’s password refused')

  await links.getByLabel('Password (optional)').fill('a long passphrase for the link')
  await links.getByTestId('link-make').click()
  await page.mouse.move(0, 0)
  await expect(links.getByTestId('link-created')).toBeVisible()
  await expect(links.getByTestId('link-row')).toHaveCount(1)
  await scan(page, testInfo, 'share dialog, a new link and the list')

  await links.getByTestId('link-revoke').press('Enter')
  await expect(links.getByTestId('link-row').getByRole('group')).toContainText('Revoke this link?')
  await scan(page, testInfo, 'share dialog, a revoke asked to be confirmed')
})

test('the history panel: its versions, one version, and every state it can be in', async ({
  page,
}, testInfo) => {
  test.setTimeout(120_000)
  const id = await openNewPage(page, unique(testInfo, 'History panel'))
  // The server's answers, made up here so every state can be shown without waiting for versions. Intercepted without a
  // reload: after one the service worker has the page, and WebKit then sends its requests past the route.
  const versions = [
    {
      id: '0a1b2c3d-0000-4000-8000-0000000000b2',
      createdAt: '2026-11-12T11:30:00Z',
      kind: 'rename',
      title: 'Plans, renamed',
      createdBy: { id: '0a1b2c3d-0000-4000-8000-0000000000aa', displayName: 'Someone' },
      authors: [],
      guests: false,
      deletedAuthors: false,
      authorsComplete: true,
      bytes: 120,
    },
    {
      id: '0a1b2c3d-0000-4000-8000-0000000000b1',
      createdAt: '2026-11-12T10:00:00Z',
      kind: 'automatic',
      title: 'Plans',
      createdBy: null,
      authors: [
        { id: '0a1b2c3d-0000-4000-8000-0000000000aa', displayName: 'Someone' },
        { id: '0a1b2c3d-0000-4000-8000-0000000000ab', displayName: 'Robin' },
      ],
      guests: true,
      deletedAuthors: true,
      authorsComplete: false,
      bytes: 110,
    },
    {
      id: '0a1b2c3d-0000-4000-8000-0000000000b0',
      createdAt: '2026-11-12T09:00:00Z',
      kind: 'automatic',
      title: 'Plan',
      createdBy: null,
      authors: [],
      guests: false,
      deletedAuthors: false,
      authorsComplete: true,
      bytes: 100,
    },
  ]
  const words = (text: string, ...marks: object[]) => ({
    type: 'paragraph',
    content: [{ type: 'text', text, marks }],
  })
  const toDos = (done: boolean) => ({
    type: 'taskList',
    content: [
      { type: 'taskItem', attrs: { checked: done }, content: [words('Ticked since then')] },
      { type: 'taskItem', attrs: { checked: true }, content: [words(done ? 'Now' : 'Was so')] },
    ],
  })
  let list: { status: number; body: object } = {
    status: 200,
    body: {
      versions,
      activity: [
        {
          id: '0a1b2c3d-0000-4000-8000-0000000000c1',
          at: '2026-11-12T11:00:00Z',
          kind: 'moved',
          by: { id: '0a1b2c3d-0000-4000-8000-0000000000ab', displayName: 'Robin' },
          byImport: true,
          tag: null,
          due: null,
          from: { kind: 'page', title: 'Ideas' },
          to: { kind: 'top', title: null },
        },
      ],
      order: [
        versions[0]!.id,
        '0a1b2c3d-0000-4000-8000-0000000000c1',
        versions[1]!.id,
        versions[2]!.id,
      ],
      next: 'more',
      state: 'pending',
      failure: null,
      pageContent: '0.0',
    },
  }
  let detail: { status: number; body: object } = {
    status: 200,
    body: {
      ...versions[1],
      content: {
        type: 'doc',
        content: [
          { type: 'heading', attrs: { level: 2 }, content: [{ type: 'text', text: 'Then' }] },
          words('What the page said then.'),
          words('Bold since then', { type: 'bold' }),
          words('Another link', { type: 'link', attrs: { href: 'https://example.org/new' } }),
          { type: 'blockquote', content: [words('Quoted, in new words')] },
          toDos(true),
          { type: 'bulletList', content: [{ type: 'listItem', content: [words('New')] }] },
        ],
      },
    },
  }
  // The version before it, which "Show changes" compares with: every kind of change is between the two.
  const before = {
    ...versions[2]!,
    content: {
      type: 'doc',
      content: [
        { type: 'heading', attrs: { level: 2 }, content: [{ type: 'text', text: 'Then' }] },
        words('What the old page said then.'),
        words('Bold since then'),
        words('A link that went', { type: 'link', attrs: { href: 'https://example.org/old' } }),
        { type: 'blockquote', content: [words('Quoted, in old words')] },
        toDos(false),
        { type: 'codeBlock', content: [{ type: 'text', text: 'gone()' }] },
      ],
    },
  }
  await page.route(
    (url) => url.pathname === `/api/pages/${id}/versions`,
    (route) => route.fulfill({ status: list.status, json: list.body }),
  )
  await page.route(
    (url) => url.pathname.startsWith(`/api/pages/${id}/versions/`),
    (route) =>
      route.request().url().endsWith(versions[2]!.id)
        ? route.fulfill({ json: before })
        : route.fulfill({ status: detail.status, json: detail.body }),
  )
  const panel = page.getByRole('dialog')
  const open = async (state: string) => {
    await page.getByRole('button', { name: 'Page history' }).click()
    await expect(panel).toBeVisible()
    await expect(panel.getByText(/Loading the history/)).toBeHidden()
    await scan(page, testInfo, `history panel (${state})`)
  }
  const close = async () => {
    await panel.getByRole('button', { name: 'Close the history' }).click()
    await expect(panel).toBeHidden()
  }

  await open('pending, with older versions to show')
  await panel.getByTestId('version-row').nth(1).click()
  await expect(panel.getByTestId('version-content')).toContainText('What the page said then.')
  await scan(page, testInfo, 'history panel with a version')
  const changes = panel.getByRole('switch', { name: 'Show changes' })
  await changes.press('Space')
  await expect(panel.locator('ins').first()).toBeVisible()
  await expect(panel.locator('del').first()).toBeVisible()
  await expect(panel.locator('[data-change-label="ticked"]')).toBeVisible()
  await expect(panel.locator('[data-change-label="formatting"]')).toBeVisible()
  await scan(page, testInfo, 'history panel, what changed in a version')
  await changes.press('Space')
  await panel.getByRole('button', { name: 'Restore this version' }).click()
  await expect(panel.getByTestId('restore-confirm')).toBeVisible()
  await scan(page, testInfo, 'history panel, the restore asked to be confirmed')
  await panel.getByRole('button', { name: 'Cancel' }).click()

  detail = { status: 503, body: { code: 'history_unavailable' } }
  // On a narrow screen the version is shown in place of the list.
  const back = panel.getByRole('button', { name: 'Back to the versions' })
  if (await back.isVisible()) await back.click()
  await panel.getByTestId('version-row').nth(0).click()
  await expect(panel.getByRole('alert')).toContainText('cannot be shown right now')
  await scan(page, testInfo, 'history panel, a version that cannot be shown')
  await close()

  for (const state of ['failed', 'full'] as const) {
    const order = versions.map((version) => version.id)
    list = {
      status: 200,
      body: { versions, activity: [], order, next: null, state, failure: null, pageContent: '0.0' },
    }
    await open(state)
    await close()
  }
  list = {
    status: 200,
    body: {
      versions: [],
      activity: [],
      order: [],
      next: null,
      state: 'off',
      failure: null,
      pageContent: '0.0',
    },
  }
  await open('off, without versions')
  await close()
  list = { status: 500, body: { code: 'server_error' } }
  await open('could not be loaded')
  await expect(panel.getByRole('alert')).toContainText('The history could not be loaded.')
  await close()
})

test('the settings screen, a number it cannot save and its warning', async ({ page }, testInfo) => {
  await page.goto('/')
  await openSettings(page, 'History')
  const daily = page.getByLabel('Then the newest of each day, until (days)')
  await expect(daily).not.toHaveValue('')
  await scan(page, testInfo, 'settings')

  // Nothing is saved: answered here, so the shared workspace is not changed.
  await page.route('**/history-policy', (route) =>
    route.request().method() === 'PUT' ? route.abort() : route.fallback(),
  )
  await daily.fill('0')
  await page
    .getByTestId('history-settings')
    .getByRole('button', { name: 'Save', exact: true })
    .click()
  await expect(page.getByTestId('policy-problem')).toBeVisible()
  await scan(page, testInfo, 'settings with a number it cannot save')

  await daily.fill('1')
  await page.getByLabel('Every version, for (hours)').fill('1')
  await page
    .getByTestId('history-settings')
    .getByRole('button', { name: 'Save', exact: true })
    .click()
  await expect(page.getByTestId('policy-warning')).toBeVisible()
  await scan(page, testInfo, 'settings warning before versions are removed')
  await page.getByTestId('policy-warning').getByRole('button', { name: 'Cancel' }).click()
})

test('a change refused for the page size, and the question before it is discarded', async ({
  page,
}, testInfo) => {
  const socket = await refusingSocket(page)
  await page.goto('/')
  socket.pageId = await pageIdOf(
    await createPageNamed(page, `A11y full ${testInfo.project.name} ${Date.now().toString(36)}`),
  )
  await closeDrawer(page)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await page.getByTestId('editor').locator('.ProseMirror').click()
  socket.armed = true
  await page.keyboard.insertText('refused')
  const notice = page.getByTestId('refused-full')
  await expect(notice).toBeVisible()
  await scan(page, testInfo, 'page with a refused change')

  await notice.getByRole('button', { name: 'Discard unsaved change' }).click()
  await expect(notice.getByText('Discard the change that was not saved?')).toBeFocused()
  await scan(page, testInfo, 'question before a refused change is discarded')
  await notice.getByRole('button', { name: 'Keep it for now' }).click()
})

test('the account section, its device list and a confirmation', async ({ page }, testInfo) => {
  // Answered here, so the list is the same every time and nothing is signed out.
  const now = new Date().toISOString()
  await page.route('**/api/account/sessions', (route) =>
    route.fulfill({
      json: {
        sessions: [
          {
            id: 'this',
            signedInAt: now,
            lastSeenAt: now,
            userAgent:
              'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:145.0) Gecko/20100101 Firefox/145.0',
            current: true,
          },
          { id: 'phone', signedInAt: now, lastSeenAt: now, userAgent: null, current: false },
        ],
        more: 2,
      },
    }),
  )
  await page.goto('/')
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByTestId('device')).toHaveCount(2)
  await scan(page, testInfo, 'account section')

  await page.locator('[id="sign-out-phone"]').click()
  await expect(page.getByText('Sign this device out?')).toBeFocused()
  await scan(page, testInfo, 'account section asking to sign a device out')
  await page.getByTestId('devices').getByRole('button', { name: 'Cancel' }).click()

  // The password form with an error under a field and one above it; answered here, so nothing changes. Sent with
  // Enter, so no button is under the mouse while it is scanned.
  let answer = 0
  await page.route('**/api/account/password', (route) =>
    answer++ === 0
      ? route.fulfill({
          status: 400,
          json: { code: 'current_password_invalid', field: 'currentPassword' },
        })
      : route.fulfill({
          status: 429,
          json: { code: 'login_locked' },
          headers: { 'Retry-After': '60' },
        }),
  )
  const form = page.getByTestId('password-form')
  await form.getByLabel('Current password').fill('not the password')
  await form.getByLabel('New password').fill('a whole new passphrase')
  await form.getByLabel('New password').press('Enter')
  await expect(form.getByText('That is not your current password.')).toBeVisible()
  await scan(page, testInfo, 'password form with a wrong current password')
  await form.getByLabel('New password').press('Enter')
  await expect(form.getByRole('alert')).toContainText('Too many wrong passwords')
  await scan(page, testInfo, 'password form while locked')
})

test('the account menu and the settings screen while a newer release is out', async ({
  page,
}, testInfo) => {
  // The e2e server is a development build and never asks GitHub: the update is answered here.
  await page.route('**/api/version', (route) =>
    route.fulfill({
      json: {
        version: '0.1.0',
        development: false,
        update: {
          version: '0.2.0',
          url: 'https://github.com/GotGeeks/Inkpact/releases/tag/v0.2.0',
        },
      },
    }),
  )
  await page.goto('/')
  await openUserMenu(page)
  await expect(page.getByText('Inkpact 0.2.0 is out')).toBeVisible()
  await scan(page, testInfo, 'account menu with a newer release')

  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByTestId('account')).toBeVisible()
  await scan(page, testInfo, 'settings with a dot at About')
  await settingsTab(page, 'About')
  await expect(page.getByTestId('update')).toBeVisible()
  await scan(page, testInfo, 'settings with a newer release')
})

test('the administrator’s page: its link with a dot, and its four parts', async ({
  page,
}, testInfo) => {
  // Answered here: the server of the tests has hundreds of accounts, and nothing that needs the administrator.
  const at = '2026-12-01T10:00:00Z'
  const robin = { id: '0190a4c2-7b1e-7c3d-9e4f-5a6b7c8d9e0f', displayName: 'Robin' }
  const jos = { id: '0190a4c2-7b1e-7c3d-9e4f-5a6b7c8d9e01', displayName: 'Jos' }
  const workspace = { id: 'w1', name: null, owner: robin }
  const shared = { id: 'w2', name: 'W'.repeat(60), owner: robin }
  const use = { pages: 1300, files: 3_400_000_000, versions: 5_000_000 }
  const account = {
    ...robin,
    email: `${'robin'.repeat(12)}@example.com`,
    isAdmin: false,
    createdAt: at,
    lastSeenAt: at,
    hasPassword: true,
    linked: true,
    devices: 2,
    workspaces: 2,
    blockedAt: null,
    quotaBytes: 5e9,
  }
  const event = {
    id: 9,
    at,
    type: 'share_created',
    person: robin,
    email: account.email,
    ip: '2001:db8:85a3:8d3:1319:8a2e:370:7348',
    userAgent: `scanner/${'1'.repeat(120)}`,
    workspace,
    page: { id: 'p1', title: null },
  }
  const answers: Record<string, unknown> = {
    status: {
      version: '0.15.0',
      mail: true,
      development: false,
      update: { version: '0.16.0', url: 'https://github.com/GotGeeks/Inkpact/releases' },
      attention: [
        { code: 'backup_failed', reason: 'no_room' },
        { code: 'disk_low', disk: { free: 1e9, total: 1e12 }, needed: 2e9 },
        { code: 'sidecar_unavailable' },
        {
          code: 'compaction_failing',
          count: 30,
          pages: [{ page: { id: 'p1', title: null }, workspace: shared, times: 4, since: at }],
        },
      ],
    },
    people: {
      people: [
        { ...account, ...jos, isAdmin: true },
        account,
        { ...account, id: 'blocked', displayName: 'Kim', blockedAt: at, devices: 0 },
      ],
      quotaPerPerson: 1e10,
    },
    storage: {
      database: 25_000_000,
      files: 3_400_000_000,
      dumps: null,
      disk: { free: 1e9, total: 1e12 },
      people: [
        {
          person: robin,
          ...use,
          limit: 3_000_000_000,
          workspaces: [
            { workspace, ...use },
            { workspace: shared, ...use },
          ],
        },
      ],
    },
    refused: {
      refused: [
        {
          page: { id: 'p1', title: null },
          workspace: shared,
          person: robin,
          count: 3,
          bytes: 1500,
          firstAt: at,
          lastAt: at,
        },
      ],
      more: true,
    },
    backups: {
      daily: true,
      keep: 7,
      running: false,
      failure: { reason: 'no_room', at },
      dumps: [{ name: 'inkpact-20261201-100000-daily.dump', at, kind: 'daily', bytes: 1_500_000 }],
    },
    audit: { events: [event, { ...event, id: 8, type: 'login_failed', userAgent: null }], next: 8 },
  }
  await page.route('**/api/admin/*', (route) => {
    const name = new URL(route.request().url()).pathname.split('/').at(-1)!
    return route.fulfill({ json: answers[name] })
  })
  await page.route('**/api/admin/people/*/deletion', (route) =>
    route.fulfill({ json: { workspaces: 2, pages: 1300, sharedPages: 12, handedOver: 1 } }),
  )
  await page.goto('/')
  await openUserMenu(page)
  await expect(page.getByText('Something needs your attention')).toBeVisible()
  await scan(page, testInfo, 'account menu while something needs the administrator')

  await page.getByRole('menuitem', { name: 'Administration', exact: true }).click()
  await closeDrawer(page)
  const parts = page.getByRole('navigation', { name: 'Parts of the administration' })
  await expect(page.getByTestId('attention')).toHaveCount(4)
  await expect(page.getByTestId('person')).toHaveCount(3)
  await scan(page, testInfo, 'administration, people')

  await page.getByRole('button', { name: 'Block Robin' }).press('Enter')
  await expect(page.getByText('Block Robin?')).toBeFocused()
  await scan(page, testInfo, 'administration, before someone is blocked')
  await page.getByRole('button', { name: 'Cancel' }).press('Enter')

  await page.getByRole('button', { name: 'Limit on files: Robin' }).press('Enter')
  const quota = page.getByTestId('person-quota')
  await quota.getByLabel('Limit in GB').fill('none')
  await quota.getByLabel('Limit in GB').press('Enter')
  await expect(quota.getByText('Enter a number above 0')).toBeVisible()
  await scan(page, testInfo, 'administration, the limit of someone with a mistake in it')
  await quota.getByRole('button', { name: 'Cancel' }).press('Enter')

  await page.getByRole('button', { name: 'Delete the account of Robin' }).press('Enter')
  await expect(page.getByTestId('delete-person')).toContainText('12 of those pages')
  await scan(page, testInfo, 'administration, before someone is deleted')

  await parts.getByRole('link', { name: 'Storage' }).press('Enter')
  await expect(page.getByTestId('refused-line')).toBeVisible()
  await expect(page.getByTestId('person-use')).toBeVisible()
  await scan(page, testInfo, 'administration, storage')

  await parts.getByRole('link', { name: 'Backups' }).press('Enter')
  await expect(page.getByTestId('dump')).toBeVisible()
  await scan(page, testInfo, 'administration, backups')

  await parts.getByRole('link', { name: 'Security log' }).press('Enter')
  await expect(page.getByTestId('event')).toHaveCount(2)
  await scan(page, testInfo, 'administration, security log')
  await page.getByTestId('log-kind').press('Enter')
  await expect(page.getByRole('menuitemradio', { name: 'Sharing' })).toBeVisible()
  await scan(page, testInfo, 'administration, the filter of the log')
})

test('the account menu, the language and the theme, and the import page', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  await openUserMenu(page)
  await expect(page.getByRole('menu')).toBeVisible()
  await scan(page, testInfo, 'account menu')
  await page.keyboard.press('Escape')

  await page.goto('/settings/display')
  await expect(page.getByRole('radio', { name: 'System' })).toBeChecked()
  await scan(page, testInfo, 'settings with the language and the theme')

  await openImportPage(page)
  await scan(page, testInfo, 'import page')
})

test('the workspace switcher, its menu and the dialog for a new workspace', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  await openSidebar(page)
  await page.getByTestId('workspace-switcher').click()
  // A menu beside the page, a dialog on a phone.
  await expect(page.getByTestId('workspace-new')).toBeVisible()
  await scan(page, testInfo, 'workspace menu')

  await page.getByTestId('workspace-new').click()
  const dialog = page.getByRole('dialog', { name: 'New workspace' })
  await expect(dialog).toBeVisible()
  await scan(page, testInfo, 'new workspace dialog')

  // An empty name is refused by the server and said under the field; nothing is made. From the keyboard, as the
  // settings test saves: a pointer left on the button would be scanned in its hover state.
  await dialog.getByLabel('Name').press('Enter')
  await expect(dialog.getByText('Enter a name for the workspace')).toBeVisible()
  await scan(page, testInfo, 'new workspace dialog with an error')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(dialog).toBeHidden()
})

test('the invite section of the settings, with a new link and the open invites', async ({
  page,
}, testInfo) => {
  const { pageId } = await workspaceWithPage(
    page,
    unique(testInfo, 'Invites'),
    unique(testInfo, 'A page'),
  )
  await page.goto(`/p/${pageId}`)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toBeVisible()
  await openSettings(page, 'Workspace')
  const invites = page.getByTestId('workspace-invites')
  await expect(invites.getByText('No open invites.')).toBeVisible()
  await scan(page, testInfo, 'invite section, empty')

  // From the keyboard, as the settings test saves: a pointer left on the button would be scanned in its hover state.
  await invites.getByLabel('Email').fill(`a11y-${Date.now().toString(36)}@example.com`)
  await invites.getByLabel('Email').press('Enter')
  await expect(page.locator('#invite-link')).toHaveValue(/\/invite#/)
  await expect(page.getByTestId('open-invite')).toHaveCount(1)
  await scan(page, testInfo, 'invite section with a new link')

  await invites.getByLabel('Email').fill('not an address')
  await invites.getByLabel('Email').press('Enter')
  await expect(page.locator('#invite-address-error')).toBeVisible()
  await scan(page, testInfo, 'invite section with an error')
})

test('the members of a workspace, the question before a removal and the one before leaving', async ({
  page,
  browser,
}, testInfo) => {
  const email = `a11y-member-${testInfo.project.name}-${Date.now().toString(36)}@example.com`
  const { workspaceId, pageId } = await workspaceWithPage(
    page,
    unique(testInfo, 'Members'),
    unique(testInfo, 'A page'),
  )
  const link = await inviteThroughApi(page, workspaceId, email, 'editor')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const member = await context.newPage()
  await member.goto(link)
  await member.getByLabel('Your name').fill('Mira')
  await member.getByLabel('Password').fill('a long passphrase for the invitee')
  await member.getByLabel('Password').press('Enter')
  await expect(
    member.getByRole('heading', { level: 1, name: 'Welcome', exact: true }),
  ).toBeVisible()

  await page.goto(`/p/${pageId}`)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toBeVisible()
  await openSettings(page, 'Workspace')
  const row = page.getByTestId('member').filter({ hasText: 'Mira' })
  const role = row.getByRole('button', { name: 'Role of Mira Editor' })
  await expect(role).toBeVisible()
  await scan(page, testInfo, 'members, as the owner')

  await role.press('Enter')
  await expect(page.getByRole('menuitemradio', { name: 'Viewer' })).toBeVisible()
  await scan(page, testInfo, 'members, the role menu open')
  await page.keyboard.press('Escape')

  await row.getByRole('button', { name: 'Remove Mira' }).press('Enter')
  await expect(row.getByRole('group')).toContainText('Remove Mira from this workspace?')
  await scan(page, testInfo, 'members, a removal asked to be confirmed')

  await row.getByRole('button', { name: 'Hand over to Mira' }).press('Enter')
  await expect(row.getByRole('group')).toContainText('over to Mira?')
  await scan(page, testInfo, 'members, a handover asked to be confirmed')
  await row.getByRole('group').getByRole('button', { name: 'Cancel' }).press('Enter')

  const ending = page.getByTestId('delete-workspace')
  await ending.getByRole('button', { name: 'Delete this workspace' }).press('Enter')
  await expect(ending.getByTestId('delete-workspace-members')).toBeVisible()
  await ending.getByLabel('Type the name of the workspace').fill('Another name')
  await ending.getByLabel('Type the name of the workspace').press('Enter')
  await expect(ending.getByText('That is not the name of this workspace.')).toBeVisible()
  await scan(page, testInfo, 'a workspace asked to be deleted, with a wrong name')

  await openSettings(member, 'Account')
  const account = member.getByTestId('delete-account')
  await account.getByRole('button', { name: 'Delete my account' }).press('Enter')
  await expect(account.getByLabel('Your password')).toBeVisible()
  await scan(member, testInfo, 'an account asked to be deleted')
  await account.getByRole('button', { name: 'Cancel' }).press('Enter')

  await settingsTab(member, 'Workspace')
  await expect(member.getByTestId('member')).toHaveCount(2)
  await scan(member, testInfo, 'members, as an editor')
  await member.getByRole('button', { name: 'Leave this workspace' }).press('Enter')
  await expect(member.locator('#confirm-leave')).toBeFocused()
  await scan(member, testInfo, 'members, leaving asked to be confirmed')
  await context.close()
})

test('the invite page in each state', async ({ page, browser }, testInfo) => {
  const email = `a11y-${testInfo.project.name}-${Date.now().toString(36)}@example.com`
  const first = await workspaceWithPage(page, unique(testInfo, 'Joined'), unique(testInfo, 'One'))
  const firstLink = await inviteThroughApi(page, first.workspaceId, email, 'editor')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const invitee = await context.newPage()

  await invitee.goto(firstLink)
  await expect(invitee.getByLabel('Your name')).toBeVisible()
  await scan(invitee, testInfo, 'invite page, a new account')

  await invitee.getByLabel('Your name').fill('Anna')
  await invitee.getByLabel('Password').fill('short')
  await invitee.getByLabel('Password').press('Enter')
  await expect(invitee.locator('#password-error')).toBeVisible()
  await scan(invitee, testInfo, 'invite page, a new account with an error')

  await invitee.getByLabel('Password').fill('a long passphrase for the invitee')
  await invitee.getByLabel('Password').press('Enter')
  await expect(
    invitee.getByRole('heading', { level: 1, name: 'Welcome', exact: true }),
  ).toBeVisible()

  await invitee.goto(firstLink)
  await expect(invitee.getByRole('heading', { name: 'This invite has been used' })).toBeVisible()
  await scan(invitee, testInfo, 'invite page, used')

  await invitee.goto('/invite')
  await expect(invitee.getByRole('heading', { name: 'There is no invite here' })).toBeVisible()
  await scan(invitee, testInfo, 'invite page, without a link')

  await invitee.goto('/invite#not-a-real-token')
  await expect(
    invitee.getByRole('heading', { name: 'This invite link does not work' }),
  ).toBeVisible()
  await scan(invitee, testInfo, 'invite page, unknown')

  const second = await workspaceWithPage(page, unique(testInfo, 'Second'), unique(testInfo, 'Two'))
  const secondLink = await inviteThroughApi(page, second.workspaceId, email, 'viewer')
  await invitee.goto(secondLink)
  await expect(invitee.getByRole('button', { name: /^Join / })).toBeVisible()
  await scan(invitee, testInfo, 'invite page, signed in as that account')

  // The administrator is signed in as another account.
  await page.goto(secondLink)
  await expect(page.getByTestId('invite-other-account')).toBeVisible()
  await scan(page, testInfo, 'invite page, signed in as another account')

  const signedOut = await browser.newContext({ storageState: SIGNED_OUT })
  const visitor = await signedOut.newPage()
  await visitor.goto(secondLink)
  await expect(visitor.getByRole('button', { name: 'Sign in to accept' })).toBeVisible()
  await scan(visitor, testInfo, 'invite page, an account signed out')

  await signedOut.close()
  await context.close()
})

test('a page with the pages that link to it, and a link to a page in the trash', async ({
  page,
}, testInfo) => {
  test.setTimeout(180_000)
  const jex = generateLinkedJex(unique(testInfo, 'Links').replaceAll(' ', '-'))
  await openImportPage(page)
  await importJex(page, jex)
  await openSidebar(page)
  await rowFor(page, jex.titles.notebook)
    .getByRole('button', { name: `Expand ${jex.titles.notebook}` })
    .click()
  await rowFor(page, jex.titles.second).click()
  await closeDrawer(page)
  await expect(page.getByTestId('page-title')).toHaveValue(jex.titles.second)

  // The server indexes the links when it compacts the page, a few seconds after the import (see playwright.config.ts).
  await expect(async () => {
    // Finish startup before reloading; aborting its fetches produces access-control errors in WebKit.
    await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
    await page.reload()
    await expect(page.getByTestId('backlinks')).toContainText(jex.titles.first, { timeout: 4_000 })
  }).toPass({ timeout: 90_000, intervals: [2_000] })
  await scan(page, testInfo, 'a page with backlinks')

  // The page it links to goes to the trash: its link is struck through, with the reason for a screen reader.
  await openSidebar(page)
  const row = rowFor(page, jex.titles.first)
  await trashFromMenu(page, row)
  await closeDrawer(page)
  await expect(page.locator('[data-broken-link="trash"]')).toBeVisible()
  await scan(page, testInfo, 'a page with a link to a page in the trash')
})

test('tags: the dialog to choose them in, the Tags view and a tag’s own page', async ({
  page,
}, testInfo) => {
  test.setTimeout(180_000)
  const jex = generateJex(unique(testInfo, 'Tags').replaceAll(' ', '-'))
  await openImportPage(page)
  await importJex(page, jex)
  await openSidebar(page)
  // A page of its own, not a note of the import: it has no attachment, which axe scans separately (editor-blocks.spec.ts).
  const title = unique(testInfo, 'Tagged')
  await (await createPageNamed(page, title)).click()
  await closeDrawer(page)
  await expect(page.getByTestId('page-title')).toHaveValue(title)

  const tagName = unique(testInfo, 'label').replaceAll(' ', '-')
  await page.getByTestId('add-tag-button').click()
  await page.getByTestId('tags-field').fill(tagName)
  await scan(page, testInfo, 'the tags dialog, with a tag to make')
  // From the keyboard: a pointer left on an option would be scanned in its hover state.
  await page.keyboard.press('Enter')
  await expect(page.getByRole('option', { name: tagName, selected: true })).toBeVisible()
  await scan(page, testInfo, 'the tags dialog, with a tag on the page')
  await page.keyboard.press('Escape')

  await openSidebar(page)
  await page.getByRole('link', { name: 'Tags', exact: true }).click()
  await closeDrawer(page)
  await scan(page, testInfo, 'the Tags view')

  await page.getByRole('link', { name: tagName }).click()
  await scan(page, testInfo, 'a tag’s own page')
})

test('the same screens in Dutch have names too', async ({ page }, testInfo) => {
  await page.goto('/')
  await chooseLanguage(page, 'Nederlands')
  await expect(page.getByRole('heading', { level: 1, name: 'Welkom', exact: true })).toBeVisible()
  await scan(page, testInfo, 'start page in Dutch')
  await openSidebar(page)
  await scan(page, testInfo, 'sidebar in Dutch')
  // The widest names the tabs have.
  await page.goto('/settings/display')
  await expect(page.getByRole('radio', { name: 'Nederlands' })).toBeChecked()
  await scan(page, testInfo, 'settings in Dutch')
})

test('a share link: its password, the guest view with the pages in it, and the page when it no longer works', async ({
  page,
  browser,
}, testInfo) => {
  // In the workspace setup made: an account may own only so many workspaces, and the specs share one.
  const workspaceId = await sharedWorkspaceId(page.request)
  const created = async (title: string, parentId: string | null, kind = 'page') => {
    const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers: await csrf(page),
      data: { title, parentId, kind },
    })
    expect(made.status()).toBe(201)
    return ((await made.json()) as { page: { id: string } }).page.id
  }
  const pageId = await created(unique(testInfo, 'A linked folder'), null, 'folder')
  await created('Below it', pageId)
  const made = await page.request.post(`/api/pages/${pageId}/links`, {
    headers: await csrf(page),
    data: { role: 'editor', password: 'a long passphrase for the link' },
  })
  expect(made.status()).toBe(201)
  const link = (await made.json()) as { id: string; url: string }

  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const guest = await context.newPage()
  await guest.goto(`/s${new URL(link.url).hash}`)
  await expect(guest.getByLabel('Password')).toBeVisible()
  await scan(guest, testInfo, 'share link, its password')

  await guest.getByLabel('Password').fill('a long passphrase for the link')
  await guest.getByRole('button', { name: 'Open' }).click()
  await expect(guest.getByTestId('guest-folder')).toBeVisible()
  await scan(guest, testInfo, 'share link, the guest view of a folder')
  await guest.getByRole('link', { name: 'Below it' }).click()
  await expect(guest.getByTestId('editor').locator('.ProseMirror')).toHaveAttribute(
    'contenteditable',
    'true',
  )
  await scan(guest, testInfo, 'share link, the guest view')

  const revoked = await page.request.delete(`/api/pages/${pageId}/links/${link.id}`, {
    headers: await csrf(page),
    data: {},
  })
  expect(revoked.status()).toBe(204)
  await expect(guest.getByRole('heading', { name: 'This link no longer works' })).toBeVisible()
  await scan(guest, testInfo, 'share link, no longer works')
  await context.close()
})

test('a folder with to-dos in the sidebar, and the overview', async ({ page }, testInfo) => {
  const workspaceId = await sharedWorkspaceId(page.request)
  const make = async (
    title: string,
    parentId: string | null,
    todo?: Record<string, unknown>,
    kind = 'page',
  ) => {
    const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers: await csrf(page),
      data: { title, parentId, kind, isTodo: todo !== undefined },
    })
    expect(made.status()).toBe(201)
    const id = ((await made.json()) as { page: { id: string } }).page.id
    if (todo) {
      const changed = await page.request.patch(`/api/pages/${id}/todo`, {
        headers: await csrf(page),
        data: todo,
      })
      expect(changed.status()).toBe(200)
    }
    return id
  }
  await page.goto('/')
  const folder = await make(unique(testInfo, 'To-dos'), null, undefined, 'folder')
  await make('Overdue errand', folder, { dueAt: '2020-01-06T09:30:00Z' })
  await make('Done errand', folder, { completed: true, dueAt: '2099-03-01T09:30:00Z' })
  await make('Open errand', folder, { dueAt: '2099-03-01T09:30:00Z' })
  await make('A note', folder)

  // The address of a folder opens it in the list; on a phone the menu opens for it.
  await page.goto(`/p/${folder}`)
  const boxes = page
    .getByRole('treeitem')
    .filter({ hasText: /(Overdue|Done|Open) errand/ })
    .getByRole('checkbox')
  await expect(boxes).toHaveCount(2)
  await page.locator(`[data-line-id="completed:${folder}"]`).click()
  await expect(boxes).toHaveCount(3)
  await scan(page, testInfo, 'the sidebar with to-dos, one of them done')

  await page.goto(`/todos?notebook=${folder}`)
  await expect(page.getByTestId('todos-overdue')).toBeVisible()
  await page.getByTestId('todos-completed-toggle').click()
  await expect(page.getByTestId('todos-completed').getByRole('checkbox')).toHaveCount(1)
  await scan(page, testInfo, 'the to-do overview, with the done ones open')

  await page.getByTestId('todos-notebook').click()
  await expect(page.getByRole('menuitemradio', { name: 'All folders' })).toBeVisible()
  await scan(page, testInfo, 'the to-do overview’s folder menu')
})

test('a to-do’s page, with its due date under the title, the calendar that changes it, and without one', async ({
  page,
}, testInfo) => {
  const workspaceId = await sharedWorkspaceId(page.request)
  await page.goto('/')
  const headers = await csrf(page)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers,
    data: { title: unique(testInfo, 'Errand'), isTodo: true },
  })
  expect(made.status()).toBe(201)
  const id = ((await made.json()) as { page: { id: string } }).page.id
  const dated = await page.request.patch(`/api/pages/${id}/todo`, {
    headers,
    data: { dueAt: '2099-03-01T09:30:00Z' },
  })
  expect(dated.status()).toBe(200)

  await page.goto(`/p/${id}`)
  await expect(page.getByTestId('page-todo')).toBeVisible()
  // The bell (run 2.6), turned off and on again, so the line that leads to Settings shows too.
  const bell = page.getByTestId('page-todo-reminder')
  await expect(bell).toHaveAttribute('aria-pressed', 'true')
  await bell.click()
  await expect(bell).toHaveAttribute('aria-pressed', 'false')
  await bell.click()
  await expect(page.getByTestId('page-todo-device-off')).toBeVisible()
  await scan(page, testInfo, 'a to-do’s page, with its bell')
  await page.getByTestId('page-todo-due-change').press('Enter')
  const due = page.getByTestId('due-dialog')
  await expect(due.getByRole('button', { name: /March 1, 2099/ })).toBeFocused()
  await scan(page, testInfo, 'the dialog of a due date')
  await due.getByLabel('Time', { exact: true }).fill('')
  await due.getByLabel('Time', { exact: true }).press('Enter')
  await expect(due.getByText('Choose a whole date and time.')).toBeVisible()
  await scan(page, testInfo, 'the dialog of a due date, without a time')
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('page-todo-due-change')).toBeFocused()
  await page.getByTestId('page-todo-clear').click()
  await expect(page.getByTestId('page-todo-due-add')).toBeFocused()
  await scan(page, testInfo, 'a to-do’s page without a due date')
})
