import type { Browser, BrowserContext, Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test } from './fixtures'
import {
  closeDrawer,
  csrf,
  expectHome,
  inviteThroughApi,
  openSidebar,
  rowFor,
  sharedWorkspaceId,
  workspaceWithPage,
} from './helpers'

/**
 * Sharing, seen by the person it is shared with (run 2.3, PR 2). The administrator (the account the specs share) makes a
 * workspace of its own per test with a notebook and a private page, and shares only the notebook with a fresh account that
 * is not in that workspace (it joined the workspace setup made, to have an account, and leaves it again). The shares are made through
 * the API: the dialog is the next PR.
 */

const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
const PASSWORD = 'a long passphrase for the guest'

/** Someone without an account makes one through an invite into another workspace, and is left in the app. */
async function guestThrough(browser: Browser, admin: Page, testInfo: TestInfo, name: string) {
  const email = `${name.toLowerCase()}-${stamp(testInfo)}@example.com`
  // The invite is into the workspace setup made: an account may own only so many workspaces, and the specs share one.
  const lobby = await sharedWorkspaceId(admin.request)
  const link = await inviteThroughApi(admin, lobby, email, 'viewer')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  await page.goto(link)
  await page.getByLabel('Your name').fill(name)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(page)
  return { context, page, email, lobby }
}

/** The guest leaves the workspace the invite was into, so that the members of the shared one stay as they were. */
async function sendAway(
  admin: Page,
  guest: { context: BrowserContext; email: string; lobby: string },
) {
  const listed = await admin.request.get(`/api/workspaces/${guest.lobby}/members`)
  const members = (await listed.json()) as { userId: string; email: string }[]
  const found = members.find((member) => member.email === guest.email)
  if (found) await api(admin, 'DELETE', `/api/workspaces/${guest.lobby}/members/${found.userId}`)
  await guest.context.close()
}

async function api(admin: Page, method: 'POST' | 'DELETE', path: string, data?: object) {
  // Every write is JSON, a delete too: the server refuses another content type.
  const response = await admin.request.fetch(path, {
    method,
    headers: await csrf(admin),
    data: data ?? {},
  })
  expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(
    true,
  )
  return response
}

/** The administrator's workspace, with the notebook that is shared and a page that is not. */
async function household(admin: Page, testInfo: TestInfo) {
  const name = `Household ${stamp(testInfo)}`
  const notebook = `Shared notebook ${stamp(testInfo)}`
  const { workspaceId, pageId } = await workspaceWithPage(admin, name, notebook)
  const unshared = `Private notes ${stamp(testInfo)}`
  const made = await api(admin, 'POST', `/api/workspaces/${workspaceId}/pages`, {
    title: unshared,
    parentId: null,
  })
  const unsharedId = ((await made.json()) as { page: { id: string } }).page.id
  return { name, notebook, notebookId: pageId, unshared, unsharedId, workspaceId }
}

const sharedSection = (page: Page) => page.getByTestId('shared-with-me')

test('someone finds a shared notebook, reads it, is made editor while it is open, and loses it when the share goes', async ({
  page: admin,
  browser,
}, testInfo) => {
  const home = await household(admin, testInfo)
  const guest = await guestThrough(browser, admin, testInfo, 'Anna')
  const share = await api(admin, 'POST', `/api/pages/${home.notebookId}/shares`, {
    email: guest.email,
    role: 'viewer',
  })
  const shareId = ((await share.json()) as { id: string }).id
  const anna = guest.page

  // The section lists it, with who shared it, and opens the page in its workspace.
  await anna.reload()
  await openSidebar(anna)
  await expect(sharedSection(anna)).toContainText(home.notebook)
  await expect(sharedSection(anna)).toContainText('Shared by E2E Admin · Viewer')
  await sharedSection(anna)
    .getByRole('link', { name: new RegExp(home.notebook) })
    .click()
  await closeDrawer(anna)
  await expect(anna.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(home.notebook)

  // Read-only: a viewer share. And only the notebook shows of the workspace.
  const body = anna.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toHaveAttribute('contenteditable', 'false')
  await expect(anna.getByRole('textbox', { name: 'Title', exact: true })).toHaveAttribute(
    'readonly',
    '',
  )
  await openSidebar(anna)
  await expect(anna.getByTestId('workspace-name')).toHaveText(home.name)
  await expect(rowFor(anna, home.notebook)).toBeVisible()
  await expect(anna.locator('[role="treeitem"]').filter({ hasText: home.unshared })).toHaveCount(0)
  await expect(anna.getByRole('button', { name: 'New page' })).toHaveCount(0)
  await closeDrawer(anna)

  // The owner makes them editor while the page is open: they can type at once, without a reload.
  await api(admin, 'POST', `/api/pages/${home.notebookId}/shares`, {
    email: guest.email,
    role: 'editor',
  })
  await expect(body).toHaveAttribute('contenteditable', 'true')
  await body.click()
  await anna.keyboard.type('Milk and eggs')
  await expect(body).toContainText('Milk and eggs')

  // They add a page inside the notebook, and search finds it.
  await openSidebar(anna)
  await rowFor(anna, home.notebook).hover()
  await anna
    .getByRole('button', { name: /^Actions for/ })
    .first()
    .click()
  await anna.getByRole('menuitem', { name: 'Add subpage' }).click()
  const title = `Recipes ${stamp(testInfo)}`
  const field = anna.getByRole('textbox', { name: 'Page title' })
  await expect(field).toBeFocused()
  await field.fill(title)
  await field.press('Enter')
  await expect(rowFor(anna, title)).toBeVisible()
  const found = await anna.request.get(`/api/workspaces/${home.workspaceId}/search?q=Recipes`)
  expect(((await found.json()) as { results: unknown[] }).results).toHaveLength(1)
  const hidden = await anna.request.get(`/api/workspaces/${home.workspaceId}/search?q=Private`)
  expect(((await hidden.json()) as { results: unknown[] }).results).toHaveLength(0)

  // The owner takes the share away: the page closes, and the section empties.
  await api(admin, 'DELETE', `/api/pages/${home.notebookId}/shares/${shareId}`)
  await expect(
    anna.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible()
  await anna.reload()
  await openSidebar(anna)
  await expect(sharedSection(anna)).toHaveCount(0)
  await sendAway(admin, guest)
})

test('someone gives up a shared page with Leave, after being asked', async ({
  page: admin,
  browser,
}, testInfo) => {
  const home = await household(admin, testInfo)
  const guest = await guestThrough(browser, admin, testInfo, 'Bo')
  await api(admin, 'POST', `/api/pages/${home.notebookId}/shares`, {
    email: guest.email,
    role: 'viewer',
  })
  const bo = guest.page
  await bo.reload()
  await openSidebar(bo)

  await sharedSection(bo)
    .getByRole('button', { name: /^Leave/ })
    .click()
  await expect(bo.getByRole('dialog')).toContainText('can share it with you again')
  await bo.getByRole('dialog').getByRole('button', { name: 'Leave', exact: true }).click()

  await expect(sharedSection(bo)).toHaveCount(0)
  const left = await admin.request.get(`/api/pages/${home.notebookId}/shares`)
  expect(
    ((await left.json()) as unknown[]).filter((s) => JSON.stringify(s).includes(guest.email)),
  ).toHaveLength(0)
  await sendAway(admin, guest)
})

test('the owner shares a notebook in the dialog, changes the role while it is open, and takes it away', async ({
  page: admin,
  browser,
}, testInfo) => {
  const home = await household(admin, testInfo)
  const guest = await guestThrough(browser, admin, testInfo, 'Cleo')
  const cleo = guest.page
  await admin.goto(`/p/${home.notebookId}`)
  await expect(admin.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(
    home.notebook,
  )

  // From the row of the notebook in the sidebar: an address with no account is refused in words, under the address.
  await openSidebar(admin)
  await rowFor(admin, home.notebook).hover()
  await admin.getByRole('button', { name: `Actions for ${home.notebook}` }).click()
  await admin.getByRole('menuitem', { name: 'Share…' }).click()
  const dialog = admin.getByRole('dialog', { name: `Share “${home.notebook}”` })
  await expect(dialog).toBeVisible()
  await expect(dialog).toContainText('Nobody has this page yet.')
  await dialog.getByLabel('Email').fill(`nobody-${stamp(testInfo)}@example.com`)
  await dialog.getByTestId('share-add').click()
  await expect(dialog).toContainText('No account has this address')
  await dialog.getByRole('button', { name: 'Close' }).click()
  await expect(dialog).toBeHidden()
  await closeDrawer(admin)

  // From the page itself: viewer is the default, and the person finds the notebook.
  await admin.getByTestId('page-share').click()
  await dialog.getByLabel('Email').fill(guest.email)
  await dialog.getByTestId('share-add').click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Shared with Cleo.')
  const row = dialog.getByTestId('share-row').filter({ hasText: guest.email })
  await expect(row).toContainText('Can view')

  await cleo.reload()
  await openSidebar(cleo)
  await expect(sharedSection(cleo)).toContainText(home.notebook)
  await sharedSection(cleo)
    .getByRole('link', { name: new RegExp(home.notebook) })
    .click()
  await closeDrawer(cleo)
  const body = cleo.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toHaveAttribute('contenteditable', 'false')

  // The role changes in the dialog: the open page can be typed in at once.
  await row.getByTestId('share-role').click()
  await admin.getByRole('menuitemradio', { name: 'Can edit' }).click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Cleo can now edit this page.')
  await expect(row).toContainText('Can edit')
  await expect(body).toHaveAttribute('contenteditable', 'true')

  // Taking it away asks first, and the page closes for the other person.
  await row.getByTestId('share-remove').click()
  await expect(dialog).toContainText('They lose it and everything in it.')
  await row.getByTestId('share-confirm-remove').click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Cleo no longer has this page.')
  await expect(dialog.getByTestId('share-row')).toHaveCount(0)
  await expect(
    cleo.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible()
  await dialog.getByRole('button', { name: 'Close' }).click()
  await sendAway(admin, guest)
})
