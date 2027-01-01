import type { Page } from '@playwright/test'
import { AUTH_STATE_FILE, SOLO_STATE_FILE } from './credentials'
import { expect, test, watchPage } from './fixtures'
import {
  closeDrawer,
  csrf,
  openOwnWorkspace,
  openSidebar,
  rowFor,
  secondPerson,
  sharedWorkspaceId,
} from './helpers'
import { importJex } from './importHelpers'
import { generateJex } from './jex'

const suffix = (project: string) => `${project}-${Date.now().toString(36)}`
const trashList = (page: Page) => page.getByTestId('trash-list')
const dialog = (page: Page) => page.getByTestId('delete-for-good-dialog')
const editor = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')
/** A notice in the toast area. The screen-reader copy of it is left out. */
const notice = (page: Page, text: string) =>
  page.getByRole('region', { name: /Notifications/ }).getByText(text, { exact: true })

async function addPage(
  page: Page,
  workspaceId: string,
  title: string,
  parentId: string | null,
  kind: 'page' | 'folder' = 'page',
) {
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId, kind },
  })
  expect(made.status()).toBe(201)
  return ((await made.json()) as { page: { id: string } }).page.id
}

async function trash(page: Page, pageId: string) {
  const answer = await page.request.post(`/api/pages/${pageId}/trash`, {
    headers: await csrf(page),
    data: {},
  })
  expect(answer.status()).toBe(200)
}

async function deleteNow(page: Page, title: string, confirm: string) {
  await page.goto('/trash')
  await page.getByRole('button', { name: `Delete now: ${title}` }).click()
  await dialog(page).getByRole('button', { name: confirm }).click()
  await expect(dialog(page)).toHaveCount(0)
}

// Emptying the trash takes everything in it, so this is not in the workspace that the specs share (run 2.9b).
test.describe('in a workspace of their own', () => {
  test.use({ storageState: SOLO_STATE_FILE })

  test('the owner deletes a page for good, and then empties the trash', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo.project.name)
    const { workspaceId, pageId } = await openOwnWorkspace(page, `Trash ${id}`, `Kept ${id}`)
    const notebook = await addPage(page, workspaceId, `Notebook ${id}`, null, 'folder')
    await addPage(page, workspaceId, `Below ${id}`, notebook)
    const first = await addPage(page, workspaceId, `First ${id}`, null)
    const second = await addPage(page, workspaceId, `Second ${id}`, null)
    for (const each of [notebook, first, second]) await trash(page, each)

    await page.goto('/trash')
    const line = trashList(page)
      .getByRole('listitem')
      .filter({ hasText: `Notebook ${id}` })
    await expect(line).toContainText('1 page in it')
    await expect(line).toContainText('Deleted for good in 30 days')

    // First the question, and a second thought.
    const button = page.getByRole('button', { name: `Delete now: Notebook ${id}` })
    await button.click()
    await expect(dialog(page)).toContainText('2 pages go for everyone')
    await page.keyboard.press('Escape')
    await expect(dialog(page)).toHaveCount(0)
    await expect(button).toBeFocused()

    await button.click()
    await dialog(page).getByRole('button', { name: 'Delete 2 pages' }).click()
    await expect(notice(page, '2 pages were deleted for good.')).toBeVisible()
    await expect(line).toHaveCount(0)
    // The focus is on the page that took its place: it was the last in the list, so the one before it.
    await expect(page.getByRole('button', { name: `Delete now: First ${id}` })).toBeFocused()

    await page.getByRole('button', { name: 'Empty the trash' }).click()
    await expect(dialog(page)).toContainText('2 pages go for everyone')
    await dialog(page).getByRole('button', { name: 'Delete 2 pages' }).click()
    await expect(page.getByText('The trash is empty.')).toBeVisible()
    await expect(page.getByRole('heading', { level: 1, name: 'Trash' })).toBeFocused()

    for (const gone of [notebook, first, second])
      expect((await page.request.get(`/api/pages/${gone}`)).status()).toBe(404)
    expect((await page.request.get(`/api/pages/${pageId}`)).status()).toBe(200)
  })

  test('an import leaves alone what was deleted here for good, unless it is asked to bring it back', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo.project.name)
    const { workspaceId } = await openOwnWorkspace(page, `Import ${id}`, `Start ${id}`)
    const again = async (bringBack: boolean) => {
      await page.goto('/import/joplin')
      const box = page.getByRole('checkbox', {
        name: 'Also bring back notes that were deleted here',
      })
      await expect(box).not.toBeChecked()
      if (bringBack) await box.check()
      await importJex(page, jex)
    }
    const jex = generateJex(id)
    await again(false)
    const tree = (await (
      await page.request.get(`/api/workspaces/${workspaceId}/pages`)
    ).json()) as {
      pages: { id: string; title: string }[]
    }
    await trash(page, tree.pages.find((each) => each.title === jex.titles.notebook)!.id)
    await page.goto('/trash')
    await page.getByRole('button', { name: 'Empty the trash' }).click()
    await dialog(page)
      .getByRole('button', { name: /^Delete \d+ pages$/ })
      .click()
    await expect(page.getByText('The trash is empty.')).toBeVisible()

    await again(false)
    await expect(page.getByTestId('import-left')).toContainText('deleted here for good')
    await openSidebar(page)
    await expect(rowFor(page, `Start ${id}`)).toBeVisible()
    await expect(rowFor(page, jex.titles.notebook)).toHaveCount(0)
    await closeDrawer(page)

    await again(true)
    await openSidebar(page)
    await expect(rowFor(page, jex.titles.notebook)).toBeVisible()
  })
})

test.describe('in the workspace of two people', () => {
  test.use({ storageState: AUTH_STATE_FILE })

  test('someone who has the page open when it is deleted for good is told, and can copy what was not saved', async ({
    page,
    browser,
  }, testInfo) => {
    const id = suffix(testInfo.project.name)
    const title = `Open ${id}`
    // Someone new needs the administrator's invite, so this is in the shared workspace: only its own pages are deleted.
    const workspaceId = await sharedWorkspaceId(page.request)
    const pageId = await addPage(page, workspaceId, title, null)
    const quiet = await addPage(page, workspaceId, `Quiet ${id}`, null)
    const other = await secondPerson(browser, page, 'Robin', `robin-${id}@example.com`)
    const watched = await watchPage(other.page)
    const status = other.page.getByTestId('sync-status')
    const gone = other.page.getByTestId('page-deleted')

    // An editor sees when a page goes, and has no button for it.
    await trash(page, quiet)
    await other.page.goto(`/p/${quiet}`)
    await expect(status).toHaveAttribute('data-state', 'live')
    await other.page.goto('/trash')
    await expect(
      trashList(other.page)
        .getByRole('listitem')
        .filter({ hasText: `Quiet ${id}` }),
    ).toContainText('Deleted for good in 30 days')
    await expect(
      other.page.getByRole('button', { name: /Delete now|Empty the trash/ }),
    ).toHaveCount(0)

    // With everything saved: the page says that it is gone, at once.
    await other.page.goto(`/p/${quiet}`)
    await expect(status).toHaveAttribute('data-state', 'live')
    await deleteNow(page, `Quiet ${id}`, 'Delete 1 page')
    await expect(gone).toContainText(`“Quiet ${id}” was deleted for good`)
    await expect(editor(other.page)).toHaveCount(0)
    await expect(other.page).toHaveTitle('This page was deleted – Inkpact')

    // With something typed while there was no connection.
    await other.page.goto(`/p/${pageId}`)
    await expect(status).toHaveAttribute('data-state', 'live')
    await expect(editor(other.page)).toHaveAttribute('contenteditable', 'true')
    await other.page.context().setOffline(true)
    await expect(status).toHaveAttribute('data-state', 'offline')
    await editor(other.page).click()
    await other.page.keyboard.type('typed on the train')
    await expect(status).toHaveAttribute('data-unsent', 'true')
    await expect(status).toHaveAttribute('data-local', 'saved')
    await trash(page, pageId)
    await deleteNow(page, title, 'Delete 1 page')
    await other.page.context().setOffline(false)

    await expect(gone).toContainText('They are still on this device', { timeout: 15_000 })
    await expect(editor(other.page)).toHaveText('typed on the train')
    await expect(editor(other.page)).toHaveAttribute('contenteditable', 'false')

    // It is there after a reload as well.
    await other.page.reload()
    await expect(gone).toContainText('They are still on this device')
    await expect(editor(other.page)).toHaveText('typed on the train')

    // What was copied goes into another page, by a paste as the person does it.
    await other.page.evaluate(() =>
      document.addEventListener('copy', (event) => {
        document.body.dataset.copied = event.clipboardData?.getData('text/html') ?? ''
      }),
    )
    await gone.getByRole('button', { name: 'Copy the whole page' }).click()
    await expect(other.page.getByTestId('deleted-copied')).toContainText('Copied.')
    await expect(other.page.locator('body')).toHaveAttribute(
      'data-copied',
      /<p.*>typed on the train<\/p>/,
    )
    // WebKit on Windows does not paste with the keyboard, whatever was copied.
    if (testInfo.project.name !== 'iphone') {
      const rescue = await addPage(page, workspaceId, `Rescue ${id}`, null)
      await other.page.goto(`/p/${rescue}`)
      await expect(editor(other.page)).toHaveAttribute('contenteditable', 'true')
      await editor(other.page).click()
      await other.page.keyboard.press('ControlOrMeta+V')
      await expect(editor(other.page)).toContainText('typed on the train')
    }

    // And then it can go from this device.
    await other.page.goto(`/p/${pageId}`)
    await gone.getByRole('button', { name: 'Remove it from this device' }).click()
    await gone.getByRole('button', { name: 'Remove', exact: true }).click()
    await expect(editor(other.page)).toHaveCount(0)
    await expect(gone).toContainText('This page was deleted')
    await expect(gone).not.toHaveAttribute('aria-busy')
    await other.page.reload()
    await expect(other.page.getByText('This page could not be found')).toBeVisible()

    expect(watched.violations).toEqual([])
    expect(watched.errors).toEqual([])
    await other.leave()
  })
})
