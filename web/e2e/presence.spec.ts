import type { Browser, Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import { csrf, secondPerson, sharedWorkspaceId } from './helpers'

/**
 * Who else is on a page (run 2.7): two people see each other's initials and caret, live, and a share link's guest and a
 * member see each other without a name. The other person works in a browser context of their own; a browser context has no
 * hidden tabs, so hiding is done by telling the page it is hidden.
 */

const stamp = (testInfo: TestInfo) =>
  `${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`

const editorOf = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')
const others = (page: Page) => page.getByTestId('page-presence')
const caretIn = (page: Page) => editorOf(page).getByTestId('presence-caret')

async function newPage(owner: Page, testInfo: TestInfo): Promise<string> {
  const workspaceId = await sharedWorkspaceId(owner.request)
  const made = await owner.request.post(`/api/workspaces/${workspaceId}/pages`, {
    headers: await csrf(owner),
    data: { title: `Together ${stamp(testInfo)}`, parentId: null },
  })
  expect(made.status()).toBe(201)
  return ((await made.json()) as { page: { id: string } }).page.id
}

async function openEditor(page: Page, path: string) {
  await page.goto(path)
  await expect(editorOf(page)).toHaveAttribute('contenteditable', 'true')
}

async function setVisibility(page: Page, state: 'visible' | 'hidden') {
  await page.evaluate((next) => {
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => next })
    document.dispatchEvent(new Event('visibilitychange'))
  }, state)
}

/** The text of the paragraph up to the other person's caret. */
const textBeforeCaret = (page: Page) =>
  caretIn(page).evaluate((caret) => {
    const range = document.createRange()
    range.setStart(caret.closest('p')!, 0)
    range.setEndBefore(caret)
    return range.toString()
  })

/**
 * Puts the caret after `text`, all there is on the page, and waits until the other person sees it there. On a busy machine
 * the caret was once still at the start of the line after the key, and what was typed next went there.
 */
async function caretToEnd(page: Page, seenBy: Page, text: string) {
  await expect(async () => {
    await page.keyboard.press('Control+End')
    await expect.poll(() => textBeforeCaret(seenBy), { timeout: 1_000 }).toBe(text)
  }).toPass({ timeout: 15_000 })
}

test('two people on one page see each other, and each other’s caret as it moves', async ({
  page: owner,
  browser,
}, testInfo) => {
  test.setTimeout(120_000)
  const pageId = await newPage(owner, testInfo)
  const maria = await secondPerson(
    browser,
    owner,
    'Maria de Vries',
    `maria-${stamp(testInfo)}@example.com`,
  )
  const watched = await watchPage(maria.page)

  // Alone: nobody is shown.
  await openEditor(owner, `/p/${pageId}`)
  await editorOf(owner).click()
  await owner.keyboard.type('Milk and eggs')
  await expect(others(owner)).toHaveCount(0)
  const line = editorOf(owner).locator('p')
  const alone = (await line.boundingBox())!

  await openEditor(maria.page, `/p/${pageId}`)
  await expect(others(owner)).toHaveAccessibleName('Also here: Maria de Vries')
  await expect(others(owner).getByTestId('presence-avatar')).toHaveText('MV')
  await expect(others(maria.page)).toHaveAccessibleName('Also here: E2E Admin')
  // The owner's caret was there before Maria came.
  await expect(caretIn(maria.page)).toContainText('E2E Admin')
  expect(await textBeforeCaret(maria.page)).toBe('Milk and eggs')

  // Maria types: her words and her caret arrive, with her name over it for a moment.
  await editorOf(maria.page).click()
  await caretToEnd(maria.page, owner, 'Milk and eggs')
  await maria.page.keyboard.type(', bread')
  await expect(editorOf(owner)).toContainText('Milk and eggs, bread')
  await expect.poll(() => textBeforeCaret(owner)).toBe('Milk and eggs, bread')
  await expect(caretIn(owner).getByText('Maria de Vries')).toBeVisible()
  await expect(caretIn(owner).getByText('Maria de Vries')).toBeHidden({ timeout: 10_000 })

  // Her caret at the end of the line does not push the text below it down.
  expect((await line.boundingBox())!.height).toBe(alone.height)

  // The names are in the list, which does not stick to the edge of a phone's screen.
  await others(owner).click()
  await expect
    .poll(async () => (await owner.getByTestId('presence-list').boundingBox())?.x)
    .toBeGreaterThanOrEqual(8)
  await expect(owner.getByTestId('presence-list').getByRole('listitem')).toHaveText([
    /Maria de Vries$/,
  ])
  await owner.keyboard.press('Escape')
  await expect(owner.getByTestId('presence-list')).toHaveCount(0)

  // A hidden tab is not there; shown again it is.
  await setVisibility(maria.page, 'hidden')
  await expect(others(owner)).toHaveCount(0)
  await expect(caretIn(owner)).toHaveCount(0)
  await setVisibility(maria.page, 'visible')
  await expect(others(owner)).toHaveAccessibleName('Also here: Maria de Vries')

  // Another page, and she is gone from this one.
  await maria.page.goto('/')
  await expect(others(owner)).toHaveCount(0)

  expect(watched.violations, 'CSP violations of the second person').toEqual([])
  expect(watched.errors, 'errors of the second person').toEqual([])
  await maria.leave()
})

test('a share link’s guest and a member see that the other is there, without a name', async ({
  page: owner,
  browser,
}, testInfo) => {
  test.setTimeout(120_000)
  const pageId = await newPage(owner, testInfo)
  const made = await owner.request.post(`/api/pages/${pageId}/links`, {
    headers: await csrf(owner),
    data: { role: 'editor' },
  })
  expect(made.ok()).toBe(true)
  const { url } = (await made.json()) as { url: string }
  const guest = await guestBrowser(browser)

  await openEditor(owner, `/p/${pageId}`)
  await editorOf(owner).click()
  await owner.keyboard.type('Hello')
  await openEditor(guest.page, `/s${new URL(url).hash}`)

  await expect(others(owner)).toHaveAccessibleName('Also here: Guest')
  await expect(others(guest.page)).toHaveAccessibleName('Also here: Someone')
  await expect(caretIn(guest.page)).toContainText('Someone')
  await editorOf(guest.page).click()
  await caretToEnd(guest.page, owner, 'Hello')
  await guest.page.keyboard.type(' there')
  await expect(caretIn(owner)).toContainText('Guest')

  await others(guest.page).click()
  await expect(guest.page.getByTestId('presence-list')).toContainText('Someone')
  await expect(guest.page.locator('body')).not.toContainText('E2E Admin')

  expect(guest.violations, 'CSP violations of the guest').toEqual([])
  expect(guest.errors, 'errors of the guest').toEqual([])
  await guest.context.close()
  await expect(others(owner)).toHaveCount(0)
})

/** A browser with no account, its CSP and errors watched. */
async function guestBrowser(browser: Browser) {
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  return { context, page, ...(await watchPage(page)) }
}
