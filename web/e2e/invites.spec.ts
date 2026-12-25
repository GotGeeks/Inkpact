import type { Browser, Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test } from './fixtures'
import {
  closeDrawer,
  expectHome,
  expectLoginPage,
  inviteThroughApi,
  keyOf,
  openSidebar,
  openUserMenu,
  recordAddresses,
  removeFromShared,
  rowFor,
  sharedWorkspaceId,
  signOut,
  workspaceWithPage,
} from './helpers'

/**
 * Invites (run 2.1, PR 2). The administrator (the account the specs share) makes a workspace of its own per test, with a
 * unique name, and invites a fresh address into it, so the shared workspace never gets members. Each invitee works in a
 * browser context of their own, as on another device.
 */

const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
const unique = (testInfo: TestInfo, name: string) => `${name} ${stamp(testInfo)}`
const address = (testInfo: TestInfo, who: string) => `${who}-${stamp(testInfo)}@example.com`
const PASSWORD = 'a long passphrase for the invitee'

async function openSettings(page: Page) {
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByTestId('workspace-settings')).toBeVisible()
}

async function expectOpen(page: Page, name: string) {
  await openSidebar(page)
  await expect(page.getByTestId('workspace-name')).toHaveText(name)
}

/** Someone without an account opens the link in a browser of their own and makes one; the page is left in the app. */
async function signUpThrough(browser: Browser, link: string, name: string) {
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  await page.goto(link)
  await expect(page.getByRole('heading', { level: 1, name: 'You are invited' })).toBeVisible()
  await page.getByLabel('Your name').fill(name)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(page)
  return { context, page }
}

test('the administrator invites someone new, who makes an account through the link and edits a page', async ({
  page,
  browser,
}, testInfo) => {
  const workspace = unique(testInfo, 'Household')
  const title = unique(testInfo, 'Shopping list')
  const email = address(testInfo, 'anna')
  const { pageId } = await workspaceWithPage(page, workspace, title)
  // The page link opens that workspace, so the settings are the workspace's.
  await page.goto(`/p/${pageId}`)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(title)
  await openSettings(page)

  const invites = page.getByTestId('workspace-invites')
  await invites.getByLabel('Email').fill(email)
  await invites.getByLabel('Editor: reads and changes pages').check()
  await invites.getByRole('button', { name: 'Create invite link' }).click()
  const linkField = page.locator('#invite-link')
  await expect(linkField).toHaveValue(/\/invite#/)
  await expect(page.getByTestId('invite-link')).toContainText('It works once, for that address')
  await expect(page.getByTestId('open-invite').filter({ hasText: email })).toContainText('Editor')
  const link = await linkField.inputValue()

  const invitee = await signUpThrough(browser, link, 'Anna')
  await expectOpen(invitee.page, workspace)
  await rowFor(invitee.page, title).click()
  await closeDrawer(invitee.page)
  const body = invitee.page.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toHaveAttribute('contenteditable', 'true')
  await body.click()
  await invitee.page.keyboard.type('Milk from Anna')

  // The administrator sees it: the invitee is in the workspace, and the invite is no longer open.
  await page.goto(`/p/${pageId}`)
  await expect(page.getByTestId('editor').locator('.ProseMirror')).toContainText('Milk from Anna')
  await openSettings(page)
  await expect(page.getByTestId('open-invite').filter({ hasText: email })).toHaveCount(0)

  // The link works once.
  await invitee.page.goto(link)
  await expect(
    invitee.page.getByRole('heading', { level: 1, name: 'This invite has been used' }),
  ).toBeVisible()
  await invitee.context.close()
})

test('a viewer reads the pages and cannot change anything', async ({ page, browser }, testInfo) => {
  const workspace = unique(testInfo, 'Reading room')
  const title = unique(testInfo, 'Notice board')
  const { workspaceId } = await workspaceWithPage(page, workspace, title)
  const link = await inviteThroughApi(page, workspaceId, address(testInfo, 'viewer'), 'viewer')

  const invitee = await signUpThrough(browser, link, 'Vera')
  await expectOpen(invitee.page, workspace)
  // No buttons to make or move pages in a workspace the person only reads.
  await expect(invitee.page.getByRole('button', { name: 'New page' })).toHaveCount(0)
  await rowFor(invitee.page, title).click()
  await closeDrawer(invitee.page)

  await expect(invitee.page.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(title)
  await expect(invitee.page.getByRole('textbox', { name: 'Title', exact: true })).not.toBeEditable()
  await expect(invitee.page.getByTestId('editor').locator('.ProseMirror')).toHaveAttribute(
    'contenteditable',
    'false',
  )
  await invitee.context.close()
})

test('the owner removes an editor, whose open page stops syncing and whose switcher drops the workspace', async ({
  page,
  browser,
}, testInfo) => {
  const workspace = unique(testInfo, 'Garden club')
  const title = unique(testInfo, 'Planting plan')
  const { workspaceId, pageId } = await workspaceWithPage(page, workspace, title)
  const link = await inviteThroughApi(page, workspaceId, address(testInfo, 'eddie'), 'editor')
  const invitee = await signUpThrough(browser, link, 'Eddie')
  await invitee.page.goto(`/p/${pageId}`)
  const body = invitee.page.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toHaveAttribute('contenteditable', 'true')
  await body.click()
  await invitee.page.keyboard.type('Tulips')
  await page.goto(`/p/${pageId}`)
  await expect(page.getByTestId('editor').locator('.ProseMirror')).toContainText('Tulips')

  await openSettings(page)
  const row = page.getByTestId('member').filter({ hasText: 'Eddie' })
  await row.getByRole('button', { name: 'Remove Eddie' }).click()
  await expect(row.getByRole('group')).toContainText('Remove Eddie from this workspace?')
  await row.getByRole('group').getByRole('button', { name: 'Remove', exact: true }).click()
  await expect(page.getByTestId('members-done')).toHaveText('Eddie is no longer in this workspace.')
  await expect(page.getByTestId('member').filter({ hasText: 'Eddie' })).toHaveCount(0)

  // The page Eddie has open ends at once, without a reload, and their own workspace opens.
  await expect(
    invitee.page.getByRole('heading', { level: 1, name: 'This page could not be found' }),
  ).toBeVisible()
  await expectOpen(invitee.page, 'Private')
  await invitee.page.getByTestId('workspace-switcher').click()
  await expect(
    invitee.page.getByRole('menuitemradio', { name: new RegExp(workspace) }),
  ).toHaveCount(0)
  await invitee.context.close()
})

test('someone with an account signs in from the link and joins', async ({
  page,
  browser,
}, testInfo) => {
  // An account first, made through an invite to one workspace; then an invite to a second one.
  const email = address(testInfo, 'bert')
  const first = await workspaceWithPage(page, unique(testInfo, 'First'), unique(testInfo, 'One'))
  const invitee = await signUpThrough(
    browser,
    await inviteThroughApi(page, first.workspaceId, email, 'editor'),
    'Bert',
  )
  await invitee.context.close()
  const second = unique(testInfo, 'Second')
  const { workspaceId } = await workspaceWithPage(page, second, unique(testInfo, 'Two'))
  const link = await inviteThroughApi(page, workspaceId, email, 'editor')

  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const other = await context.newPage()
  await other.goto(link)
  await other.getByRole('button', { name: 'Sign in to accept' }).click()
  await expectLoginPage(other)
  await other.getByLabel('Email').fill(email)
  await other.getByLabel('Password').fill(PASSWORD)
  await other.getByRole('button', { name: 'Sign in' }).click()
  await other.getByRole('button', { name: `Join ${second}` }).click()

  await expectHome(other)
  await expectOpen(other, second)
  await context.close()
})

test('an owner who is not the administrator cannot invite someone without an account', async ({
  page,
  browser,
}, testInfo) => {
  const { workspaceId } = await workspaceWithPage(
    page,
    unique(testInfo, 'Lent'),
    unique(testInfo, 'A page'),
  )
  const invitee = await signUpThrough(
    browser,
    await inviteThroughApi(page, workspaceId, address(testInfo, 'cleo'), 'editor'),
    'Cleo',
  )
  // Their own workspace, which they own.
  await invitee.page.goto('/')
  const switcher = invitee.page.getByTestId('workspace-switcher')
  await openSidebar(invitee.page)
  await switcher.click()
  await invitee.page.getByRole('menuitemradio', { name: 'Private Owner', exact: true }).click()
  await expectOpen(invitee.page, 'Private')
  await openSettings(invitee.page)

  const invites = invitee.page.getByTestId('workspace-invites')
  await expect(invites).toContainText('needs an invite from the administrator')
  await invites.getByLabel('Email').fill(address(testInfo, 'nobody'))
  await invites.getByRole('button', { name: 'Create invite link' }).click()

  await expect(invitee.page.locator('#invite-address-error')).toHaveText(
    'Only the administrator can invite someone who has no account yet.',
  )
  await expect(invitee.page.getByTestId('invite-link')).toHaveCount(0)
  await invitee.context.close()
})

test('the key of an invite is in no address on the way, for someone new and for someone who signs in first', async ({
  page,
  browser,
}, testInfo) => {
  // Into the workspace the specs share, and out of it again: the administrator's list of workspaces is nearly full.
  const email = address(testInfo, 'kim')
  const shared = await sharedWorkspaceId(page.request)
  const first = await inviteThroughApi(page, shared, email, 'viewer')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const kim = await context.newPage()
  const seen = recordAddresses(kim)

  await kim.goto(first)
  await expect(kim.getByLabel('Your name')).toBeVisible()
  await expect(kim).toHaveURL(/\/invite$/)
  await kim.reload()
  await kim.getByLabel('Your name').fill('Kim')
  await kim.getByLabel('Password').fill(PASSWORD)
  await kim.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(kim)
  await signOut(kim)
  await expectLoginPage(kim)

  await removeFromShared(page, email)
  const second = await inviteThroughApi(page, shared, email, 'viewer')
  await kim.goto(second)
  await kim.getByRole('button', { name: 'Sign in to accept' }).click()
  await expectLoginPage(kim)
  await kim.reload()
  await kim.getByLabel('Email').fill(email)
  await kim.getByLabel('Password').fill(PASSWORD)
  await kim.getByRole('button', { name: 'Sign in' }).click()
  await kim.getByRole('button', { name: /^Join / }).click()
  await expectHome(kim)

  // It really looked: the invite was read and taken in between.
  expect(seen.filter((at) => at.endsWith('/api/invites/open')).length).toBeGreaterThan(2)
  expect(seen.some((at) => at.endsWith('/api/invites/accept'))).toBe(true)
  const keys = [keyOf(first), keyOf(second)]
  expect(keys.map((key) => key.length)).toEqual([43, 43])
  expect(seen.filter((at) => keys.some((key) => at.includes(key)))).toEqual([])

  // A link from before still opens its invite, and leaves no key behind in the address bar.
  await kim.goto(second.replace('#', '/'))
  await expect(kim.getByRole('heading', { name: 'This invite has been used' })).toBeVisible()
  await expect(kim).toHaveURL(/\/invite$/)

  await removeFromShared(page, email)
  await context.close()
})
