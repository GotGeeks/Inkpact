import type { Locator, Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import {
  backToPage,
  createPageNamed,
  csrf,
  goToSearch,
  openRowMenu,
  openSidebar,
  pageIdOf,
  rowFor,
  searchField,
  sharedWorkspaceId,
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

  await backToPage(page)
  await expect(page).toHaveURL(new RegExp(pageId))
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

  await openRowMenu(rowFor(page, names.folder))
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

  await goToSearch(page)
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

test('on one level all titles start at the same place, and a line goes from the arrow to each', async ({
  page,
}, testInfo) => {
  const id = unique(testInfo, '')
  const { folderId } = await folderWithPage(page, `Columns${id}`, `Plain${id}`)
  const workspaceId = await sharedWorkspaceId(page.request)
  const headers = await csrf(page)
  const make = async (title: string, parentId: string, more: object = {}) => {
    const response = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers,
      data: { title: title + id, parentId, ...more },
    })
    expect(response.status()).toBe(201)
    return ((await response.json()) as { page: { id: string } }).page.id
  }
  const change = async (path: string, data: object) =>
    expect((await page.request.patch(`/api/pages/${path}`, { headers, data })).status()).toBe(200)

  await change(`${await make('Picture', folderId)}/icon`, { icon: '🧭' })
  await change(`${await make('Task', folderId)}/todo`, { isTodo: true })
  const both = await make('Both', folderId)
  await change(`${both}/todo`, { isTodo: true })
  await change(`${both}/icon`, { icon: '🧭' })
  const inner = await make('Inner', folderId, { kind: 'folder' })
  const deep = await make('Deep', inner)
  await change(`${await make('Chore', inner)}/todo`, { isTodo: true })
  const ready = await make('Ready', folderId)
  await change(`${ready}/todo`, { isTodo: true })
  await change(`${ready}/todo`, { completed: true })

  await page.goto(`/p/${deep}`)
  await openSidebar(page)
  await expect(rowFor(page, `Deep${id}`)).toBeVisible()
  const completed = page.locator(`[data-line-id="completed:${folderId}"]`)
  await expect(completed).toBeVisible()

  const start = (row: Locator) =>
    row.getByTestId('tree-title').evaluate((title) => title.getBoundingClientRect().left)
  const starts = (names: string[]) =>
    Promise.all(names.map((name) => start(rowFor(page, name + id))))
  const folder = rowFor(page, `Columns${id}`)
  const expectInLine = async () => {
    const [plain, ...others] = await starts(['Plain', 'Picture', 'Task', 'Both', 'Inner'])
    for (const other of [...others, await start(completed)]) expect(other).toBe(plain)
    const [nested, chore] = await starts(['Deep', 'Chore'])
    expect(chore).toBe(nested)
    expect(nested).toBe(plain! + 16)

    // The line begins at the point of the arrow.
    const chevron = folder.getByRole('button', { name: /^Collapse/ }).locator('svg')
    await chevron.evaluate((svg) => Promise.all(svg.getAnimations().map((turn) => turn.finished)))
    const arrow = (await chevron.boundingBox())!
    const line = (await folder.getByTestId('guide-begin').boundingBox())!
    expect(Math.abs(line.x + line.width / 2 - (arrow.x + arrow.width / 2))).toBeLessThan(1)
    expect(Math.abs(line.y - (arrow.y + arrow.height * 0.625))).toBeLessThan(1)
  }
  await expectInLine()
  // So it does with the handles in front of it.
  await page.getByTestId('reorder-toggle').click()
  await expect(folder.getByTestId('drag-handle')).toBeVisible()
  await expectInLine()

  // And it has a branch to every row.
  for (const name of ['Plain', 'Picture', 'Task', 'Both', 'Inner', 'Deep', 'Chore'])
    await expect(rowFor(page, name + id).getByTestId('guide-branch')).toHaveCount(1)
})

test('the arrow of a folder turns when it opens and closes, and not for who wants less motion', async ({
  page,
}, testInfo) => {
  const name = unique(testInfo, 'Turning')
  await folderWithPage(page, name, unique(testInfo, 'Within'))
  await page.goto('/')
  await openSidebar(page)
  const folder = rowFor(page, name)
  const arrow = folder.locator('svg').first()
  await expect(folder).toHaveAttribute('aria-expanded', 'false')
  await arrow.evaluate((svg) =>
    svg.addEventListener('transitionend', () => {
      svg.dataset.turns = String(Number(svg.dataset.turns ?? 0) + 1)
    }),
  )

  await folder.getByRole('button').first().click()
  await expect(folder).toHaveAttribute('aria-expanded', 'true')
  await expect(arrow).toHaveAttribute('data-turns', '1')
  await folder.getByRole('button').first().click()
  await expect(folder).toHaveAttribute('aria-expanded', 'false')
  await expect(arrow).toHaveAttribute('data-turns', '2')

  await page.emulateMedia({ reducedMotion: 'reduce' })
  await folder.getByRole('button').first().click()
  await expect(folder).toHaveAttribute('aria-expanded', 'true')
  expect(await arrow.evaluate((svg) => svg.getAnimations().length)).toBe(0)
})
