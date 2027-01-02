import type { Locator, Page, TestInfo } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import {
  addButton,
  createPageNamed,
  csrf,
  linkTo,
  nameNew,
  openOwnWorkspace,
  openRowMenu,
  openSidebar,
  openUserMenu,
  pageIdOf,
  rowFor,
  sharedWorkspaceId,
  trashFromMenu,
} from './helpers'

// Every project runs these at the same moment in the same workspace, so each test works with pages of its own, found
// by a title no other test uses. What the others do around them is none of its business.
const suffix = (testInfo: TestInfo) => `${testInfo.project.name}-${Date.now().toString(36)}`

/** Picks an action from the menu of a row. */
async function chooseAction(page: Page, row: Locator, action: string) {
  await openRowMenu(row)
  await page.getByRole('menuitem', { name: action, exact: true }).click()
}

/** Where the lines for these titles are in the sidebar, top to bottom. */
async function positionsOf(page: Page, titles: string[]) {
  const lines = await page
    .locator('[role="treeitem"]')
    .evaluateAll((items) => items.map((item) => item.textContent ?? ''))
  return titles.map((title) => lines.findIndex((line) => line.includes(title)))
}

/** Opens the trash page from the sidebar (on a phone it may still be open). */
async function openTrash(page: Page) {
  await openSidebar(page)
  await linkTo(page, 'trash').click()
}

/** A notice in the toast area. The screen-reader copy of it is left out. */
function notice(page: Page, text: string) {
  return page.getByRole('region', { name: /Notifications/ }).getByText(text, { exact: true })
}

/** Opens the lock above the list: only then pages are dragged. */
async function unlockList(page: Page) {
  const lock = page.getByRole('button', { name: 'Reorder pages', exact: true })
  await expect(lock).toHaveAttribute('aria-pressed', 'false')
  await lock.click()
  await expect(lock).toHaveAttribute('aria-pressed', 'true')
}

async function levelOf(row: Locator) {
  return Number(await row.getAttribute('aria-level'))
}

test.describe('the page tree', () => {
  test('a new page is named, opened from the list, and shows its title', async ({
    page,
    isMobile,
  }, testInfo) => {
    const title = `Fresh-${suffix(testInfo)}`
    await page.goto('/')

    const row = await createPageNamed(page, title)
    await row.click()

    await expect(page).toHaveURL(/\/p\/[0-9a-f-]{36}$/)
    await expect(page.getByTestId('page-title')).toHaveValue(title)
    // A phone shows the list or the page, and no page is open in the list.
    await openSidebar(page)
    await expect(rowFor(page, title)).toHaveAttribute('aria-selected', String(!isMobile))
  })

  test('the sidebar is a labelled tree, and its lines say how deep they are', async ({
    page,
  }, testInfo) => {
    const parent = `Tree-${suffix(testInfo)}`
    await page.goto('/')
    const row = await createPageNamed(page, parent)

    await expect(page.getByRole('tree', { name: 'Pages' })).toBeVisible()
    await expect(row).toHaveAttribute('aria-level', '1')
    await expect(row).toHaveAttribute('aria-selected', /true|false/)
  })

  test('a page is added to a folder from its menu, shows below it, and the open branch is remembered', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    const parent = `Parent-${id}`
    const child = `Child-${id}`
    await page.goto('/')
    const parentRow = await createPageNamed(page, parent, 'folder')

    await chooseAction(page, parentRow, 'New page')
    const childRow = await nameNew(page, child)
    await expect(childRow).toHaveAttribute('aria-level', '2')
    await expect(rowFor(page, parent)).toHaveAttribute('aria-expanded', 'true')
    expect((await positionsOf(page, [parent, child]))[0]).toBeLessThan(
      (await positionsOf(page, [parent, child]))[1]!,
    )

    // Closing the branch hides the child; a reload shows the branch as it was left.
    await rowFor(page, parent)
      .getByRole('button', { name: /^Collapse / })
      .click()
    await expect(childRow).toBeHidden()
    await rowFor(page, parent)
      .getByRole('button', { name: /^Expand / })
      .click()
    await expect(childRow).toBeVisible()
    await page.reload()
    await openSidebar(page)
    await expect(rowFor(page, child)).toBeVisible()
  })

  test('a page is renamed from the menu', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Before-${id}`)

    await chooseAction(page, row, 'Rename')
    const field = page.getByRole('textbox', { name: 'Page title' })
    await expect(field).toHaveValue(`Before-${id}`)
    await field.fill(`After-${id}`)
    await field.press('Enter')

    await expect(rowFor(page, `After-${id}`)).toBeVisible()
    await expect(rowFor(page, `Before-${id}`)).toHaveCount(0)
  })

  test('Escape leaves the old title', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Keep-${id}`)

    await chooseAction(page, row, 'Rename')
    const field = page.getByRole('textbox', { name: 'Page title' })
    await field.fill('Something else')
    await field.press('Escape')

    await expect(rowFor(page, `Keep-${id}`)).toBeVisible()
    await expect(page.getByRole('textbox', { name: 'Page title' })).toHaveCount(0)
  })

  test('a page is moved into a folder with Move to…, which offers no pages', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const mover = await createPageNamed(page, `Mover-${id}`)
    await createPageNamed(page, `Target-${id}`, 'folder')
    await createPageNamed(page, `Plain-${id}`)

    await chooseAction(page, mover, 'Move to…')
    const dialog = page.getByRole('dialog', { name: `Move “Mover-${id}” to` })
    await expect(dialog).toBeVisible()
    await expect(dialog.getByRole('button', { name: `Plain-${id}`, exact: true })).toHaveCount(0)
    await dialog.getByRole('button', { name: `Target-${id}`, exact: true }).click()

    await expect(dialog).toBeHidden()
    const moved = rowFor(page, `Mover-${id}`)
    await expect(moved).toHaveAttribute('aria-level', '2')
    await expect(rowFor(page, `Target-${id}`)).toHaveAttribute('aria-expanded', 'true')

    // And back to the top level.
    await chooseAction(page, moved, 'Move to…')
    await page.getByRole('dialog').getByRole('button', { name: 'Top level' }).click()
    await expect(rowFor(page, `Mover-${id}`)).toHaveAttribute('aria-level', '1')
  })

  test('the Move to dialog does not offer the folder itself or the folders in it', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const parent = await createPageNamed(page, `Top-${id}`, 'folder')
    await chooseAction(page, parent, 'New folder')
    await page.getByRole('textbox', { name: 'Page title' }).fill(`Below-${id}`)
    await page.keyboard.press('Enter')
    await expect(rowFor(page, `Below-${id}`)).toBeVisible()

    await chooseAction(page, rowFor(page, `Top-${id}`), 'Move to…')

    const dialog = page.getByRole('dialog', { name: /^Move “Top-/ })
    await expect(dialog.getByRole('button', { name: 'Top level' })).toBeVisible()
    await expect(dialog.getByRole('button', { name: `Top-${id}`, exact: true })).toHaveCount(0)
    await expect(dialog.getByRole('button', { name: `Below-${id}`, exact: true })).toHaveCount(0)
    await dialog.getByRole('button', { name: 'Cancel' }).click()
    await expect(dialog).toBeHidden()
  })
})

test.describe('with the keyboard', () => {
  test.skip(({ isMobile }) => isMobile, 'A phone has no keyboard to try this with')

  test('arrow keys move through the tree, F2 renames, and Alt+arrows move a page', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    // The pages sit in a folder of their own, so that what other tests do at the top level cannot come between them.
    const keys = await createPageNamed(page, `Keys-${id}`, 'folder')
    for (const [title, what] of [
      ['First', 'New page'],
      ['Second', 'New folder'],
      ['Third', 'New page'],
    ] as const) {
      await chooseAction(page, rowFor(page, `Keys-${id}`), what)
      const field = page.getByRole('textbox', { name: 'Page title' })
      await field.fill(`${title}-${id}`)
      await field.press('Enter')
      await expect(rowFor(page, `${title}-${id}`)).toBeVisible()
    }
    await expect(keys).toHaveAttribute('aria-expanded', 'true')
    const first = rowFor(page, `First-${id}`)
    const second = rowFor(page, `Second-${id}`)
    const third = rowFor(page, `Third-${id}`)

    // Arrow keys: focus goes to the line below and back.
    await first.focus()
    await page.keyboard.press('ArrowDown')
    await expect(page.locator('[role="treeitem"]:focus')).toHaveCount(1)
    await page.keyboard.press('ArrowUp')
    await expect(first).toBeFocused()

    // Alt+Down moves a page below the next one at its level; Alt+Up moves it back.
    const firstIsAboveSecond = async () => {
      const [a, b] = await positionsOf(page, [`First-${id}`, `Second-${id}`])
      return a! < b!
    }
    await first.focus()
    await page.keyboard.press('Alt+ArrowDown')
    await expect.poll(firstIsAboveSecond).toBe(false)
    await expect(rowFor(page, `First-${id}`)).toBeFocused()
    await page.keyboard.press('Alt+ArrowUp')
    await expect.poll(firstIsAboveSecond).toBe(true)

    // Alt+Right puts a page in the folder above it; Alt+Left brings it back out.
    await third.focus()
    await page.keyboard.press('Alt+ArrowRight')
    await expect(rowFor(page, `Third-${id}`)).toHaveAttribute('aria-level', '3')
    await page.keyboard.press('Alt+ArrowLeft')
    await expect(rowFor(page, `Third-${id}`)).toHaveAttribute('aria-level', '2')

    // Left and Right close and open a branch.
    await chooseAction(page, second, 'New page')
    const name = page.getByRole('textbox', { name: 'Page title' })
    await name.fill(`Leaf-${id}`)
    await name.press('Enter')
    await expect(rowFor(page, `Leaf-${id}`)).toBeVisible()
    await second.focus()
    await page.keyboard.press('ArrowLeft')
    await expect(second).toHaveAttribute('aria-expanded', 'false')
    await expect(rowFor(page, `Leaf-${id}`)).toBeHidden()
    await page.keyboard.press('ArrowRight')
    await expect(rowFor(page, `Leaf-${id}`)).toBeVisible()

    // F2 renames the page that has the focus.
    await second.focus()
    await page.keyboard.press('F2')
    const field = page.getByRole('textbox', { name: 'Page title' })
    await expect(field).toBeFocused()
    await field.fill(`Renamed-${id}`)
    await field.press('Enter')
    await expect(rowFor(page, `Renamed-${id}`)).toBeFocused()
  })

  test('Delete moves the page to the trash and Undo brings it back', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Doomed-${id}`)

    await row.focus()
    await page.keyboard.press('Delete')
    const question = page.getByRole('dialog', { name: `Move “Doomed-${id}” to the trash?` })
    await question.getByRole('button', { name: 'Cancel' }).click()
    await expect(question).toBeHidden()
    await expect(row).toBeFocused()

    await page.keyboard.press('Delete')
    await question.getByRole('button', { name: 'Move to trash' }).click()

    await expect(rowFor(page, `Doomed-${id}`)).toHaveCount(0)
    await expect(notice(page, `“Doomed-${id}” was moved to the trash.`)).toBeVisible()
    // An Escape outside the notice (the one that closes a menu or a dialog) leaves it, and its Undo, alone.
    await page.keyboard.press('Escape')
    await expect(notice(page, `“Doomed-${id}” was moved to the trash.`)).toBeVisible()
    await page.getByRole('button', { name: 'Undo', exact: true }).click()
    await expect(rowFor(page, `Doomed-${id}`)).toBeVisible()
  })

  test('only one line can be reached with Tab', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    await createPageNamed(page, `Tab-${id}`)

    await expect(page.locator('[role="treeitem"][tabindex="0"]')).toHaveCount(1)
  })

  test('the context menu key opens the menu of the page', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Menu-${id}`)

    await row.focus()
    await page.keyboard.press('ContextMenu')

    await expect(page.getByRole('menuitem', { name: 'Rename' })).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(page.getByRole('menuitem', { name: 'Rename' })).toBeHidden()
  })
})

test.describe('with a mouse', () => {
  test.skip(({ isMobile }) => isMobile, 'A finger scrolls; it drags a page by its handle')
  // A tree nobody else changes: when the list moves between the press and the drag, the browser drags the row that is
  // then under the pointer.
  test.use({ storageState: SOLO_STATE_FILE })

  test('the right button opens the menu of a page, with its arrow at the row, and goes on to another one', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await openOwnWorkspace(page, `Right-${id}`, `Start-${id}`)
    await createPageNamed(page, `Upper-${id}`)
    await createPageNamed(page, `Lower-${id}`)
    const address = page.url()
    const menu = page.getByRole('menu')

    /** The tip of the arrow is under the pointer, at the edge of the row. */
    const pointsAt = async (row: Locator, x: number) => {
      const arrow = (await page.getByTestId('menu-arrow').boundingBox())!
      const box = (await row.boundingBox())!
      expect(Math.abs(arrow.x + arrow.width / 2 - (box.x + x))).toBeLessThan(2)
      expect(Math.abs(arrow.y - (box.y + box.height))).toBeLessThan(5)
    }

    const upper = rowFor(page, `Upper-${id}`)
    await upper.click({ button: 'right', position: { x: 90, y: 10 } })
    await expect(menu).toBeVisible()
    await pointsAt(upper, 90)

    // On another row, while this one's is open.
    const lower = rowFor(page, `Start-${id}`)
    const box = (await lower.boundingBox())!
    await page.mouse.click(box.x + 150, box.y + 10, { button: 'right' })
    await expect(page.getByRole('menu', { name: `Actions for Start-${id}` })).toBeVisible()
    await expect(menu).toHaveCount(1)
    await pointsAt(lower, 150)

    await page.keyboard.press('Escape')
    await expect(menu).toHaveCount(0)
    await expect(lower).toBeFocused()
    // None of it opened a page.
    expect(page.url()).toBe(address)
  })

  test('a page is dragged onto a folder to go into it, and above a page to go before it', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await openOwnWorkspace(page, `Mouse-${id}`, `Start-${id}`)
    await createPageNamed(page, `Anchor-${id}`, 'folder')
    await createPageNamed(page, `Dragged-${id}`)
    await createPageNamed(page, `Other-${id}`)
    const dragged = () => rowFor(page, `Dragged-${id}`)
    await unlockList(page)

    // The middle of a folder: into it.
    await dragged().dragTo(rowFor(page, `Anchor-${id}`))
    await expect(dragged()).toHaveAttribute('aria-level', '2')
    await expect(rowFor(page, `Anchor-${id}`)).toHaveAttribute('aria-expanded', 'true')

    // The top quarter of a row: just before it, at the same level.
    await dragged().dragTo(rowFor(page, `Other-${id}`), { targetPosition: { x: 40, y: 2 } })
    await expect(dragged()).toHaveAttribute('aria-level', '1')
    const [moved, other] = await positionsOf(page, [`Dragged-${id}`, `Other-${id}`])
    expect(moved).toBeLessThan(other!)
    expect(other! - moved!).toBe(1)

    // By the dots in front of it too.
    await dragged()
      .getByTestId('drag-handle')
      .dragTo(rowFor(page, `Anchor-${id}`))
    await expect(dragged()).toHaveAttribute('aria-level', '2')
  })

  test('a folder cannot be dropped on something in it', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await openOwnWorkspace(page, `Below-${id}`, `Start-${id}`)
    const parent = await createPageNamed(page, `Branch-${id}`, 'folder')
    await chooseAction(page, parent, 'New folder')
    await page.getByRole('textbox', { name: 'Page title' }).fill(`Leaf-${id}`)
    await page.keyboard.press('Enter')
    await expect(rowFor(page, `Leaf-${id}`)).toBeVisible()

    await unlockList(page)
    await rowFor(page, `Branch-${id}`).dragTo(rowFor(page, `Leaf-${id}`))

    await expect(rowFor(page, `Branch-${id}`)).toHaveAttribute('aria-level', '1')
    await expect(rowFor(page, `Leaf-${id}`)).toHaveAttribute('aria-level', '2')
  })

  test('rows are draggable by mouse only while the list is unlocked', async ({
    page,
  }, testInfo) => {
    const title = `Drag-${suffix(testInfo)}`
    await openOwnWorkspace(page, title, title)
    const row = rowFor(page, title)
    await expect(row).toHaveAttribute('draggable', 'false')
    await expect(row.getByTestId('drag-handle')).toHaveCount(0)

    await unlockList(page)
    await expect(row).toHaveAttribute('draggable', 'true')
    await expect(row.getByTestId('drag-handle')).toBeVisible()
  })
})

test.describe('with a finger', () => {
  test.skip(
    ({ isMobile, browserName }) => !isMobile || browserName !== 'chromium',
    'Real touches, which only Chromium can be sent',
  )
  test.use({ storageState: SOLO_STATE_FILE })

  /** One finger on the screen, as the browser gets it from the system: it may still decide to scroll. */
  async function finger(page: Page) {
    const devtools = await page.context().newCDPSession(page)
    const touch = (type: 'touchStart' | 'touchMove' | 'touchEnd', x?: number, y?: number) =>
      devtools.send('Input.dispatchTouchEvent', {
        type,
        touchPoints: x === undefined ? [] : [{ x, y: y! }],
      })
    let at = { x: 0, y: 0 }
    return {
      async down(x: number, y: number) {
        at = { x, y }
        await touch('touchStart', x, y)
      },
      async moveTo(x: number, y: number) {
        const from = at
        for (let step = 1; step <= 8; step++)
          await touch(
            'touchMove',
            from.x + ((x - from.x) * step) / 8,
            from.y + ((y - from.y) * step) / 8,
          )
        at = { x, y }
      },
      up: () => touch('touchEnd'),
    }
  }

  const boxOf = async (locator: Locator) => (await locator.boundingBox())!

  test('once unlocked, a page is dragged by its handle into a folder, and back out above a page', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await openOwnWorkspace(page, `Finger-${id}`, `Start-${id}`)
    await createPageNamed(page, `Anchor-${id}`, 'folder')
    await createPageNamed(page, `Dragged-${id}`)
    await createPageNamed(page, `Other-${id}`)
    const dragged = () => rowFor(page, `Dragged-${id}`)
    const lock = page.getByRole('button', { name: 'Reorder pages', exact: true })
    await expect(lock).toHaveAttribute('aria-pressed', 'false')
    await expect(dragged().getByTestId('drag-handle')).toHaveCount(0)
    await lock.tap()
    await expect(lock).toHaveAttribute('aria-pressed', 'true')

    const touch = await finger(page)
    const dragTo = async (title: string, part: number) => {
      const handle = await boxOf(dragged().getByTestId('drag-handle'))
      const row = await boxOf(rowFor(page, title))
      await touch.down(handle.x + handle.width / 2, handle.y + handle.height / 2)
      await touch.moveTo(handle.x + handle.width / 2, row.y + row.height * part)
      await touch.up()
    }

    await dragTo(`Anchor-${id}`, 0.5)
    await expect(dragged()).toHaveAttribute('aria-level', '2')
    await expect(rowFor(page, `Anchor-${id}`)).toHaveAttribute('aria-expanded', 'true')

    await dragTo(`Other-${id}`, 0.1)
    await expect(dragged()).toHaveAttribute('aria-level', '1')
    const [moved, other] = await positionsOf(page, [`Dragged-${id}`, `Other-${id}`])
    expect(other! - moved!).toBe(1)
    // The list is still there, and no page was opened by the finger that lifted.
    await expect(page.getByTestId('home-list')).toBeVisible()

    // Left and back again, the list is locked.
    await page.getByTestId('bottom-bar').getByRole('link', { name: 'Tags' }).tap()
    await expect(page.getByTestId('home-list')).toBeHidden()
    await openSidebar(page)
    await expect(lock).toHaveAttribute('aria-pressed', 'false')
    await expect(page.getByTestId('drag-handle')).toHaveCount(0)
  })

  test('a tap at once after a quick drop is not lost', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await openOwnWorkspace(page, `Quick-${id}`, `Start-${id}`)
    await createPageNamed(page, `Dragged-${id}`)
    await createPageNamed(page, `Other-${id}`)
    await page.getByRole('button', { name: 'Reorder pages', exact: true }).tap()
    const handle = await boxOf(rowFor(page, `Dragged-${id}`).getByTestId('drag-handle'))
    const other = await boxOf(rowFor(page, `Other-${id}`))
    const tags = await boxOf(linkTo(page, 'tags'))

    // The finger lifts while it still moves, and goes straight to the bar: without what Playwright waits for before a tap.
    const touch = await finger(page)
    await touch.down(handle.x + handle.width / 2, handle.y + handle.height / 2)
    await touch.moveTo(handle.x + handle.width / 2, other.y + other.height * 0.9)
    await touch.up()
    await touch.down(tags.x + tags.width / 2, tags.y + tags.height / 2)
    await touch.up()
    await expect(page).toHaveURL(/\/tags$/)

    // The page went along. Its row moves when the server has the new place.
    await openSidebar(page)
    await expect
      .poll(async () => {
        const [moved, before] = await positionsOf(page, [`Dragged-${id}`, `Other-${id}`])
        return moved! - before!
      })
      .toBe(1)
  })

  test('a long press opens the menu of the page, which stays open when the finger lifts', async ({
    page,
  }, testInfo) => {
    const title = `Held-${suffix(testInfo)}`
    await openOwnWorkspace(page, title, title)
    await openSidebar(page)
    // A trial click waits until the row stands still.
    await rowFor(page, title).click({ trial: true })
    const row = await boxOf(rowFor(page, title))
    const touch = await finger(page)

    await touch.down(row.x + row.width / 2, row.y + row.height / 2)
    const rename = page.getByRole('menuitem', { name: 'Rename' })
    await expect(rename).toBeVisible()
    await touch.up()
    // Longer than the click of the press may take to come.
    await page.waitForTimeout(600)

    await expect(rename).toBeVisible()
    await expect(page.getByTestId('home-list')).toBeVisible()
    await rename.tap()
    await expect(page.getByRole('textbox', { name: 'Page title' })).toBeFocused()
  })
})

test.describe('the trash', () => {
  test('a page goes to the trash and is restored from the trash page', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Trashed-${id}`)

    await trashFromMenu(page, row)
    await expect(rowFor(page, `Trashed-${id}`)).toHaveCount(0)
    await expect(notice(page, `“Trashed-${id}” was moved to the trash.`)).toBeVisible()

    await openTrash(page)
    await expect(page.getByRole('heading', { level: 1, name: 'Trash', exact: true })).toBeVisible()
    await expect(page.getByTestId('trash-list')).toContainText(`Trashed-${id}`)

    await page.getByRole('button', { name: `Restore Trashed-${id}` }).click()
    await expect(page.getByTestId('trash-list').getByText(`Trashed-${id}`)).toHaveCount(0)
    await expect(notice(page, `“Trashed-${id}” was restored.`)).toBeVisible()

    await page.goto('/')
    await openSidebar(page)
    await expect(rowFor(page, `Trashed-${id}`)).toBeVisible()
  })

  test('Undo in the notice brings the page back at once', async ({ page }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Undone-${id}`)

    await trashFromMenu(page, row)
    await page.getByRole('button', { name: 'Undo', exact: true }).click()

    await expect(notice(page, `“Undone-${id}” was restored.`)).toBeVisible()
    await openSidebar(page)
    await expect(rowFor(page, `Undone-${id}`)).toBeVisible()
  })

  test('trashing a folder takes what is in it along, and restoring it brings it back', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const parent = await createPageNamed(page, `Folder-${id}`, 'folder')
    await chooseAction(page, parent, 'New page')
    await nameNew(page, `Inside-${id}`)

    await trashFromMenu(page, rowFor(page, `Folder-${id}`))
    await expect(notice(page, `“Folder-${id}” was moved to the trash.`)).toBeVisible()
    await openSidebar(page)
    await expect(rowFor(page, `Folder-${id}`)).toHaveCount(0)
    await expect(rowFor(page, `Inside-${id}`)).toHaveCount(0)

    await openTrash(page)
    // The trash lists the top of what was trashed, which is what a person restores.
    await expect(page.getByTestId('trash-list')).toContainText(`Folder-${id}`)
    await expect(page.getByTestId('trash-list')).not.toContainText(`Inside-${id}`)
    await page.getByRole('button', { name: `Restore Folder-${id}` }).click()
    await expect(notice(page, `“Folder-${id}” was restored.`)).toBeVisible()

    await page.goto('/')
    await openSidebar(page)
    await expect(rowFor(page, `Folder-${id}`)).toBeVisible()
    await expect(rowFor(page, `Inside-${id}`)).toBeVisible()
  })

  test('a page trashed on its own stays in the trash when its folder comes back', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const parent = await createPageNamed(page, `Home-${id}`, 'folder')
    await chooseAction(page, parent, 'New page')
    await trashFromMenu(page, await nameNew(page, `Kid-${id}`))
    await expect(notice(page, `“Kid-${id}” was moved to the trash.`)).toBeVisible()
    await openSidebar(page)
    await expect(rowFor(page, `Kid-${id}`)).toHaveCount(0)
    await trashFromMenu(page, rowFor(page, `Home-${id}`))
    await expect(notice(page, `“Home-${id}” was moved to the trash.`)).toBeVisible()

    // Only the top of what was trashed is listed; the child is under it.
    await openTrash(page)
    await expect(page.getByTestId('trash-list')).not.toContainText(`Kid-${id}`)
    await page.getByRole('button', { name: `Restore Home-${id}` }).click()
    await expect(notice(page, `“Home-${id}” was restored.`)).toBeVisible()

    // The parent is back, and the child is now the top of its own piece of trash.
    await expect(page.getByTestId('trash-list')).toContainText(`Kid-${id}`)
    await expect(page.getByTestId('trash-list')).not.toContainText(`Home-${id}`)
  })

  test('a page in the trash that is opened says so and can be restored from there', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const row = await createPageNamed(page, `Opened-${id}`)
    const pageId = await pageIdOf(row)
    await trashFromMenu(page, row)
    await expect(notice(page, `“Opened-${id}” was moved to the trash.`)).toBeVisible()

    await page.goto(`/p/${pageId}`)

    // The sync pill is a status too, so the banner is found by its words.
    const banner = page.getByRole('status').filter({ hasText: 'This page is in the trash.' })
    await expect(banner).toBeVisible()
    await banner.getByRole('button', { name: 'Restore' }).click()
    await expect(banner).toHaveCount(0)
  })
})

test.describe('on a phone', () => {
  test.skip(
    ({ isMobile }) => !isMobile,
    'The home screen and the bar exist only on a narrow screen',
  )

  const homeList = (page: Page) => page.getByTestId('home-list')
  /** Where the browser's history is: what the phone's own back gesture goes through. */
  const position = (page: Page) =>
    page.evaluate(() => (window.history.state as { position: number }).position)

  test('the list stays when a page is trashed from it, and Undo works above the bar', async ({
    page,
  }, testInfo) => {
    const title = `Stays-${suffix(testInfo)}`
    await page.goto('/')
    const row = await createPageNamed(page, title)

    await trashFromMenu(page, row)

    await expect(homeList(page)).toBeVisible()
    await expect(rowFor(page, title)).toHaveCount(0)
    const undo = page.getByRole('button', { name: 'Undo', exact: true })
    const bar = (await page.getByTestId('bottom-bar').boundingBox())!
    const box = (await undo.boundingBox())!
    expect(box.y + box.height).toBeLessThanOrEqual(bar.y)
    await undo.click()
    await expect(rowFor(page, title)).toBeVisible()
    await expect(homeList(page)).toBeVisible()
  })

  test('the list of pages is the home screen, with the bar at the bottom of every screen', async ({
    page,
  }, testInfo) => {
    const title = `Home-${suffix(testInfo)}`
    await page.goto('/')
    await expect(homeList(page)).toBeVisible()
    await expect(page.getByRole('banner')).toContainText('Inkpact')
    await expect(page.getByTestId('back')).toHaveCount(0)
    await expect(page).toHaveTitle(/^Pages/)
    await (await createPageNamed(page, title)).click()
    await expect(page.getByTestId('page-title')).toHaveValue(title)

    const bar = page.getByTestId('bottom-bar')
    const { height } = page.viewportSize()!
    const atTheBottom = async () => {
      const box = (await bar.boundingBox())!
      expect(Math.round(box.y + box.height)).toBe(height)
    }
    await atTheBottom()
    for (const [name, address] of [
      ['To-dos', '/todos'],
      ['Tags', '/tags'],
    ] as const) {
      await bar.getByRole('link', { name }).click()
      await expect(page).toHaveURL(address)
      await expect(bar.getByRole('link', { name })).toHaveAttribute('aria-current', 'page')
      await atTheBottom()
    }
    await bar.getByRole('link', { name: 'Pages' }).click()
    await expect(homeList(page)).toBeVisible()
    await atTheBottom()
  })

  /** Opens a new page with more text than fits on a phone. The text has the focus. */
  async function longPage(page: Page, title: string) {
    await page.goto('/')
    await (await createPageNamed(page, title)).click()
    await expect(page.getByTestId('page-title')).toHaveValue(title)
    const text = page.getByTestId('editor').locator('[contenteditable="true"]')
    await text.click()
    for (let line = 1; line <= 50; line++) await page.keyboard.type(`line ${line}\n`)
    await expect(text).toContainText('line 50')
  }

  test('the bar slides away while a page is read, and comes back on the way up and at the end', async ({
    page,
  }, testInfo) => {
    await longPage(page, `Read-${suffix(testInfo)}`)
    const bar = page.getByTestId('bottom-bar')
    const main = page.locator('#main')
    const scroll = (by: number) => main.evaluate((el, top) => el.scrollBy({ top }), by)
    const { height } = page.viewportSize()!
    const bottomOf = async (testId: string) => {
      const box = (await page.getByTestId(testId).boundingBox())!
      return Math.round(box.y + box.height)
    }

    await main.evaluate((el) => el.scrollTo({ top: 0 }))
    await expect(bar).toBeInViewport({ ratio: 1 })
    await scroll(200)
    await expect(bar).not.toBeInViewport()
    // With the focus in the text, its buttons take the place of the bar.
    await expect.poll(() => bottomOf('editor-toolbar')).toBe(height)
    // Nothing in the page moved for it, and the window does not scroll to the bar that is below it.
    expect(await main.evaluate((el) => el.scrollTop)).toBe(200)
    const windowScrolls = await page.evaluate(() => {
      window.scrollTo(0, 100)
      return window.scrollY
    })
    expect(windowScrolls).toBe(0)

    await scroll(-50)
    await expect(bar).toBeInViewport({ ratio: 1 })
    await expect.poll(() => bottomOf('bottom-bar')).toBe(height)
    const top = (await bar.boundingBox())!.y
    await expect.poll(() => bottomOf('editor-toolbar')).toBe(Math.round(top))

    // At the end the whole page is above the bar.
    await scroll(100)
    await expect(bar).not.toBeInViewport()
    await scroll(10_000)
    await expect(bar).toBeInViewport({ ratio: 1 })
    await expect.poll(() => bottomOf('bottom-bar')).toBe(height)
    const end = await main.evaluate((el) => el.firstElementChild!.getBoundingClientRect().bottom)
    expect(end).toBeLessThanOrEqual(top + 1)
  })

  test('the Tab key reaches the bar that slid away, and it comes back', async ({
    page,
  }, testInfo) => {
    await longPage(page, `Tab-${suffix(testInfo)}`)
    const bar = page.getByTestId('bottom-bar')
    const main = page.locator('#main')
    await main.evaluate((el) => el.scrollTo({ top: 0 }))
    await expect(bar).toBeInViewport({ ratio: 1 })
    await main.evaluate((el) => el.scrollTo({ top: 200 }))
    await expect(bar).not.toBeInViewport()

    await page.getByTestId('bar-pages').focus()
    await expect(bar).toBeInViewport({ ratio: 1 })
    await page.keyboard.press('Enter')
    await expect(homeList(page)).toBeVisible()
  })

  test('a page goes back to the list with its arrow and with the phone’s own way back, and so does one opened by its address', async ({
    page,
  }, testInfo) => {
    const title = `Back-${suffix(testInfo)}`
    const workspaceId = await sharedWorkspaceId(page.request)
    const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
      headers: await csrf(page),
      data: { title, parentId: null },
    })
    expect(made.status()).toBe(201)
    const pageId = ((await made.json()) as { page: { id: string } }).page.id
    await page.goto(`/p/${pageId}`)
    await expect(page.getByTestId('page-title')).toHaveValue(title)

    // Nothing to go back to: a reminder opened it. The list takes its place.
    await page.getByTestId('back').click()
    await expect(homeList(page)).toBeVisible()
    await expect(page).toHaveURL('/')
    const home = await position(page)

    await rowFor(page, title).click()
    await expect(page.getByTestId('page-title')).toHaveValue(title)
    await page.getByTestId('back').click()
    await expect(homeList(page)).toBeVisible()

    await rowFor(page, title).click()
    await expect(page.getByTestId('page-title')).toHaveValue(title)
    await page.goBack()
    await expect(homeList(page)).toBeVisible()

    // Pages goes back to the list it came from, past everything that was opened since, and a reload does not change that.
    await rowFor(page, title).click()
    await page.getByTestId('bottom-bar').getByRole('link', { name: 'Tags' }).click()
    await expect(page).toHaveURL('/tags')
    await page.reload()
    await page.getByTestId('bar-pages').click()
    await expect(homeList(page)).toBeVisible()
    expect(await position(page)).toBe(home)
    await expect(rowFor(page, title)).toHaveAttribute('data-page-id', pageId)
  })

  test('the buttons of a page are in the bar at the top, and the title starts right under it', async ({
    page,
  }, testInfo) => {
    await page.goto('/')
    const title = `Bar-${suffix(testInfo)}`
    const row = await createPageNamed(page, title)
    await row.click()
    const bar = page.getByTestId('page-bar')
    await expect(page.getByTestId('page-title')).toHaveValue(title)

    const { width } = page.viewportSize()!
    const back = (await page.getByTestId('back').boundingBox())!
    let edge = back.x + back.width
    for (const name of ['Favorite', 'To-do', 'Page history', `Share “${title}”`]) {
      const button = bar.getByRole('button', { name, exact: true })
      await expect(button).toBeVisible()
      const box = (await button.boundingBox())!
      // Side by side, none over another or off the screen.
      expect(box.x).toBeGreaterThanOrEqual(edge)
      edge = box.x + box.width
    }
    expect(edge).toBeLessThanOrEqual((await page.getByTestId('search-open').boundingBox())!.x)
    expect(edge).toBeLessThan(width)
    const header = (await page.getByRole('banner').boundingBox())!
    const heading = (await page.getByTestId('page-title').boundingBox())!
    expect(heading.y - (header.y + header.height)).toBeLessThan(24)

    // The dialog opens from the bar as it does elsewhere.
    await bar.getByTestId('page-share').click()
    await expect(page.getByRole('dialog')).toBeVisible()
  })

  test('every control of the home screen is large enough to touch', async ({ page }, testInfo) => {
    await page.goto('/')
    await createPageNamed(page, `Touch-${suffix(testInfo)}`)

    // Measured in one pass in the browser: the list holds every page the suite has made by now (hundreds), and a round
    // trip per control took longer than the test may.
    const { small, lowLines } = await page.locator('body').evaluate((screen) => {
      const shown = (element: Element) => {
        const box = element.getBoundingClientRect()
        // What is only there for a screen reader is one pixel: no finger has to hit that.
        return box.width > 1 && box.height > 1 && element.checkVisibility()
      }
      const controls = [...screen.querySelectorAll('button, a, [role="treeitem"]')].filter(shown)
      const lines = [...document.querySelectorAll('[role="treeitem"]')]
      return {
        // The arrow sits inside a 44 px line, so the line is the target; it is 28 px.
        small: controls
          .filter((control) => control.getBoundingClientRect().height < 28)
          .map((control) => control.textContent?.trim() ?? '?'),
        lowLines: lines
          .filter((line) => line.getBoundingClientRect().height < 44)
          .map((line) => line.textContent?.trim() ?? '?'),
      }
    })
    expect(small).toEqual([])
    expect(lowLines).toEqual([])
  })

  test('the + asks what to add, and makes a to-do and a folder that pages go into', async ({
    page,
  }, testInfo) => {
    const id = suffix(testInfo)
    await page.goto('/')
    const todo = await createPageNamed(page, `Task-${id}`, 'todo')
    await expect(todo.getByRole('checkbox', { name: `Done: Task-${id}` })).not.toBeChecked()

    const folder = await createPageNamed(page, `Map-${id}`, 'folder')
    await expect(folder.getByTestId('folder-sign')).toBeVisible()
    await chooseAction(page, folder, 'New page')
    await expect(await nameNew(page, `Filed-${id}`)).toHaveAttribute('aria-level', '2')

    // Escape closes only the question, and the focus is back on the button.
    await addButton(page).click()
    await expect(page.getByTestId('add-menu')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(page.getByTestId('add-menu')).toBeHidden()
    await expect(homeList(page)).toBeVisible()
    await expect(addButton(page)).toBeFocused()
  })

  test('a new page opens with the cursor in its title, and is in the list after it', async ({
    page,
  }, testInfo) => {
    const title = `Named-${suffix(testInfo)}`
    await page.goto('/')

    await addButton(page).click()
    await page.getByTestId('add-page').click()
    await expect(page.getByTestId('page-title')).toBeFocused()
    await page.keyboard.type(title)
    await page.keyboard.press('Enter')
    await expect(page.getByTestId('editor').locator('.ProseMirror')).toBeFocused()

    await page.getByTestId('back').click()
    await expect(rowFor(page, title)).toBeVisible()
    expect(await levelOf(rowFor(page, title))).toBe(1)
  })
})

test.describe('on a low screen', () => {
  // A workspace of its own: how long its lists are decides what fits.
  test.use({ storageState: SOLO_STATE_FILE })

  /** The sidebar beside the page, or the home screen of a narrow window. */
  const sidebar = (page: Page) =>
    page.getByTestId('sidebar-content').or(page.getByTestId('home-list'))
  /** The parts of the sidebar that lie over the one above them, from top to bottom. */
  const overlapping = (page: Page) =>
    sidebar(page).evaluate((sidebar) => {
      // The home screen has the tree in a list that scrolls: what is in there cannot lie over the field above it.
      const clips = (part: Element) => getComputedStyle(part).overflowY !== 'visible'
      const parts = [...sidebar.children].flatMap((part) =>
        part.querySelector('[role="tree"]') && !clips(part) ? [...part.children] : [part],
      )
      return parts
        .filter((part, index) => {
          const above = parts[index - 1]?.getBoundingClientRect()
          return above !== undefined && part.getBoundingClientRect().top < above.bottom
        })
        .map((part) => part.textContent?.trim().slice(0, 40))
    })
  /** How far the content of an element is higher than the element. */
  const scrolls = (element: Locator) =>
    element.evaluate(({ scrollHeight, clientHeight }) => scrollHeight - clientHeight)

  // The home screen, and the sidebar beside the page.
  for (const width of [740, 1000])
    test(`everything in a sidebar of a window ${width} wide can be reached`, async ({
      page,
    }, testInfo) => {
      const { workspaceId, pageId } = await openOwnWorkspace(
        page,
        `Low-${width}-${suffix(testInfo)}`,
        'Page 0',
      )
      const headers = await csrf(page)
      for (let number = 1; number <= 15; number++) {
        const made = await page.request.post(`/api/workspaces/${workspaceId}/pages`, {
          headers,
          data: { title: `Page ${number}`, parentId: null },
        })
        expect(made.status()).toBe(201)
        if (number > 5) continue
        const { id } = ((await made.json()) as { page: { id: string } }).page
        const starred = await page.request.put(`/api/pages/${id}/favorite`, { headers, data: {} })
        expect(starred.status()).toBe(204)
        if (number > 1) continue
        // Overdue, for the count beside To-dos and its text for screen readers.
        const overdue = await page.request.patch(`/api/pages/${id}/todo`, {
          headers,
          data: { isTodo: true, dueAt: '2020-01-06T09:30:00Z' },
        })
        expect(overdue.status()).toBe(200)
      }
      // A phone on its side, or a page at 400% zoom.
      await page.setViewportSize({ width, height: 340 })
      await page.goto(`/p/${pageId}`)
      await openSidebar(page)
      await expect(page.getByRole('navigation', { name: 'Favorites' })).toBeVisible()

      await expect(page.getByTestId('todos-overdue-count')).toBeAttached()

      expect(await overlapping(page)).toEqual([])
      // Only the sidebar scrolls, not the window with it.
      expect(await scrolls(page.locator('html'))).toBe(0)
      // A trial click scrolls to the control, and fails when something else lies over it.
      const press = (control: Locator) => control.click({ trial: true, timeout: 5_000 })
      await press(addButton(page))
      await press(rowFor(page, 'Page 15'))
      for (const screen of ['tags', 'todos', 'trash'] as const) await press(linkTo(page, screen))
      // The first and the last line of both menus.
      const pressEnds = async () => {
        const lines = page.getByRole('menu').locator('[role^="menuitem"]')
        await press(lines.first())
        await press(lines.last())
        await page.keyboard.press('Escape')
        await expect(page.getByRole('menu')).toBeHidden()
      }
      await openUserMenu(page)
      await pressEnds()
      await openRowMenu(rowFor(page, 'Page 15'))
      await pressEnds()

      // On a narrow screen a page takes the place of the list, which comes back where it was left.
      if (width < 768) {
        const scroller = page.getByTestId('home-list-scroller')
        const place = () => scroller.evaluate((element) => element.scrollTop)
        await rowFor(page, 'Page 15').scrollIntoViewIfNeeded()
        const left = await place()
        expect(left).toBeGreaterThan(0)
        await rowFor(page, 'Page 15').click()
        await expect(page.getByTestId('page-title')).toHaveValue('Page 15')
        await page.goBack()
        await expect(rowFor(page, 'Page 15')).toBeInViewport()
        expect(await place()).toBe(left)
        // Pressed in the list, Pages goes to its start.
        await page.getByTestId('bar-pages').click()
        await expect.poll(place).toBe(0)
      }

      // With room enough only the tree scrolls (on the home screen: the one list it is in), and the rest stays where it is.
      await page.setViewportSize({ width, height: 1000 })
      expect(await overlapping(page)).toEqual([])
      expect(await scrolls(sidebar(page))).toBe(0)
      const list = page.getByTestId(width < 768 ? 'home-list-scroller' : 'tree-scroller')
      expect(await scrolls(list)).toBeGreaterThan(0)
      await expect(page.getByTestId('user-name')).toBeInViewport({ ratio: 1 })
    })
})

test('the sidebar and the page area do not scroll sideways', async ({ page }) => {
  await page.goto('/')
  await openSidebar(page)

  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  )
  expect(overflow).toBeLessThanOrEqual(0)
})
