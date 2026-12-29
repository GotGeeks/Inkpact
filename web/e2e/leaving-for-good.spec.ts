import { Buffer } from 'node:buffer'
import type { Browser, Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import {
  csrf,
  expectHome,
  expectLoginPage,
  inviteThroughApi,
  openOwnWorkspace,
  openSettings,
  secondPerson,
  sharedWorkspaceId,
  signInThroughTheForm,
  workspaceWithPage,
} from './helpers'

/**
 * Deleting a workspace or an account, handing a workspace over, and the limit on files (run 2.9c), against the real server
 * and with the other person looking on. What each question says is in its unit tests.
 */

const PASSWORD = 'a long passphrase for the second'
const PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
)
const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
const editor = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')
/** A notice in the toast area. The screen-reader copy of it is left out. */
const notice = (page: Page, text: string | RegExp) =>
  page.getByRole('region', { name: /Notifications/ }).getByText(text)

/** A workspace of the administrator's with one page, and somebody new who is an editor in it and has that page open. */
async function sharedWithSomeone(browser: Browser, admin: Page, testInfo: TestInfo) {
  const id = stamp(testInfo)
  const name = `Ends ${id}`
  const made = await workspaceWithPage(admin, name, `Read ${id}`)
  const link = await inviteThroughApi(admin, made.workspaceId, `ends-${id}@example.com`, 'editor')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  const watched = await watchPage(page)
  await page.goto(link)
  await page.getByLabel('Your name').fill(`Mira ${id}`)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(page)
  await page.goto(`/p/${made.pageId}`)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  return { ...made, name, person: `Mira ${id}`, context, page, watched }
}

async function deleteWorkspace(page: Page, name: string) {
  const part = page.getByTestId('delete-workspace')
  await part.getByRole('button', { name: 'Delete this workspace' }).click()
  await part.getByLabel('Type the name of the workspace').fill(name)
  await part.getByRole('button', { name: 'Delete for good' }).click()
}

test('a workspace that its owner deletes goes for whoever has a page of it open', async ({
  page: admin,
  browser,
}, testInfo) => {
  const shared = await sharedWithSomeone(browser, admin, testInfo)

  await admin.goto(`/p/${shared.pageId}`)
  await expect(admin.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await openSettings(admin, 'Workspace')
  const part = admin.getByTestId('delete-workspace')
  await deleteWorkspace(admin, 'Another name')
  await expect(part.getByText('That is not the name of this workspace.')).toBeVisible()
  await expect(part.getByTestId('delete-workspace-members')).toHaveText(
    '1 other member loses it too.',
  )
  await part.getByLabel('Type the name of the workspace').fill(shared.name)
  await part.getByRole('button', { name: 'Delete for good' }).click()
  await expectHome(admin)
  await expect(notice(admin, `“${shared.name}” was deleted for good.`)).toBeVisible()

  // Without touching anything there.
  await expect(notice(shared.page, `You are no longer in “${shared.name}”`)).toBeVisible()
  await expect(
    shared.page.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible()
  expect((await admin.request.get(`/api/pages/${shared.pageId}`)).status()).toBe(404)
  await shared.page.getByRole('main').getByRole('link').click()
  await expectHome(shared.page)
  expect(shared.watched).toEqual({ violations: [], errors: [] })
  await shared.context.close()
})

test('what someone typed offline in a workspace that went stays on their device, and they are told', async ({
  page: admin,
  browser,
}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'the same on every device')
  const shared = await sharedWithSomeone(browser, admin, testInfo)
  await shared.context.setOffline(true)
  await expect(shared.page.getByTestId('sync-status')).toHaveAttribute('data-state', 'offline')
  await editor(shared.page).click()
  await shared.page.keyboard.type('typed on the train')
  await expect(shared.page.getByTestId('sync-status')).toHaveAttribute('data-local', 'saved')

  await admin.goto(`/p/${shared.pageId}`)
  // The settings are those of the workspace that is open, which is the page's once the server has answered for it.
  await expect(admin.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await openSettings(admin, 'Workspace')
  await deleteWorkspace(admin, shared.name)
  await expectHome(admin)

  await shared.context.setOffline(false)
  await expect(
    shared.page.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible({ timeout: 30_000 })
  await expect(shared.page.getByRole('main').getByRole('alert')).toContainText('on this device')
  await shared.context.close()
})

test('a workspace that is handed over is the other person’s, who can delete it', async ({
  page: admin,
  browser,
}, testInfo) => {
  const shared = await sharedWithSomeone(browser, admin, testInfo)
  await admin.goto(`/p/${shared.pageId}`)
  // The settings are those of the workspace that is open, which is the page's once the server has answered for it.
  await expect(admin.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await openSettings(admin, 'Workspace')
  const row = admin.getByTestId('member').filter({ hasText: shared.person })
  await row.getByRole('button', { name: `Hand over to ${shared.person}` }).click()
  await row.getByRole('group').getByRole('button', { name: 'Hand over' }).click()
  await expect(admin.getByTestId('members-done')).toContainText(`${shared.person} is the owner now`)
  await expect(admin.getByTestId('delete-workspace')).toHaveCount(0)
  await expect(admin.getByRole('button', { name: 'Leave this workspace' })).toBeVisible()

  await shared.page.reload()
  await expect(shared.page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await openSettings(shared.page, 'Workspace')
  await deleteWorkspace(shared.page, shared.name)
  await expectHome(shared.page)
  expect((await admin.request.get(`/api/pages/${shared.pageId}`)).status()).toBe(404)
  await shared.context.close()
})

test('someone deletes their own account, and what they wrote in a workspace of others stays', async ({
  page: admin,
  browser,
}, testInfo) => {
  const id = stamp(testInfo)
  const email = `goes-${id}@example.com`.toLowerCase()
  const other = await secondPerson(browser, admin, `Goes ${id}`, email)
  const made = await other.page.request.post(
    `/api/workspaces/${await sharedWorkspaceId(admin.request)}/pages`,
    { headers: await csrf(other.page), data: { title: `Stays ${id}`, parentId: null } },
  )
  const pageId = ((await made.json()) as { page: { id: string } }).page.id

  await openSettings(other.page)
  const part = other.page.getByTestId('delete-account')
  await part.getByRole('button', { name: 'Delete my account' }).click()
  await expect(part.getByTestId('delete-account-preview')).toContainText('that only you use')
  await part.getByLabel('Your password').fill('not my password')
  await part.getByRole('button', { name: 'Delete my account for good' }).click()
  await expect(part.getByText('That is not your current password.')).toBeVisible()
  await part.getByLabel('Your password').fill(PASSWORD)
  await part.getByRole('button', { name: 'Delete my account for good' }).click()

  await expectLoginPage(other.page)
  await expect(other.page.getByTestId('account-deleted')).toHaveText('Your account is deleted.')
  await signInThroughTheForm(other.page, PASSWORD, email)
  await expect(other.page.getByRole('alert')).toBeVisible()
  await expectLoginPage(other.page)
  expect((await admin.request.get(`/api/pages/${pageId}`)).status()).toBe(200)
  await other.leave()
})

test('the administrator deletes someone, who is signed out at once', async ({
  page: admin,
  browser,
}, testInfo) => {
  test.slow()
  const id = stamp(testInfo)
  const name = `Removed ${id}`
  const email = `removed-${id}@example.com`.toLowerCase()
  const other = await secondPerson(browser, admin, name, email)
  // They have a page open, so that there is a connection to close.
  await openOwnWorkspace(other.page, `Own ${id}`, `Own page ${id}`)
  await expect(other.page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')

  await admin.goto('/admin/people')
  const row = admin.getByTestId('person').filter({ hasText: email })
  await row.getByRole('button', { name: `Delete the account of ${name}` }).click()
  await expect(row.getByTestId('delete-person')).toContainText('that nobody else uses')
  await row.getByRole('button', { name: 'Delete for good' }).click()
  await expect(admin.getByTestId('people-done')).toHaveText(`The account of ${name} is deleted.`)
  await expect(row).toHaveCount(0)

  await expectLoginPage(other.page)
  await other.leave()
})

test('a file over someone’s limit is refused with what to do about it, and typing goes on', async ({
  page: admin,
  browser,
}, testInfo) => {
  test.slow()
  const id = stamp(testInfo)
  const name = `Limited ${id}`
  const email = `limited-${id}@example.com`.toLowerCase()
  const other = await secondPerson(browser, admin, name, email)

  await admin.goto('/admin/people')
  const row = admin.getByTestId('person').filter({ hasText: email })
  await row.getByRole('button', { name: `Limit on files: ${name}` }).click()
  await row.getByLabel('A limit of their own').check()
  await row.getByLabel('Limit in GB').fill('0.000001')
  await row.getByRole('button', { name: 'Save' }).click()
  await expect(row.getByTestId('person-limit')).toContainText('set for this person')

  await openOwnWorkspace(other.page, `Small ${id}`, `Page ${id}`)
  await expect(other.page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await editor(other.page).click()
  const chooser = other.page.waitForEvent('filechooser')
  if (testInfo.project.name === 'desktop') {
    await other.page.keyboard.type('/image')
    await expect(other.page.getByRole('option')).toHaveCount(1)
    await other.page.keyboard.press('Enter')
  } else await other.page.getByTestId('toolbar-image').tap()
  await (
    await chooser
  ).setFiles({
    name: 'large.png',
    mimeType: 'image/png',
    buffer: Buffer.concat([PNG, Buffer.alloc(2000)]),
  })
  await expect(notice(other.page, 'you have reached your limit on files')).toBeVisible()
  await expect(editor(other.page).locator('img[data-attachment-id]')).toHaveCount(0)

  await editor(other.page).click()
  await other.page.keyboard.type('still typing')
  await expect(editor(other.page)).toContainText('still typing')
  await expect(other.page.getByTestId('sync-status')).toHaveAttribute('data-unsent', 'false')
  await openSettings(other.page)
  await expect(other.page.getByTestId('account-storage')).toContainText('of at most 1 kB')
  await other.leave()
})
