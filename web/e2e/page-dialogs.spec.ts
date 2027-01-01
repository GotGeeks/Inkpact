import type { Page } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { csrf, openOwnWorkspace } from './helpers'

test.use({ storageState: SOLO_STATE_FILE })

/** The page of a to-do with nothing set yet: the three buttons under its title are all there. */
async function openTodo(page: Page, project: string) {
  const name = `${project}-${Date.now().toString(36)}`
  const { pageId } = await openOwnWorkspace(page, `Details-${name}`, `Errand-${name}`)
  const made = await page.request.patch(`/api/pages/${pageId}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true },
  })
  expect(made.status()).toBe(200)
  await page.reload()
  await expect(page.getByTestId('page-todo-due-add')).toBeVisible()
  await expect(page.getByTestId('editor')).toBeVisible()
}

const details = [
  { what: 'a due date', button: 'page-todo-due-add', dialog: 'due-dialog', last: 'Save' },
  { what: 'a tag', button: 'add-tag-button', dialog: 'tags-dialog', last: 'Close' },
  { what: 'an icon', button: 'add-icon-button', dialog: 'icon-dialog', last: 'Save' },
]

test('adding a due date, a tag or an icon opens a dialog, and moves nothing on the page', async ({
  page,
}, testInfo) => {
  await openTodo(page, testInfo.project.name)
  const places = async () => {
    const ids = [...details.map(({ button }) => button), 'editor']
    return Promise.all(ids.map((id) => page.getByTestId(id).boundingBox()))
  }
  const before = await places()

  for (const { what, button, dialog, last } of details) {
    await page.getByTestId(button).click()
    const opened = page.getByTestId(dialog)
    await expect(opened, what).toBeVisible()
    await expect(opened.getByRole('button', { name: last, exact: true })).toBeInViewport({
      ratio: 1,
    })
    expect(await places(), what).toEqual(before)

    await page.keyboard.press('Escape')
    await expect(opened).toBeHidden()
    await expect(page.getByTestId(button), what).toBeFocused()
  }

  // What is set takes the place of its button, and the focus with it.
  await page.getByTestId('add-icon-button').click()
  await page.getByTestId('icon-dialog').getByRole('button', { name: '📚' }).click()
  await expect(page.getByTestId('page-icon-button')).toBeFocused()
})

test('the calendar is for the keyboard too, and the list of tags stays as high as it was', async ({
  page,
}, testInfo) => {
  await openTodo(page, testInfo.project.name)

  await page.getByTestId('page-todo-due-add').press('Enter')
  const due = page.getByTestId('due-dialog')
  const month = due.getByTestId('due-month')
  const first = await month.textContent()
  await expect(due.locator('[data-selected]:focus')).toHaveCount(1)
  // A month on, a week on, a day back; then the day is chosen and the dialog sent.
  await page.keyboard.press('PageDown')
  await expect(month).not.toHaveText(first!)
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('ArrowLeft')
  const day = await due.locator('[data-value]:focus').getAttribute('data-value')
  await page.keyboard.press('Enter')
  await expect(due.locator(`[data-value="${day}"][data-selected]`).first()).toBeVisible()
  await due.getByLabel('Time', { exact: true }).fill('16:45')
  await due.getByLabel('Time', { exact: true }).press('Enter')
  await expect(due).toBeHidden()
  const change = page.getByTestId('page-todo-due-change')
  await expect(change).toBeFocused()
  await expect(change).toContainText(`${Number(day!.slice(-2))}`)

  await page.getByTestId('add-tag-button').click()
  const tags = page.getByTestId('tags-dialog')
  const field = page.getByTestId('tags-field')
  await expect(tags).toContainText('There are no tags yet.')
  const height = (await tags.boundingBox())!.height
  for (const name of ['House', 'Garden']) {
    await field.fill(name)
    await field.press('Enter')
    await expect(page.getByRole('option', { name, selected: true })).toBeVisible()
    expect((await tags.boundingBox())!.height).toBe(height)
  }
  // Nothing typed: Enter is for being done, and takes no tag off.
  await field.press('Enter')
  await expect(tags).toBeHidden()
  await expect(page.getByTestId('tag-pill')).toHaveText(['Garden', 'House'])
})

test('on a low screen all of a dialog can be reached', async ({ page }, testInfo) => {
  await openTodo(page, testInfo.project.name)
  await page.setViewportSize({ width: 640, height: 320 })

  await page.getByTestId('page-todo-due-add').click()
  const due = page.getByTestId('due-dialog')
  await expect(due).toBeInViewport({ ratio: 1 })
  await due.getByRole('button', { name: 'Save' }).scrollIntoViewIfNeeded()
  await due.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByTestId('page-todo-due-change')).toBeVisible()
})
