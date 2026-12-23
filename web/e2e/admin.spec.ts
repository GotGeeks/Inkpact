import type { Page, TestInfo } from '@playwright/test'
import { SOLO, SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import {
  closeDrawer,
  csrf,
  expectHome,
  expectLoginPage,
  openUserMenu,
  secondPerson,
  sharedWorkspaceId,
  signInThroughTheForm,
} from './helpers'

/**
 * The administrator's page (run 2.9) against the real server: blocking someone who is signed in elsewhere, reading about it
 * in the security log, and what someone else gets. What each part shows is in its unit tests.
 */

const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`

async function openAdministration(page: Page) {
  await page.goto('/')
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Administration', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByRole('heading', { level: 1, name: 'Administration' })).toBeVisible()
}

const part = (page: Page, name: string) =>
  page
    .getByRole('navigation', { name: 'Parts of the administration' })
    .getByRole('link', { name, exact: true })

async function choose(page: Page, filter: string, choice: string) {
  await page.getByTestId(filter).click()
  await page.getByRole('menuitemradio', { name: choice, exact: true }).click()
}

test('someone who is blocked leaves at once and stays out until they are unblocked, and the log says so', async ({
  page: admin,
  browser,
}, testInfo) => {
  test.slow()
  const id = stamp(testInfo)
  const name = `Blocked ${id}`
  const email = `blocked-${id}@example.com`.toLowerCase()
  const other = await secondPerson(browser, admin, name, email)

  // They have a page open, so that there is a connection to close.
  const made = await admin.request.post(
    `/api/workspaces/${await sharedWorkspaceId(admin.request)}/pages`,
    { headers: await csrf(admin), data: { title: `For ${name}`, parentId: null } },
  )
  const pageId = ((await made.json()) as { page: { id: string } }).page.id
  await other.page.goto(`/p/${pageId}`)
  await expect(other.page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')

  await openAdministration(admin)
  await expect(admin).toHaveURL(/\/admin\/people$/)
  const row = admin.getByTestId('person').filter({ hasText: email })
  await expect(row).toContainText('1 device signed in')
  await row.getByRole('button', { name: `Block ${name}` }).click()
  await expect(row.getByText(`Block ${name}?`)).toBeFocused()
  await row.getByRole('button', { name: 'Block', exact: true }).click()
  await expect(admin.getByTestId('people-done')).toHaveText(`${name} is blocked.`)
  await expect(row.getByTestId('blocked')).toBeVisible()

  // Without touching anything there.
  await expectLoginPage(other.page)
  await signInThroughTheForm(other.page, 'a long passphrase for the second', email)
  await expect(other.page.getByRole('alert')).toContainText('This account is blocked.')

  await row.getByRole('button', { name: `Unblock ${name}` }).click()
  await expect(admin.getByTestId('people-done')).toHaveText(`${name} can sign in again.`)
  await signInThroughTheForm(other.page, 'a long passphrase for the second', email)
  await expectHome(other.page)

  await part(admin, 'Security log').click()
  await expect(admin).toHaveURL(/\/admin\/log$/)
  await choose(admin, 'log-person', name)
  const events = admin.getByTestId('event')
  await expect(events.filter({ hasText: `${name} tried to sign in, but is blocked` })).toHaveCount(
    1,
  )
  await expect(events.first()).toContainText(`${name} signed in`)
  await choose(admin, 'log-kind', 'Accounts')
  await expect(events).toHaveCount(3)
  await expect(events.nth(0)).toContainText(`${name} was unblocked by the administrator`)
  await expect(events.nth(1)).toContainText(`${name} was blocked by the administrator`)
  await expect(events.nth(2)).toContainText(`${name} made an account`)

  await other.leave()
})

test('the other parts read the real server, and a backup is asked for', async ({ page }) => {
  await openAdministration(page)
  await expect(page.getByTestId('server-health')).toContainText('A development build')

  await part(page, 'Storage').click()
  await expect(page.getByTestId('total-database').locator('dd')).toHaveText(/\d+ (MB|GB)$/)
  await expect(page.getByTestId('person-use').filter({ hasText: SOLO.displayName })).toHaveCount(1)
  await expect(page.getByTestId('refused')).not.toContainText('Loading')

  await part(page, 'Backups').click()
  await expect(page.getByTestId('backups')).toContainText('The daily backup is off')
  await page.getByRole('button', { name: 'Back up now' }).click()
  // It works only where the machine has pg_dump: either way the page says how it ended.
  await expect(
    page.getByTestId('backup-failure').or(page.getByText('The backup is made.')),
  ).toBeVisible({ timeout: 20_000 })
})

test.describe('someone who is not the administrator', () => {
  test.use({ storageState: SOLO_STATE_FILE })

  test('has no link to the page, and is told whom it is for', async ({ page }) => {
    await page.goto('/')
    await openUserMenu(page)
    await expect(page.getByRole('menuitem', { name: 'Settings', exact: true })).toBeVisible()
    await expect(page.getByRole('menuitem', { name: 'Administration' })).toHaveCount(0)

    await page.goto('/admin/log')
    await expect(page.getByTestId('admin-only')).toBeVisible()
    await expect(page.getByTestId('log')).toHaveCount(0)
    expect((await page.request.get('/api/admin/audit')).status()).toBe(403)
  })
})
