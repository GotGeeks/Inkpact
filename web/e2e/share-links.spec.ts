import type { Browser, Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import { csrf, sharedWorkspaceId } from './helpers'

/**
 * Share links (run 2.4, PR 4): someone without an account opens a link the owner made, in a browser context of their own,
 * types its password, and reads and edits the page live with the owner; a view link cannot type; and revoking the link
 * while it is open closes the guest's page. The links are made through the API: the dialog has its own spec (sharing).
 * The pages are made in the workspace setup made, as an account may own only so many workspaces and the specs share one.
 */

const PASSWORD = 'a long passphrase for the link'
const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`

async function post(owner: Page, path: string, data: object) {
  const response = await owner.request.post(path, { headers: await csrf(owner), data })
  expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true)
  return response.json() as Promise<Record<string, unknown>>
}

/** A folder with a page in it, in the shared workspace. */
async function folder(owner: Page, testInfo: TestInfo) {
  const workspaceId = await sharedWorkspaceId(owner.request)
  const title = `Linked folder ${stamp(testInfo)}`
  const made = await post(owner, `/api/workspaces/${workspaceId}/pages`, {
    title,
    parentId: null,
    kind: 'folder',
  })
  const pageId = (made.page as { id: string }).id
  const below = await post(owner, `/api/workspaces/${workspaceId}/pages`, {
    title: 'Below it',
    parentId: pageId,
  })
  return { title, pageId, childId: (below.page as { id: string }).id }
}

/** A link to the page; its address as this browser reaches the app (the token is the fragment). */
async function link(owner: Page, pageId: string, role: 'viewer' | 'editor', password?: string) {
  const made = await post(owner, `/api/pages/${pageId}/links`, { role, password })
  return { id: made.id as string, address: `/s${new URL(made.url as string).hash}` }
}

/** A browser with no account, its CSP and errors watched. */
async function guestBrowser(browser: Browser) {
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  const watched = await watchPage(page)
  return { context, page, ...watched }
}

const editorOf = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')

test('someone without an account opens an edit link with its password, and edits live with the owner until it is revoked', async ({
  page: owner,
  browser,
}, testInfo) => {
  const home = await folder(owner, testInfo)
  const edit = await link(owner, home.pageId, 'editor', PASSWORD)
  const guest = await guestBrowser(browser)

  // The token leaves the address bar at once; the password is asked, a wrong one refused in words.
  await guest.page.goto(edit.address)
  await expect(guest.page.getByRole('heading', { name: 'This link has a password' })).toBeVisible()
  expect(new URL(guest.page.url()).hash).toBe('')
  await guest.page.getByLabel('Password').fill('not the password')
  await guest.page.getByRole('button', { name: 'Open' }).click()
  await expect(guest.page.getByText('That is not the password.')).toBeVisible()
  await guest.page.getByLabel('Password').fill(PASSWORD)
  await guest.page.getByRole('button', { name: 'Open' }).click()

  // The folder, what is in it, and nothing else of the app.
  await expect(guest.page.getByTestId('guest-title')).toHaveText(home.title)
  expect(new URL(guest.page.url()).pathname).toBe(`/s/${edit.id}/${home.pageId}`)
  await expect(
    guest.page.getByRole('navigation', { name: 'Pages in this link' }).getByRole('link'),
  ).toHaveText([home.title, 'Below it'])
  await expect(guest.page.getByTestId('sidebar')).toHaveCount(0)

  await expect(guest.page.getByTestId('guest-folder')).toBeVisible()
  await expect(guest.page.getByTestId('editor')).toHaveCount(0)

  // The page in it opens from the list.
  await guest.page.getByRole('link', { name: 'Below it' }).click()
  await expect(guest.page.getByTestId('guest-title')).toHaveText('Below it')

  // The guest types; the owner sees it live, and the other way round.
  await owner.goto(`/p/${home.childId}`)
  await expect(editorOf(owner)).toHaveAttribute('contenteditable', 'true')
  await expect(editorOf(guest.page)).toHaveAttribute('contenteditable', 'true')
  await editorOf(guest.page).click()
  await guest.page.keyboard.type('Typed by the guest')
  await expect(editorOf(owner)).toContainText('Typed by the guest')
  await editorOf(owner).click()
  await owner.keyboard.press('Control+End')
  await owner.keyboard.press('Enter')
  await owner.keyboard.type('Typed by the owner')
  await expect(editorOf(guest.page)).toContainText('Typed by the owner')

  // A reload needs no token: the link's cookie is enough.
  await guest.page.reload()
  await expect(editorOf(guest.page)).toContainText('Typed by the owner')

  // Revoked while it is open: the guest's page closes and says so.
  const revoked = await owner.request.delete(`/api/pages/${home.pageId}/links/${edit.id}`, {
    headers: await csrf(owner),
    data: {},
  })
  expect(revoked.status()).toBe(204)
  await expect(guest.page.getByRole('heading', { name: 'This link no longer works' })).toBeVisible()
  await expect(guest.page.getByTestId('editor')).toHaveCount(0)

  expect(guest.violations, 'CSP violations of the guest').toEqual([])
  expect(guest.errors, 'errors of the guest').toEqual([])
  await guest.context.close()
})

test('a view link reads and cannot type, and a link that does not exist says so', async ({
  page: owner,
  browser,
}, testInfo) => {
  const home = await folder(owner, testInfo)
  const view = await link(owner, home.pageId, 'viewer')
  const guest = await guestBrowser(browser)

  await guest.page.goto(view.address)
  await expect(guest.page.getByTestId('guest-title')).toHaveText(home.title)
  await guest.page.getByRole('link', { name: 'Below it' }).click()
  await expect(guest.page.getByTestId('guest-role')).toHaveText(
    'You can read this page with the link.',
  )
  await expect(editorOf(guest.page)).toHaveAttribute('contenteditable', 'false')

  await guest.page.goto(`/s#${'x'.repeat(43)}`)
  await expect(guest.page.getByRole('heading', { name: 'This link does not work' })).toBeVisible()

  expect(guest.violations, 'CSP violations of the guest').toEqual([])
  expect(guest.errors, 'errors of the guest').toEqual([])
  await guest.context.close()
})
