import type { APIRequestContext, Browser, Locator, Page } from '@playwright/test'
import { ADMIN, SIGNED_OUT } from './credentials'
import { expect } from './fixtures'

/**
 * The id of the workspace setup made, which every spec shares. Found by its name: workspaces.spec.ts makes others in the
 * same account (run 2.1), and the list is sorted by name.
 */
export async function sharedWorkspaceId(request: APIRequestContext): Promise<string> {
  const response = await request.get('/api/workspaces')
  expect(response.status()).toBe(200)
  const workspaces = (await response.json()) as { id: string; name: string; role: string }[]
  const shared = workspaces.find(
    (item) => item.name === ADMIN.workspaceName && item.role === 'owner',
  )
  expect(shared, 'the workspace made at setup').toBeDefined()
  return shared!.id
}

/** Signs in through the login page, the way a person does, and waits for the home page. */
export async function signInThroughTheForm(
  page: Page,
  password: string = ADMIN.password,
  email: string = ADMIN.email,
) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
}

/** The screen right after signing in, in English or Dutch: the start page, and on a phone the list of pages. */
export async function expectHome(page: Page, language: 'en' | 'nl' = 'en') {
  // Exact: the setup page's heading, "Welcome to Inkpact", must not count as the start page.
  const heading = (name: string) => page.getByRole('heading', { level: 1, name, exact: true })
  const [start, list] = language === 'en' ? ['Welcome', 'Pages'] : ['Welkom', 'Pagina’s']
  await expect(heading(start).or(heading(list))).toBeVisible()
}

export async function expectLoginPage(page: Page) {
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
}

/** The bar of a phone slides away while a page is scrolled down. A small way back up brings it, as it does for a person. */
export async function showBar(page: Page) {
  const bar = page.getByTestId('bottom-bar')
  if (!(await bar.isVisible())) return
  // More than once if need be: the browser may still be on its way down from what the test did before this.
  await expect(async () => {
    if ((await bar.getAttribute('data-away')) !== null)
      await page.locator('#main').evaluate((main) => main.scrollBy({ top: -40 }))
    await expect(bar).toBeInViewport({ ratio: 1, timeout: 1_000 })
  }).toPass({ timeout: 10_000 })
}

/**
 * Presses a button of the bar. More than once if need be: the app scrolls as well, to a message that it gives the focus (such as
 * after an account is linked). That can take the bar away between the look and the press, which then waits for a bar that
 * nobody brings back.
 */
async function pressInBar(page: Page, button: Locator) {
  await expect(async () => {
    await showBar(page)
    await button.click({ timeout: 3_000 })
  }).toPass({ timeout: 20_000 })
}

/** The list of pages: beside the page on a wide screen, and a screen of its own on a phone, which Pages in the bar goes to. */
export async function openSidebar(page: Page) {
  // The app may still be starting. The account menu is always there, and the tree only once there is a page. Late in a full
  // run the list holds hundreds of pages, and a slow phone (WebKit) takes longer than the usual five seconds to show it.
  await expect(page.getByTestId('user-name')).toBeVisible({ timeout: 15_000 })
  const pages = page.getByTestId('bar-pages')
  if (!(await pages.isVisible())) return
  const list = page.getByTestId('home-list')
  // In the list itself it would take the search away.
  if (!(await list.isVisible())) await pressInBar(page, pages)
  await expect(list).toBeVisible({ timeout: 15_000 })
}

/** On a phone: from the list to the page that was open, which F6 does. On a wide screen the page is beside the list. */
export async function backToPage(page: Page) {
  const list = page.getByTestId('home-list')
  if (!(await list.isVisible())) return
  await page.keyboard.press('F6')
  await expect(list).toBeHidden()
}

export async function openUserMenu(page: Page) {
  // By its test id and not its name, which is different in Dutch.
  await pressInBar(page, page.getByTestId('user-name'))
}

export async function signOut(page: Page, everywhere = false) {
  await openUserMenu(page)
  await page
    .getByRole('menuitem', { name: everywhere ? 'Sign out everywhere' : 'Sign out', exact: true })
    .click()
}

/**
 * Chooses a language or a theme under Settings → Display, and goes back to the screen that was open. By addresses and not by
 * the names of the links, which are in the language of the app.
 */
export async function chooseDisplay(
  page: Page,
  choice: 'English' | 'Nederlands' | 'System' | 'Light' | 'Dark',
) {
  const before = page.url()
  await openUserMenu(page)
  await page.getByTestId('settings-item').click()
  await expect(page).toHaveURL(/\/settings\/account$/)
  await page.locator('a[href="/settings/display"]').click()
  await page.getByRole('radio', { name: choice, exact: true }).check()
  // Past the account, where the settings open. Not by loading the address again: that would end the requests on their way.
  await page.goBack()
  await expect(page).toHaveURL(/\/settings\/account$/)
  await page.goBack()
  await expect(page).toHaveURL(before)
}

export const chooseLanguage = (page: Page, language: 'English' | 'Nederlands') =>
  chooseDisplay(page, language)

export type SettingsTab = 'Account' | 'Display' | 'Reminders' | 'Workspace' | 'History' | 'About'

/** Opens one of the tabs of the settings, which are open. */
export async function settingsTab(page: Page, tab: SettingsTab) {
  const link = page
    .getByRole('navigation', { name: 'Parts of the settings' })
    .getByRole('link', { name: tab, exact: true })
  await link.click()
  await expect(link).toHaveAttribute('aria-current', 'page')
}

/** Opens the settings from the account menu, at the account or at the tab that is asked for. */
export async function openSettings(page: Page, tab?: SettingsTab) {
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  if (tab) await settingsTab(page, tab)
}

/** Opens the list of workspaces: a menu at the top of the sidebar, and on a phone a dialog from the account menu. */
export async function openWorkspaces(page: Page) {
  await openSidebar(page)
  if (await page.getByTestId('bar-pages').isVisible()) await openUserMenu(page)
  await page.getByTestId('workspace-switcher').click()
  await expect(page.getByTestId('workspace-new')).toBeVisible()
}

/** Which workspace is open. Goes to the list of pages, as what comes next is mostly about what is in it. */
export async function expectWorkspace(page: Page, name: string) {
  await openSidebar(page)
  const phone = await page.getByTestId('bar-pages').isVisible()
  if (phone) await openUserMenu(page)
  await expect(page.getByTestId('workspace-name')).toHaveText(name)
  if (!phone) return
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('workspace-name')).toBeHidden()
}

export const searchField = (page: Page) => page.getByTestId('search-input')

/** To the one search field, above the list. On a phone the magnifying glass in the top bar goes there. */
export async function goToSearch(page: Page) {
  const button = page.getByTestId('search-open')
  await expect(button.or(searchField(page)).first()).toBeVisible()
  if (await button.isVisible()) await button.click()
  else await searchField(page).click()
  await expect(searchField(page)).toBeFocused()
}

/** Opens the advanced part of the search, which also looks in texts and tags. It stays open. */
export async function openAdvancedSearch(page: Page) {
  const button = page.getByTestId('search-advanced')
  if ((await button.getAttribute('aria-expanded')) === 'false') await button.click()
  await expect(page.getByTestId('search-scopes')).toBeVisible()
}

/** The line of the sidebar for a page, found by its title. Titles in the tests are unique. */
export function rowFor(page: Page, title: string): Locator {
  return page.locator('[role="treeitem"]').filter({ hasText: title }).first()
}

/**
 * The link to a screen of the app. By its address: the lists also have links to pages (the favorites, the pages opened last), and
 * any of those can have the name of the screen in its title.
 */
export const linkTo = (page: Page, screen: 'tags' | 'todos' | 'trash') =>
  page.locator(`a[href="/${screen}"]`)

/** The + of the sidebar, or on a phone the one in the bar: it asks what to add. */
export function addButton(page: Page): Locator {
  return page.getByTestId('add-menu-button')
}

/**
 * Types the title of what was just made, and returns the line for it, with the list on the screen. A phone opens a page or a
 * to-do to type its title there; everything else gets its name in the list.
 */
export async function nameNew(
  page: Page,
  title: string,
  kind: 'page' | 'todo' | 'folder' = 'page',
) {
  const onPage = kind !== 'folder' && (await page.getByTestId('bottom-bar').isVisible())
  const field = onPage
    ? page.getByTestId('page-title')
    : page.getByRole('textbox', { name: 'Page title' })
  // As in openSidebar: with hundreds of pages in the list the new row takes a slow phone longer than five seconds.
  await expect(field).toBeFocused({ timeout: 15_000 })
  await field.fill(title)
  await field.press('Enter')
  await openSidebar(page)
  const row = rowFor(page, title)
  await expect(row).toBeVisible()
  return row
}

/** Makes a page in the folder that is selected, names it, and returns the line for it, with the list on the screen. */
export async function createPageNamed(
  page: Page,
  title: string,
  kind: 'page' | 'todo' | 'folder' = 'page',
): Promise<Locator> {
  await openSidebar(page)
  await addButton(page).click()
  await page.getByTestId(`add-${kind}`).click()
  return nameNew(page, title, kind)
}

/** Opens the menu of a row with the right button. The phones of the tests take that too; a long press is in tree-ui.spec.ts. */
export async function openRowMenu(row: Locator) {
  await row.click({ button: 'right' })
  await expect(row.page().getByRole('menu')).toBeVisible()
}

/** Picks "Move to trash" in the menu of a row and says yes. */
export async function trashFromMenu(page: Page, row: Locator) {
  await openRowMenu(row)
  await page.getByRole('menuitem', { name: 'Move to trash', exact: true }).click()
  const question = page.getByTestId('trash-page-dialog')
  await question.getByRole('button', { name: 'Move to trash', exact: true }).click()
  await expect(question).toBeHidden()
}

/** The id of a page in the sidebar, for talking to it later without relying on its title. */
export async function pageIdOf(row: Locator): Promise<string> {
  return (await row.getAttribute('data-page-id'))!
}

/** The header a write needs, for the account the page is signed in as. */
export async function csrf(page: Page) {
  const state = (await (await page.request.get('/api/auth/state')).json()) as {
    csrfToken: string
  }
  return { 'X-CSRF-Token': state.csrfToken }
}

/** A workspace of the administrator's, with one page in it; through the API, as workspaces.spec does. */
export async function workspaceWithPage(page: Page, name: string, title: string) {
  const created = await page.request.post('/api/workspaces', {
    headers: await csrf(page),
    data: { name },
  })
  expect(created.status()).toBe(201)
  const workspaceId = ((await created.json()) as { id: string }).id
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId: null },
  })
  expect(made.status()).toBe(201)
  return { workspaceId, pageId: ((await made.json()) as { page: { id: string } }).page.id }
}

/**
 * Opens a new workspace with one page in it, for a test that cannot share: every spec and every device uses the workspace
 * setup made at the same time, so its tree moves under a drag and its lists of favorite and recent pages (five are
 * shown) fill up with pages of other tests. Sign such a test in as the second account
 * (`test.use({ storageState: SOLO_STATE_FILE })`), so that it takes none of the workspaces the administrator may own.
 */
export async function openOwnWorkspace(page: Page, name: string, title: string) {
  const made = await workspaceWithPage(page, name, title)
  // A page's address opens its workspace, and the app remembers the choice.
  await page.goto(`/p/${made.pageId}`)
  await expect(page.getByTestId('page-title')).toHaveValue(title)
  return made
}

/** An invite made through the API; its link without the host, with the key after the `#`. */
export async function inviteThroughApi(
  page: Page,
  workspaceId: string,
  email: string,
  role: 'editor' | 'viewer',
) {
  const response = await page.request.post(`/api/workspaces/${workspaceId}/invites`, {
    headers: await csrf(page),
    data: { email, role },
  })
  expect(response.status()).toBe(200)
  const link = new URL(((await response.json()) as { link: string }).link)
  return link.pathname + link.hash
}

/**
 * Every address that this page asks a server for from now on, with the pages it says it comes from: what a proxy on the way can log.
 * What stands after a `#` is left out, as the browser does not send it.
 */
export function recordAddresses(page: Page) {
  const seen: string[] = []
  const add = (address: string | undefined) => {
    if (address) seen.push(address.split('#')[0]!)
  }
  page.on('request', (request) => {
    add(request.url())
    add(request.headers()['referer'])
  })
  page.on('response', (response) => add(response.headers()['location']))
  page.on('websocket', (socket) => add(socket.url()))
  return seen
}

/** The key in an invite's link. */
export const keyOf = (link: string) => link.slice(link.indexOf('#') + 1)

/** Takes someone out of the workspace the specs share again. */
export async function removeFromShared(admin: Page, email: string) {
  const workspaceId = await sharedWorkspaceId(admin.request)
  const listed = await admin.request.get(`/api/workspaces/${workspaceId}/members`)
  const members = (await listed.json()) as { userId: string; email: string }[]
  const found = members.find((member) => member.email === email)
  if (!found) return
  await admin.request.delete(`/api/workspaces/${workspaceId}/members/${found.userId}`, {
    headers: await csrf(admin),
    data: {},
  })
}

/**
 * Someone new in the workspace the specs share, as an editor, in a browser context of their own; `leave` takes them out of
 * it again and closes the context, so that its members stay as they were.
 */
export async function secondPerson(browser: Browser, admin: Page, name: string, email: string) {
  const workspaceId = await sharedWorkspaceId(admin.request)
  const link = await inviteThroughApi(admin, workspaceId, email, 'editor')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  await page.goto(link)
  await page.getByLabel('Your name').fill(name)
  await page.getByLabel('Password').fill('a long passphrase for the second')
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(page)
  return {
    page,
    leave: async () => {
      await removeFromShared(admin, email)
      await context.close()
    },
  }
}

/**
 * Moves the caret from where the editor was clicked to the start of the page. Not with one Control+Home: when a caret comes
 * there within 200 ms of the focus, ProseMirror takes it for a browser that reset its selection, and puts it back where the
 * click was (`DOMObserver.flush`). No person is that quick, but a test is, and types in the middle of the page then.
 */
export async function caretToStart(page: Page, editor: Locator) {
  await expect(async () => {
    await page.keyboard.press('Control+Home')
    const before = await editor.evaluate(
      (element) =>
        new Promise<number>((resolve) =>
          // After the `selectionchange` event, with which it is put back.
          requestAnimationFrame(() =>
            setTimeout(() => {
              const { anchorNode, anchorOffset } = getSelection()!
              const range = document.createRange()
              range.setStart(element, 0)
              if (anchorNode) range.setEnd(anchorNode, anchorOffset)
              resolve(anchorNode && element.contains(anchorNode) ? range.toString().length : -1)
            }, 0),
          ),
        ),
    )
    expect(before, 'characters before the caret').toBe(0)
  }).toPass({ timeout: 10_000 })
}
