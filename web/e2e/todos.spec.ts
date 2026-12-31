import type { Page, TestInfo } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { csrf, openOwnWorkspace, openSidebar, rowFor, sharedWorkspaceId } from './helpers'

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
  await page.getByRole('button', { name: 'Add due date' }).click()
  await page.getByLabel('Due', { exact: true }).fill('2020-01-06T09:30')
  await page.getByLabel('Due', { exact: true }).blur()
  await expect.poll(async () => (await todoOf(page, id)).dueAt).toBeDefined()
  await expect(page.getByTestId('page-todo')).toContainText('Overdue:')

  // In the notebook's list it has a box, and says it is overdue.
  await page.goto(`/p/${notebook}`)
  const list = page.getByTestId('child-pages')
  const box = list.getByRole('checkbox', { name: `Done: ${title}` })
  await expect(box).not.toBeChecked()
  await expect(list.getByTestId('todo-due')).toContainText('Overdue:')
  // Ticked, it goes to the done ones, which are folded away until they are asked for.
  const completed = list.getByRole('button', { name: 'Completed' })
  await expect(completed).toHaveCount(0)
  // With the keyboard: the focus goes along to the done ones, as no box is left here.
  await box.press('Space')
  await expect(box).toHaveCount(0)
  await expect(completed).toBeFocused()
  await completed.click()
  await expect(box).toBeChecked()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeDefined()
  await expect(list.getByTestId('todo-due')).toHaveCount(1)
  await expect(list.getByTestId('todo-due')).not.toContainText('Overdue:')

  // The server has it: ticked after a reload, with the done ones still open on this device, and crossed out on its page.
  await page.reload()
  await expect(completed).toHaveAttribute('aria-expanded', 'true')
  await expect(box).toBeChecked()

  // Unticked it is back in the list, and there is nothing done any more.
  await box.click()
  await expect(completed).toHaveCount(0)
  await expect(box).not.toBeChecked()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeUndefined()
  await box.click()
  await expect(box).toBeChecked()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeDefined()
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

test('a done to-do in a long list is found by searching the list, and unticked to be bought again', async ({
  page,
}, testInfo) => {
  await page.goto('/')
  const notebook = await makePage(page, `Groceries-${suffix(testInfo)}`)
  for (const name of ['Milk', 'Bread', 'Rice', 'Tea', 'Salt', 'Oats', 'Figs', 'Eggs', 'Jam'])
    await makePage(page, name, notebook)
  const id = await makePage(page, 'Crème fraîche', notebook)
  const made = await page.request.patch(`/api/pages/${id}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true, completed: true },
  })
  expect(made.ok()).toBe(true)

  await page.goto(`/p/${notebook}`)
  const list = page.getByTestId('child-pages')
  await expect(list.getByRole('listitem')).toHaveCount(9)
  await list.getByRole('button', { name: 'Search in this list' }).click()
  const field = list.getByRole('textbox', { name: 'Search in this list' })
  await expect(field).toBeFocused()
  await page.keyboard.type('creme')
  await expect(list.getByRole('listitem')).toHaveCount(1)

  const box = list.getByRole('checkbox', { name: 'Done: Crème fraîche' })
  await expect(box).toBeChecked()
  await box.click()
  await expect(list.getByTestId('child-pages-open')).toContainText('Crème fraîche')
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeUndefined()

  await list.getByRole('button', { name: 'Stop searching' }).click()
  await expect(list.getByRole('listitem')).toHaveCount(10)
  await expect(list.getByRole('button', { name: 'Search in this list' })).toBeFocused()
})

test('a to-do’s box is drawn small in a list, and a finger beside it still ticks it', async ({
  page,
  isMobile,
}, testInfo) => {
  test.skip(!isMobile, 'The larger target is for phones')
  await page.goto('/')
  const notebook = await makePage(page, `Shopping-${suffix(testInfo)}`)
  const title = `Milk-${suffix(testInfo)}`
  const id = await makePage(page, title, notebook)
  const made = await page.request.patch(`/api/pages/${id}/todo`, {
    headers: await csrf(page),
    data: { isTodo: true },
  })
  expect(made.ok()).toBe(true)

  await page.goto(`/p/${notebook}`)
  const box = page.getByTestId('child-pages').getByRole('checkbox', { name: `Done: ${title}` })
  const drawn = (await box.boundingBox())!
  expect(drawn.width).toBeLessThanOrEqual(24)
  expect(drawn.height).toBeLessThanOrEqual(24)

  const label = box.locator('xpath=ancestor::label')
  const target = (await label.boundingBox())!
  expect(target.width).toBeGreaterThanOrEqual(44)
  expect(target.height).toBeGreaterThanOrEqual(44)
  // The corner of the target, well outside the drawn box and close to the heading, which must not take the tap. The tap
  // waits until the list stands still: the tags above it come in later.
  await label.tap({ position: { x: 4, y: 4 } })
  await expect(page.getByTestId('child-pages-completed-toggle')).toBeVisible()
  await expect.poll(async () => (await todoOf(page, id)).completedAt).toBeDefined()
})

test('the overview lists a notebook’s to-dos by when they are due, ticks one and makes a new one there', async ({
  page,
}, testInfo) => {
  const notebookTitle = `Chores-${suffix(testInfo)}`
  await page.goto('/')
  const notebook = await makePage(page, notebookTitle)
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

  // Narrowed to the notebook through the address, as the menu leaves it.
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

  // A new to-do goes into the notebook and opens with its title to type.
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
  const notebook = await makePage(page, `Bells-${suffix(testInfo)}`)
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
  await page.getByLabel('Due', { exact: true }).fill('2099-03-01T09:30')
  await page.getByLabel('Due', { exact: true }).blur()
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
    const { workspaceId, pageId: notebook } = await openOwnWorkspace(
      page,
      `Many-${suffix(testInfo)}`,
      'Errands',
    )
    const headers = await csrf(page)
    let last = ''
    for (let number = 1; number <= 30; number++) {
      const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
        headers,
        data: { title: `Errand ${number}`, parentId: notebook, isTodo: true },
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
    await page.goto(`/p/${notebook}`)
    await expect(bells).toHaveCount(30)
    expect.soft(await windowScrolls(), 'the notebook').toBe(0)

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
  const list = await makePage(page, `Shop-${id}`)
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
  test.skip(isMobile, 'The menu of a phone is closed while a page is open')
  const id = suffix(testInfo)
  await page.goto('/')
  const list = await makePage(page, `Found-${id}`)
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
    await page.getByTestId('search-row').click()
    await page.getByRole('combobox', { name: 'Search pages' }).fill(`Lamp-${id}`)
    return page.locator(`[role="option"][data-page-id="${todo}"]`)
  }
  await (await find()).click()
  await expect(page).toHaveURL(new RegExp(`/p/${todo}$`))
  await expect(page.getByTestId('page-title')).toHaveValue(`Lamp-${id}`)
  await expect(row).toBeFocused()
  await expect(row).toBeInViewport()

  // Again with the keyboard, while the page is open already and its list was closed.
  await rowFor(page, `Found-${id}`)
    .getByRole('button', { name: `Collapse Found-${id}` })
    .click()
  await expect(row).toHaveCount(0)
  await expect(await find()).toBeVisible()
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
  const list = await makePage(page, `Keys-${id}`)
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
