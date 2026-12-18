import type { Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import { csrf, sharedWorkspaceId } from './helpers'

// Every project runs these at the same moment in the same workspace, so each test works with pages of its own, found by a
// title no other test uses.
const suffix = (testInfo: TestInfo) => `${testInfo.project.name}-${Date.now().toString(36)}`

/** A page made through the API, under a parent if one is given. */
async function makePage(page: Page, title: string, parentId: string | null = null) {
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId },
  })
  expect(made.status()).toBe(201)
  return ((await made.json()) as { page: { id: string } }).page.id
}

/** A page's to-do fields as the server has them. */
async function todoOf(page: Page, id: string) {
  const detail = (await (await page.request.get(`/api/pages/${id}`)).json()) as {
    page: { isTodo?: boolean; completedAt?: string; dueAt?: string }
  }
  return detail.page
}

test('a page is made a to-do with a due date, ticked in its notebook’s list, and is still ticked after a reload', async ({
  page,
}, testInfo) => {
  const notebookTitle = `Errands-${suffix(testInfo)}`
  const title = `Post-${suffix(testInfo)}`
  await page.goto('/')
  const notebook = await makePage(page, notebookTitle)
  const id = await makePage(page, title, notebook)

  // On its page: the button beside the star makes it a to-do, and its line under the title appears.
  await page.goto(`/p/${id}`)
  const toggle = page.getByRole('button', { name: 'To-do', exact: true })
  await expect(toggle).toHaveAttribute('aria-pressed', 'false')
  await toggle.click()
  await expect(toggle).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByTestId('page-todo')).toBeVisible()
  await expect.poll(async () => (await todoOf(page, id)).isTodo).toBe(true)

  // A due date in the past: it is overdue.
  await page.getByLabel('Due', { exact: true }).fill('2020-01-06T09:30')
  await page.getByLabel('Due', { exact: true }).blur()
  await expect.poll(async () => (await todoOf(page, id)).dueAt).toBeDefined()
  await expect(page.getByTestId('page-todo')).toContainText('This to-do is overdue.')

  // In the notebook's list it has a box, and says it is overdue.
  await page.goto(`/p/${notebook}`)
  const list = page.getByTestId('child-pages')
  const box = list.getByRole('checkbox', { name: `Done: ${title}` })
  await expect(box).not.toBeChecked()
  await expect(list.getByTestId('todo-due')).toContainText('Overdue:')
  await box.check()
  await expect(box).toBeChecked()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeDefined()
  await expect(list.getByTestId('todo-due')).toHaveCount(1)
  await expect(list.getByTestId('todo-due')).not.toContainText('Overdue:')

  // The server has it: ticked after a reload, and crossed out on its page.
  await page.reload()
  await expect(
    page.getByTestId('child-pages').getByRole('checkbox', { name: `Done: ${title}` }),
  ).toBeChecked()
  await page.goto(`/p/${id}`)
  await expect(page.getByTestId('page-todo-done')).toBeChecked()
  await expect(page.getByTestId('page-title')).toHaveClass(/line-through/)

  // A normal page again: no box, no line.
  await page.getByRole('button', { name: 'To-do', exact: true }).click()
  await expect(page.getByTestId('page-todo')).toHaveCount(0)
  await expect
    .poll(async () => await todoOf(page, id))
    .toEqual(expect.not.objectContaining({ isTodo: true }))
})
