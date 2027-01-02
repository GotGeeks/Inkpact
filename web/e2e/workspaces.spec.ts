import type { Page, TestInfo } from '@playwright/test'
import { ADMIN } from './credentials'
import { expect, test } from './fixtures'
import {
  expectWorkspace,
  openSettings,
  openSidebar,
  openWorkspaces,
  rowFor,
  sharedWorkspaceId,
} from './helpers'

/**
 * Several workspaces for one person (run 2.1, PR 1): made from the switcher (at the top of the sidebar, and on a phone
 * in the account menu), switched between, renamed in the settings, and opened by a link to one of their pages. Every workspace here is made by its test, with a
 * unique name, in the account the specs share; the one setup made is only switched to and back, never renamed.
 */

const unique = (testInfo: TestInfo, name: string) =>
  `${name} ${testInfo.project.name} ${Date.now().toString(36)}`

async function csrf(page: Page) {
  const state = (await (await page.request.get('/api/auth/state')).json()) as {
    csrfToken: string
  }
  return { 'X-CSRF-Token': state.csrfToken }
}

/** Makes a page in a workspace through the API, as tree.spec does, and returns its id. */
async function pageIn(page: Page, workspaceId: string, title: string): Promise<string> {
  const response = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId: null },
  })
  expect(response.status()).toBe(201)
  return ((await response.json()) as { page: { id: string } }).page.id
}

async function makeWorkspace(page: Page, name: string) {
  await openWorkspaces(page)
  await page.getByTestId('workspace-new').click()
  const dialog = page.getByRole('dialog', { name: 'New workspace' })
  await dialog.getByLabel('Name').fill(name)
  await dialog.getByRole('button', { name: 'Create workspace' }).click()
  await expect(dialog).toBeHidden()
}

test('a new workspace opens empty, and each workspace keeps its own pages', async ({
  page,
}, testInfo) => {
  const sharedTitle = unique(testInfo, 'In the shared workspace')
  await pageIn(page, await sharedWorkspaceId(page.request), sharedTitle)
  const club = unique(testInfo, 'Club')
  const clubTitle = unique(testInfo, 'In the club')
  await page.goto('/')
  await expectWorkspace(page, ADMIN.workspaceName)
  await expect(rowFor(page, sharedTitle)).toBeVisible()

  await makeWorkspace(page, club)

  await expectWorkspace(page, club)
  if (await page.getByTestId('workspace-switcher').isVisible())
    await expect(page.getByTestId('workspace-switcher')).toHaveAccessibleName(
      `Workspace ${club} Owner`,
    )
  await expect(page.locator('[role="treeitem"]')).toHaveCount(0)
  const workspaces = (await (await page.request.get('/api/workspaces')).json()) as {
    id: string
    name: string
  }[]
  const clubId = workspaces.find((item) => item.name === club)!.id
  await pageIn(page, clubId, clubTitle)
  // The tree of the open workspace is read again when the tab comes back; a reload is quicker here.
  await page.reload()
  // The choice is remembered on this device.
  await expectWorkspace(page, club)
  await expect(rowFor(page, clubTitle)).toBeVisible()
  await expect(rowFor(page, sharedTitle)).toHaveCount(0)

  await openWorkspaces(page)
  await page.getByTestId('workspace-choice').filter({ hasText: ADMIN.workspaceName }).click()

  await expectWorkspace(page, ADMIN.workspaceName)
  await expect(rowFor(page, sharedTitle)).toBeVisible()
  await expect(rowFor(page, clubTitle)).toHaveCount(0)
})

test('the workspace is beside the logo in the sidebar, also with a long name', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  const sidebar = page.getByTestId('sidebar-content')
  const switcher = page.getByTestId('workspace-switcher')
  await openSidebar(page)
  test.skip(!(await sidebar.isVisible()), 'a phone has it in the account menu')

  const besideTheLogo = async () => {
    const logo = (await sidebar.getByRole('img', { name: 'Inkpact' }).boundingBox())!
    const button = (await switcher.boundingBox())!
    const field = (await sidebar.getByTestId('search-input').boundingBox())!
    const bar = (await sidebar.boundingBox())!
    const middle = logo.y + logo.height / 2
    expect(button.x).toBeGreaterThanOrEqual(logo.x + logo.width)
    expect(button.y).toBeLessThan(middle)
    expect(button.y + button.height).toBeGreaterThan(middle)
    expect(button.y + button.height).toBeLessThanOrEqual(field.y)
    // At the end of the line, whatever the length of the name.
    const room = bar.x + bar.width - (button.x + button.width)
    expect(room).toBeGreaterThanOrEqual(0)
    expect(room).toBeLessThan(12)
  }
  await expectWorkspace(page, ADMIN.workspaceName)
  await besideTheLogo()

  const long = unique(testInfo, 'The household at the end of the long and winding road')
  await makeWorkspace(page, long)

  await expectWorkspace(page, long)
  await besideTheLogo()
})

test('the owner renames a workspace in the settings', async ({ page }, testInfo) => {
  const before = unique(testInfo, 'Before')
  const after = unique(testInfo, 'After')
  await page.goto('/')
  await makeWorkspace(page, before)
  await expectWorkspace(page, before)

  await openSettings(page, 'Workspace')
  // Only its own form: the members and invites below it say they are loading in a status of their own.
  const form = page
    .getByTestId('workspace-settings')
    .locator('form')
    .filter({ has: page.getByLabel('Name') })
  await expect(form.getByLabel('Name')).toHaveValue(before)
  await form.getByLabel('Name').fill(after)
  await form.getByRole('button', { name: 'Save' }).click()

  await expect(form.getByRole('status')).toHaveText('Saved.')
  await expectWorkspace(page, after)
})

test('a link to a page of another workspace opens that workspace', async ({ page }, testInfo) => {
  const name = unique(testInfo, 'Linked')
  const title = unique(testInfo, 'A page in it')
  const created = await page.request.post('/api/workspaces', {
    headers: await csrf(page),
    data: { name },
  })
  expect(created.status()).toBe(201)
  const pageId = await pageIn(page, ((await created.json()) as { id: string }).id, title)
  await page.goto('/')
  await expectWorkspace(page, ADMIN.workspaceName)

  await page.goto(`/p/${pageId}`)

  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(title)
  await expectWorkspace(page, name)
  await expect(rowFor(page, title)).toBeVisible()
})
