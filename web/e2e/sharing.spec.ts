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

test('the owner shares a notebook in the dialog; the other person finds it, reads it, is made editor while it is open, and loses it when the share goes', async ({
  page: admin,
  browser,
}, testInfo) => {
  // Two people and a new account, through every step of a share: over thirty seconds on a busy machine.
  test.setTimeout(120_000)
  const home = await household(admin, testInfo)
  const guest = await guestThrough(browser, admin, testInfo, 'Anna')
  const anna = guest.page

  // The owner shares the notebook in the dialog, from its row in the sidebar: an address with no account is refused in
  // words, under the address, and then the person is added (as a viewer, which is the default).
  await admin.goto(`/p/${home.notebookId}`)
  await expect(admin.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(
    home.notebook,
  )
  await openSidebar(admin)
  await rowFor(admin, home.notebook).hover()
  await admin.getByRole('button', { name: `Actions for ${home.notebook}` }).click()
  await admin.getByRole('menuitem', { name: 'Share…' }).click()
  const dialog = admin.getByRole('dialog', { name: `Share “${home.notebook}”` })
  await expect(dialog).toContainText('Nobody has this page yet.')
  await dialog.getByLabel('Email').fill(`nobody-${stamp(testInfo)}@example.com`)
  await dialog.getByTestId('share-add').click()
  await expect(dialog).toContainText('No account has this address')
  await dialog.getByLabel('Email').fill(guest.email)
  await dialog.getByTestId('share-add').click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Shared with Anna.')
  const row = dialog.getByTestId('share-row').filter({ hasText: guest.email })
  await expect(row).toContainText('Can view')
  await dialog.getByRole('button', { name: 'Close' }).click()
  await expect(dialog).toBeHidden()
  await closeDrawer(admin)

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
  await expect(anna.getByTestId('add-menu-button')).toHaveCount(0)
  await closeDrawer(anna)

  // The owner makes them editor while the page is open: they can type at once, without a reload.
  await admin.getByTestId('page-share').click()
  await row.getByTestId('share-role').click()
  await admin.getByRole('menuitemradio', { name: 'Can edit' }).click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Anna can now edit this page.')
  await expect(row).toContainText('Can edit')
  await dialog.getByRole('button', { name: 'Close' }).click()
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

  // A picture of a private page is pasted into the shared notebook: it gets a file of its own there, which shows to the
  // other person, who may not read the private page, and which stays when the private page goes to the trash.
  const upload = await admin.request.post(
    `/api/pages/${home.unsharedId}/attachments?name=dot.png`,
    {
      headers: { ...(await csrf(admin)), 'Content-Type': 'application/octet-stream' },
      data: Buffer.from(
        'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
        'base64',
      ),
    },
  )
  expect(upload.status()).toBe(201)
  const original = ((await upload.json()) as { id: string }).id
  const adminBody = admin.getByTestId('editor').locator('.ProseMirror')
  await adminBody.click()
  await adminBody.evaluate((editor, id) => {
    const data = new DataTransfer()
    data.setData('text/html', `<img data-attachment-id="${id}" alt="dot">`)
    editor.dispatchEvent(
      new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }),
    )
  }, original)
  const copy = admin.locator(
    `.ProseMirror img[data-attachment-id]:not([data-attachment-id="${original}"])`,
  )
  await expect(copy).toHaveCount(1)
  const copyId = (await copy.getAttribute('data-attachment-id'))!
  // The other person is on the page they made inside the notebook: back to the notebook.
  await anna.goto(`/p/${home.notebookId}`)
  const seen = anna.locator(`.ProseMirror img[data-attachment-id="${copyId}"]`)
  await expect(seen).toHaveCount(1)
  await expect
    .poll(() => seen.evaluate((img: HTMLImageElement) => img.naturalWidth))
    .toBeGreaterThan(0)
  expect((await anna.request.get(`/api/attachments/${copyId}`)).status()).toBe(200)
  expect((await anna.request.get(`/api/attachments/${original}`)).status()).toBe(404)
  await api(admin, 'POST', `/api/pages/${home.unsharedId}/trash`)
  await anna.reload()
  await expect(anna.locator(`.ProseMirror img[data-attachment-id="${copyId}"]`)).toHaveCount(1)
  await expect
    .poll(() =>
      anna
        .locator(`.ProseMirror img[data-attachment-id="${copyId}"]`)
        .evaluate((img: HTMLImageElement) => img.naturalWidth),
    )
    .toBeGreaterThan(0)

  // The owner takes the share away: the page closes, and the section empties.
  await admin.getByTestId('page-share').click()
  await row.getByTestId('share-remove').click()
  await expect(dialog).toContainText('They lose it and everything in it.')
  await row.getByTestId('share-confirm-remove').click()
  await expect(dialog.getByTestId('share-done')).toHaveText('Anna no longer has this page.')
  await expect(dialog.getByTestId('share-row')).toHaveCount(0)
  await dialog.getByRole('button', { name: 'Close' }).click()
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

test('the owner makes a link with a password in the dialog, its address opens it, and revoking it ends it', async ({
  page: admin,
  browser,
}, testInfo) => {
  // In the workspace setup made: an account may own only so many workspaces, and the specs share one.
  const workspaceId = await sharedWorkspaceId(admin.request)
  const title = `Linked page ${stamp(testInfo)}`
  const made = await api(admin, 'POST', `/api/workspaces/${workspaceId}/pages`, {
    title,
    parentId: null,
  })
  const pageId = ((await made.json()) as { page: { id: string } }).page.id

  await admin.goto(`/p/${pageId}`)
  await expect(admin.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(title)
  await admin.getByTestId('page-share').click()
  const dialog = admin.getByRole('dialog', { name: `Share “${title}”` })
  const links = dialog.getByTestId('share-links')
  await expect(links).toContainText('This page has no links.')

  // A password that is too short is refused under its field; then an edit link with a good one.
  await links.getByLabel('Edit', { exact: true }).check()
  await links.getByLabel('Password (optional)').fill('short')
  await links.getByTestId('link-make').click()
  await expect(links).toContainText('The password needs at least 8 characters.')
  await links.getByLabel('Password (optional)').fill(PASSWORD)
  await links.getByTestId('link-make').click()

  // The address is shown once, on this origin, with the token in the fragment.
  const address = await links.getByLabel('The new link').inputValue()
  expect(address).toMatch(new RegExp(`^${new URL(admin.url()).origin}/s#[A-Za-z0-9_-]{43}$`))
  const row = links.getByTestId('link-row')
  await expect(row).toHaveCount(1)
  await expect(row).toContainText('Can edit')
  await expect(row).toContainText('With a password')
  await expect(row).toContainText('No end date')
  await expect(row).not.toContainText(address.split('#')[1]!)

  // Someone without an account opens it with the address's token and the password.
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const guest = await context.newPage()
  const open = async () =>
    guest.request.post('/api/links/open', {
      headers: await csrf(guest),
      data: { token: address.split('#')[1], password: PASSWORD },
    })
  const opened = await open()
  expect(opened.status()).toBe(200)
  expect(((await opened.json()) as { pageId: string; role: string }).role).toBe('editor')

  // Revoked after a question, the link no longer opens.
  await row.getByTestId('link-revoke').click()
  await expect(row.getByRole('group')).toContainText('Revoke this link?')
  await row.getByTestId('link-confirm-revoke').click()
  await expect(links.getByTestId('link-done')).toHaveText('The link was revoked.')
  await expect(links.getByTestId('link-row')).toHaveCount(0)
  await expect(links.getByTestId('link-created')).toHaveCount(0)
  const refused = await open()
  expect(refused.status()).toBe(404)
  await context.close()
})
