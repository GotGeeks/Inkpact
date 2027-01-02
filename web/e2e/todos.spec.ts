import type { BrowserContextOptions, Page, TestInfo } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import {
  csrf,
  openOwnWorkspace,
  openSidebar,
  rowFor,
  sharedWorkspaceId,
  goToSearch,
  searchField,
} from './helpers'

// Every project runs these at the same moment in the same workspace, so each test works with pages of its own, found by a
// title no other test uses.
const suffix = (testInfo: TestInfo) => `${testInfo.project.name}-${Date.now().toString(36)}`

/** A page made through the API, in a folder if one is given. */
async function makePage(
  page: Page,
  title: string,
  parentId: string | null = null,
  kind: 'page' | 'folder' = 'page',
) {
  const workspaceId = await sharedWorkspaceId(page.request)
  const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(page),
    data: { title, parentId, kind },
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

test('a page is made a to-do with a due date, ticked in its folder, and is still ticked after a reload', async ({
  page,
}, testInfo) => {
  const title = `Post-${suffix(testInfo)}`
  await page.goto('/')
  const folder = await makePage(page, `Errands-${suffix(testInfo)}`, null, 'folder')
  const id = await makePage(page, title, folder)

  // On its page: the button beside the star makes it a to-do, and its line under the title appears.
  await page.goto(`/p/${id}`)
  const toggle = page.getByRole('button', { name: 'To-do', exact: true })
  await expect(toggle).toHaveAttribute('aria-pressed', 'false')
  await toggle.click()
  await expect(toggle).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByTestId('page-todo')).toBeVisible()
  await expect.poll(async () => (await todoOf(page, id)).isTodo).toBe(true)

  // A due date in the past: it is overdue. The dialog starts on tomorrow, so the month before that has a 10th that is over.
  await page.getByRole('button', { name: 'Add due date' }).click()
  const due = page.getByTestId('due-dialog')
  await due.getByRole('button', { name: 'Previous month' }).click()
  await due.locator('[data-value$="-10"]:not([data-outside-view])').click()
  await due.getByLabel('Time', { exact: true }).fill('09:30')
  await due.getByRole('button', { name: 'Save' }).click()
  await expect(due).toBeHidden()
  await expect.poll(async () => (await todoOf(page, id)).dueAt).toBeDefined()
  await expect(page.getByTestId('page-todo')).toContainText('Overdue:')

  // In its folder it has a box, and its day.
  await openSidebar(page)
  const row = rowFor(page, title)
  const box = row.getByRole('checkbox')
  await expect(box).not.toBeChecked()
  await expect(row.getByTestId('tree-due')).toHaveCount(1)
  // Ticked, it goes to the done ones, which are folded away until they are asked for.
  const completed = page.locator(`[data-line-id="completed:${folder}"]`)
  await expect(completed).toHaveCount(0)
  await box.click()
  await expect(row).toHaveCount(0)
  await completed.click()
  await expect(box).toBeChecked()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeDefined()

  // The server has it: ticked after a reload, with the done ones still open on this device, and crossed out on its page.
  await page.reload()
  await openSidebar(page)
  await expect(completed).toHaveAttribute('aria-expanded', 'true')
  await expect(box).toBeChecked()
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

test('the overview lists a folder’s to-dos by when they are due, ticks one and makes a new one there', async ({
  page,
}, testInfo) => {
  const notebookTitle = `Chores-${suffix(testInfo)}`
  await page.goto('/')
  const notebook = await makePage(page, notebookTitle, null, 'folder')
  const late = await makePage(page, `Late-${suffix(testInfo)}`, notebook)
  const someday = await makePage(page, `Someday-${suffix(testInfo)}`, notebook)
  for (const [id, fields] of [
    [late, { isTodo: true, dueAt: '2020-01-06T09:30:00Z' }],
    [someday, { isTodo: true }],
  ] as const) {
    const changed = await page.request.patch(`/api/pages/${id}/todo`, {
      headers: await csrf(page),
      data: fields,
    })
    expect(changed.status()).toBe(200)
  }

  // Narrowed to the folder through the address, as the menu leaves it.
  await page.goto(`/todos?notebook=${notebook}`)
  await expect(page.getByRole('heading', { name: 'To-dos', level: 1 })).toBeVisible()
  await expect(page.getByTestId('todos-notebook')).toContainText(notebookTitle)
  // The icon of a button is beside its text: halfway its height, not on a line of its own.
  for (const button of ['todos-notebook', 'todos-new']) {
    const offCentre = await page.getByTestId(button).evaluate((element) => {
      const middle = (box: DOMRect) => box.top + box.height / 2
      const icon = element.querySelector('svg')!
      return Math.abs(
        middle(icon.getBoundingClientRect()) - middle(element.getBoundingClientRect()),
      )
    })
    expect(offCentre, button).toBeLessThan(2)
  }
  const overdue = page.getByTestId('todos-overdue')
  await expect(overdue.getByRole('link')).toHaveText([new RegExp(`^Late-`)])
  await expect(page.getByTestId('todos-noDate').getByRole('link')).toHaveText([/^Someday-/])

  // Ticked here, it is done: Overdue empties, and it is among the done ones.
  // A click, not check(): the row leaves the section at once, so its box is never seen ticked.
  await overdue.getByRole('checkbox').click()
  await expect(page.getByTestId('todos-overdue')).toHaveCount(0)
  await expect.poll(async () => (await todoOf(page, late)).completedAt).toBeDefined()
  await page.getByTestId('todos-completed-toggle').click()
  await expect(page.getByTestId('todos-completed').getByRole('link')).toHaveText([/^Late-/])

  // A new to-do goes into the folder and opens with its title to type.
  await page.getByTestId('todos-new').click()
  const title = page.getByTestId('page-title')
  await expect(title).toBeFocused()
  const newTitle = `Fresh-${suffix(testInfo)}`
  await title.fill(newTitle)
  await title.press('Enter')
  await expect(page.getByTestId('page-todo')).toBeVisible()
  // The title is saved a moment after the typing stops: the server has it before the overview is read again.
  const fresh = page.url().split('/p/')[1]!
  await expect
    .poll(
      async () =>
        (
          (await (await page.request.get(`/api/pages/${fresh}`)).json()) as {
            page: { title: string }
          }
        ).page.title,
    )
    .toBe(newTitle)
  await page.goto(`/todos?notebook=${notebook}`)
  await expect(page.getByTestId('todos-noDate').getByRole('link')).toHaveText([
    /^Someday-/,
    new RegExp(`^${newTitle}`),
  ])
})

test('a tick, an untick and a new title show on another device by themselves, which never opened a page', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const id = suffix(testInfo)
  await page.goto('/')
  const folder = await makePage(page, `Groceries-${id}`, null, 'folder')
  const todo = await makePage(page, `Milk-${id}`, folder)
  const made = await page.request.patch(`/api/pages/${todo}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true },
  })
  expect(made.ok()).toBe(true)
  const context = await browser.newContext({
    ...(testInfo.project.use as BrowserContextOptions),
    baseURL,
  })
  const other = await context.newPage()
  // Neither is touched, reloaded or left and shown again after this.
  for (const device of [page, other]) await device.goto(`/todos?notebook=${folder}`)
  const open = (device: Page) => device.getByTestId('todos-noDate')
  const done = (device: Page) => device.getByTestId('todos-completed')
  await expect(open(other).getByRole('link')).toHaveText([/^Milk-/])

  await open(page).getByRole('checkbox').click()
  await expect(open(other)).toHaveCount(0)
  await expect(done(other)).toBeVisible()

  await page.getByTestId('todos-completed-toggle').click()
  await done(page).getByRole('checkbox').click()
  await expect(open(other).getByRole('link')).toHaveText([/^Milk-/])
  await expect(done(other)).toHaveCount(0)

  const renamed = await page.request.patch(`/api/pages/${todo}`, {
    headers: await csrf(page),
    data: { title: `Oat milk-${id}` },
  })
  expect(renamed.ok()).toBe(true)
  for (const device of [page, other])
    await expect(open(device).getByRole('link')).toHaveText([/^Oat milk-/])
  await context.close()
})

/** Whether the person has a reminder of a page, as their tree says (run 2.6): the one place the server tells it. */
async function reminderOf(page: Page, id: string) {
  const workspaceId = await sharedWorkspaceId(page.request)
  const tree = (await (await page.request.get(`/api/workspaces/${workspaceId}/pages`)).json()) as {
    pages: { id: string; reminder?: boolean }[]
  }
  return tree.pages.find((node) => node.id === id)?.reminder === true
}

test('a due date turns the bell on; turned off it stays off after a reload, and the overview shows it', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  const notebook = await makePage(page, `Bells-${suffix(testInfo)}`, null, 'folder')
  const id = await makePage(page, `Dentist-${suffix(testInfo)}`, notebook)
  const made = await page.request.patch(`/api/pages/${id}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true },
  })
  expect(made.status()).toBe(200)

  // No due date, no bell.
  await page.goto(`/p/${id}`)
  await expect(page.getByTestId('page-todo')).toBeVisible()
  const bell = page.getByRole('button', { name: 'Remind me' })
  await expect(bell).toHaveCount(0)

  // A due date reminds the one who set it. This browser shows no reminders, so a line leads to Settings.
  await page.getByRole('button', { name: 'Add due date' }).click()
  // Tomorrow morning, as the dialog proposes.
  await page.getByTestId('due-dialog').getByRole('button', { name: 'Save' }).click()
  await expect(bell).toHaveAttribute('aria-pressed', 'true')
  await expect.poll(() => reminderOf(page, id)).toBe(true)
  const hint = page.getByTestId('page-todo-device-off')
  await expect(hint).toContainText('This device does not show reminders.')

  // The overview's row says so with a small bell.
  await page.goto(`/todos?notebook=${notebook}`)
  await expect(page.getByTestId('todos-upcoming').getByTestId('todo-reminder')).toHaveText(
    'Reminder on',
  )

  // Turned off, it is off on the server, and still off after a reload.
  await page.goto(`/p/${id}`)
  await bell.click()
  await expect(bell).toHaveAttribute('aria-pressed', 'false')
  await expect(hint).toHaveCount(0)
  await expect.poll(() => reminderOf(page, id)).toBe(false)
  await page.reload()
  await expect(bell).toHaveAttribute('aria-pressed', 'false')
  await page.goto(`/todos?notebook=${notebook}`)
  await expect(page.getByTestId('todos-upcoming').getByRole('link')).toHaveCount(1)
  await expect(page.getByTestId('todo-reminder')).toHaveCount(0)

  // On again, and the line leads to Settings.
  await page.goto(`/p/${id}`)
  await bell.click()
  await expect.poll(() => reminderOf(page, id)).toBe(true)
  await hint.getByRole('link', { name: 'Turn them on in Settings' }).click()
  await expect(page.getByTestId('reminder-settings')).toBeVisible()
})

test.describe('with a long list', () => {
  // A workspace of its own: thirty to-dos are in the way of the other tests.
  test.use({ storageState: SOLO_STATE_FILE })

  test('the page scrolls, and not the window with it', async ({ page }, testInfo) => {
    const { workspaceId } = await openOwnWorkspace(page, `Many-${suffix(testInfo)}`, 'Start')
    const headers = await csrf(page)
    const holder = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers,
      data: { title: 'Errands', parentId: null, kind: 'folder' },
    })
    expect(holder.status()).toBe(201)
    const folder = ((await holder.json()) as { page: { id: string } }).page.id
    let last = ''
    for (let number = 1; number <= 30; number++) {
      const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
        headers,
        data: { title: `Errand ${number}`, parentId: folder, isTodo: true },
      })
      expect(made.status()).toBe(201)
      last = ((await made.json()) as { page: { id: string } }).page.id
      // With a date there is a reminder, and a bell with a text for screen readers on its line.
      const dated = await page.request.patch(`/api/pages/${last}/todo`, {
        headers,
        data: { dueAt: '2099-03-01T09:30:00Z' },
      })
      expect(dated.status()).toBe(200)
    }
    /** How far the window itself can scroll: the page has its own part of it that does. */
    const windowScrolls = () =>
      page.evaluate(() => {
        const { scrollHeight, clientHeight } = document.documentElement
        return scrollHeight - clientHeight
      })
    const bells = page.locator('#main').getByTestId('todo-reminder')

    await page.goto('/todos')
    await expect(bells).toHaveCount(30)
    expect.soft(await windowScrolls(), 'the overview').toBe(0)
    // The folder, open in the list (on a phone the menu opens for it).
    await page.goto(`/p/${folder}`)
    await expect(page.getByRole('treeitem').filter({ hasText: /Errand \d/ })).toHaveCount(30)
    expect.soft(await windowScrolls(), 'the folder').toBe(0)

    // A page at 400% zoom: what stands above the text of a to-do is higher than the window.
    await page.setViewportSize({ width: 740, height: 256 })
    await page.goto(`/p/${last}`)
    await expect(page.getByTestId('page-todo')).toBeVisible()
    await expect(page.getByTestId('editor')).toBeAttached()
    expect.soft(await windowScrolls(), 'a to-do').toBe(0)
  })
})

test('a to-do is ticked in the sidebar without opening it, and its title opens it without ticking', async ({
  page,
  isMobile,
}, testInfo) => {
  const id = suffix(testInfo)
  await page.goto('/')
  const list = await makePage(page, `Shop-${id}`, null, 'folder')
  const todos: string[] = []
  for (const name of ['Milk', 'Rice', 'Salt']) {
    const todo = await makePage(page, `${name}-${id}`, list)
    const made = await page.request.patch(`/api/pages/${todo}/todo`, {
      headers: await csrf(page),
      data: { isTodo: true },
    })
    expect(made.ok()).toBe(true)
    todos.push(todo)
  }
  await page.reload()
  await openSidebar(page)
  await rowFor(page, `Shop-${id}`)
    .getByRole('button', { name: `Expand Shop-${id}` })
    .click()
  const address = page.url()

  const milk = rowFor(page, `Milk-${id}`)
  const box = milk.getByRole('checkbox')
  // Drawn small, with room around it for a finger.
  const drawn = (await box.boundingBox())!
  expect(Math.max(drawn.width, drawn.height)).toBeLessThanOrEqual(24)
  const target = (await box.locator('xpath=ancestor::label').boundingBox())!
  expect(target.width).toBeGreaterThanOrEqual(isMobile ? 44 : 24)
  // At the edge of its target, close to the title: that is still the box.
  const edge = { position: { x: target.width - 2, y: target.height / 2 } }
  if (isMobile) await box.locator('xpath=ancestor::label').tap(edge)
  else await box.locator('xpath=ancestor::label').click(edge)
  await expect.poll(async () => (await todoOf(page, todos[0]!)).completedAt).toBeDefined()
  await expect(milk).toHaveCount(0)
  expect(page.url()).toBe(address)

  // It is under Completed of its own list, and comes back from there.
  const inList = page.locator(`[data-line-id="completed:${list}"]`)
  await inList.click()
  await expect(milk.getByRole('checkbox')).toBeChecked()
  await milk.getByRole('checkbox').click()
  await expect(inList).toHaveCount(0)
  await expect.poll(async () => (await todoOf(page, todos[0]!)).completedAt).toBeUndefined()

  // The title opens it, and it is still to do.
  await rowFor(page, `Rice-${id}`).getByText(`Rice-${id}`).click()
  await expect(page).toHaveURL(new RegExp(`/p/${todos[1]}$`))
  expect((await todoOf(page, todos[1]!)).completedAt).toBeUndefined()
})

test('a done to-do that is found with the search has the focus in the sidebar', async ({
  page,
  isMobile,
}, testInfo) => {
  test.skip(isMobile, 'A phone shows the list or the page, and not both')
  const id = suffix(testInfo)
  await page.goto('/')
  const list = await makePage(page, `Found-${id}`, null, 'folder')
  const todo = await makePage(page, `Lamp-${id}`, list)
  const made = await page.request.patch(`/api/pages/${todo}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true, completed: true },
  })
  expect(made.ok()).toBe(true)
  await page.reload()
  const row = rowFor(page, `Lamp-${id}`)
  await expect(rowFor(page, `Found-${id}`)).toHaveCount(1)
  await expect(row).toHaveCount(0)

  const find = async () => {
    await goToSearch(page)
    await searchField(page).fill(`Lamp-${id}`)
    await expect(row).toHaveCount(1)
  }
  await find()
  await row.click()
  await expect(page).toHaveURL(new RegExp(`/p/${todo}$`))
  await expect(page.getByTestId('page-title')).toHaveValue(`Lamp-${id}`)
  await expect(row).toBeFocused()
  await expect(row).toBeInViewport()

  // In the whole list it is at its own place, in the branches that it opened.
  await goToSearch(page)
  await page.keyboard.press('Escape')
  await expect(page.getByRole('treeitem', { name: /^Completed/ }).first()).toBeVisible()
  await expect(row).toBeInViewport()

  // Again with the keyboard, while the page is open already and its list was closed.
  await rowFor(page, `Found-${id}`)
    .getByRole('button', { name: `Collapse Found-${id}` })
    .click()
  await expect(row).toHaveCount(0)
  await find()
  await page.keyboard.press('Enter')
  await expect(row).toBeFocused()

  // The keys of the list work from there.
  await page.keyboard.press('Space')
  await expect.poll(async () => (await todoOf(page, todo)).completedAt).toBeUndefined()
})

test('a list is ticked off in the sidebar with the keyboard alone', async ({
  page,
  isMobile,
}, testInfo) => {
  test.skip(isMobile, 'A keyboard is for a computer')
  const id = suffix(testInfo)
  await page.goto('/')
  const list = await makePage(page, `Keys-${id}`, null, 'folder')
  const todos: string[] = []
  for (const name of ['One', 'Two']) {
    const todo = await makePage(page, `${name}-${id}`, list)
    await page.request.patch(`/api/pages/${todo}/todo`, {
      headers: await csrf(page),
      data: { isTodo: true },
    })
    todos.push(todo)
  }
  await page.reload()
  await rowFor(page, `Keys-${id}`).focus()
  await page.keyboard.press('ArrowRight')
  await page.keyboard.press('ArrowRight')
  await expect(rowFor(page, `One-${id}`)).toBeFocused()
  await page.keyboard.press('Space')
  await expect(rowFor(page, `Two-${id}`)).toBeFocused()
  await page.keyboard.press('Space')
  const completed = page.locator(`[data-line-id="completed:${list}"]`)
  await expect(completed).toBeFocused()
  for (const todo of todos)
    await expect.poll(async () => (await todoOf(page, todo)).completedAt).toBeDefined()

  await page.keyboard.press('Enter')
  await page.keyboard.press('ArrowDown')
  await expect(rowFor(page, `One-${id}`)).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(new RegExp(`/p/${todos[0]}$`))
})
