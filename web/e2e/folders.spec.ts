import type { Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import {
  closeDrawer,
  createPageNamed,
  csrf,
  openSidebar,
  pageIdOf,
  rowFor,
  sharedWorkspaceId,
  goToSearch,
  searchField,
} from './helpers'

// Folders that are only folders (run 2.10c): they are pressed, selected and filled in the list, and have no page.

const unique = (testInfo: TestInfo, name: string) =>
  `${name}-${testInfo.project.name}-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`

const titleField = (page: Page) => page.getByTestId('page-title')

/** A folder with a page in it, through the API. */
async function folderWithPage(page: Page, folder: string, inside: string) {
  const workspaceId = await sharedWorkspaceId(page.request)
  const make = async (data: object) => {
    const response = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers: await csrf(page),
      data,
    })
    expect(response.status()).toBe(201)
    return ((await response.json()) as { page: { id: string } }).page.id
  }
  const folderId = await make({ title: folder, parentId: null, kind: 'folder' })
  return { folderId, pageId: await make({ title: inside, parentId: folderId }) }
}

test('a folder opens and closes where it is, and the page that is open stays', async ({
  page,
}, testInfo) => {
  const names = { folder: unique(testInfo, 'Folder'), inside: unique(testInfo, 'Inside') }
  const { pageId } = await folderWithPage(page, names.folder, names.inside)
  await page.goto(`/p/${pageId}`)
  await expect(titleField(page)).toHaveValue(names.inside)

  await openSidebar(page)
  const folder = rowFor(page, names.folder)
  await expect(rowFor(page, names.inside)).toBeVisible()
  await folder.click()
  await expect(rowFor(page, names.inside)).toBeHidden()
  await expect(folder).toHaveAttribute('aria-selected', 'true')
  await folder.click()
  await expect(rowFor(page, names.inside)).toBeVisible()

  await expect(page).toHaveURL(new RegExp(pageId))
  await closeDrawer(page)
  await expect(titleField(page)).toHaveValue(names.inside)
})

test('what is added goes into the selected folder, one after the other', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  const folder = await createPageNamed(page, unique(testInfo, 'List'), 'folder')
  await folder.click()
  const folderId = await pageIdOf(folder)

  const first = await pageIdOf(await createPageNamed(page, unique(testInfo, 'Milk'), 'todo'))
  const second = await pageIdOf(await createPageNamed(page, unique(testInfo, 'Bread'), 'todo'))

  const workspaceId = await sharedWorkspaceId(page.request)
  const { pages } = (await (
    await page.request.get(`/api/workspaces/${workspaceId}/pages`)
  ).json()) as { pages: { id: string; parentId: string | null; kind?: string }[] }
  expect(pages.find((each) => each.id === folderId)?.kind).toBe('folder')
  expect(pages.filter((each) => each.parentId === folderId).map((each) => each.id)).toEqual([
    first,
    second,
  ])
})

test('an address of a folder shows it in the list, from a favourite and when the app starts with it', async ({
  page,
}, testInfo) => {
  const names = { folder: unique(testInfo, 'Address'), inside: unique(testInfo, 'Within') }
  const { folderId } = await folderWithPage(page, names.folder, names.inside)

  await page.goto(`/p/${folderId}`)
  // On a phone the menu opens for it by itself.
  await expect(rowFor(page, names.inside)).toBeVisible()
  await expect(rowFor(page, names.folder)).toHaveAttribute('aria-selected', 'true')
  await expect(page).toHaveURL(/\/$/)

  await rowFor(page, names.folder)
    .getByRole('button', { name: /^Actions for / })
    .click()
  await page.getByRole('menuitem', { name: 'Add to favorites' }).click()
  const star = page
    .getByRole('navigation', { name: 'Favorites' })
    .getByRole('link', { name: names.folder })
  await expect(star).toBeVisible()
  await rowFor(page, names.folder).click()
  await expect(rowFor(page, names.inside)).toBeHidden()

  await star.click()
  await expect(rowFor(page, names.inside)).toBeVisible()
  await expect(rowFor(page, names.folder)).toBeFocused()
})

test('the filter finds a done to-do in a closed folder, and unticks it there', async ({
  page,
}, testInfo) => {
  const names = { folder: unique(testInfo, 'Groceries'), inside: unique(testInfo, 'Crème') }
  const { pageId } = await folderWithPage(page, names.folder, names.inside)
  const headers = await csrf(page)
  for (const data of [{ isTodo: true }, { completed: true }])
    expect(
      (await page.request.patch(`/api/pages/${pageId}/todo`, { headers, data })).status(),
    ).toBe(200)
  await page.goto('/')
  await openSidebar(page)
  await expect(rowFor(page, names.folder)).toBeVisible()

  await searchField(page).fill(names.inside.replace('è', 'e').toUpperCase())
  const row = rowFor(page, names.inside)
  await expect(row).toBeVisible()
  await expect(rowFor(page, names.folder)).toBeVisible()
  await row.getByRole('checkbox').click()
  await expect(row.getByRole('checkbox')).not.toBeChecked()
  // It stays where it was, and nothing was opened.
  await expect(row).toBeVisible()
  await expect(page).toHaveURL(/\/$/)
})

test('a folder chosen in the search is selected in the list, with the focus on it', async ({
  page,
  isMobile,
}, testInfo) => {
  test.skip(isMobile, 'On a phone the menu opens on the folder, as in the test of its address')
  const names = { folder: unique(testInfo, 'Sought'), inside: unique(testInfo, 'Within') }
  const { pageId } = await folderWithPage(page, names.folder, names.inside)
  await page.goto(`/p/${pageId}`)
  await expect(titleField(page)).toHaveValue(names.inside)

  await goToSearch(page)
  await searchField(page).fill(names.folder)
  await expect(rowFor(page, names.folder)).toBeVisible()
  await expect(rowFor(page, names.inside)).toBeHidden()
  await page.keyboard.press('Enter')

  const folder = rowFor(page, names.folder)
  await expect(folder).toBeFocused()
  // In the whole list again, with what is in it.
  await expect(searchField(page)).toHaveValue('')
  await expect(rowFor(page, names.inside)).toBeVisible()
  await expect(folder).toHaveAttribute('aria-selected', 'true')
  // It has no page: the one that is open stays.
  await expect(page).toHaveURL(new RegExp(pageId))
  await expect(titleField(page)).toHaveValue(names.inside)
})
