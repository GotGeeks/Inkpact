import type { Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import { backToPage, createPageNamed, csrf, pageIdOf } from './helpers'

/**
 * A page's history (run B.5b): the panel lists a page's versions and shows one, looking at a version changes nothing on
 * the page, and restoring one puts it back.
 *
 * Most tests answer for the versions themselves: the e2e server keeps the capture at its own pace (two idle minutes, see
 * playwright.config.ts), and a faster one made the rest of the suite time out. One test, on the desktop, waits for a real
 * capture and restores real versions.
 */

const unique = (testInfo: TestInfo, name: string) =>
  `${name} ${testInfo.project.name} ${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`

const editorBody = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')
const panel = (page: Page) => page.getByRole('dialog')
const rows = (page: Page) => panel(page).getByTestId('version-row')

async function newPage(page: Page, title: string) {
  await page.goto('/')
  const id = await pageIdOf(await createPageNamed(page, title))
  await backToPage(page)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  await expect(editorBody(page)).toHaveAttribute('contenteditable', 'true')
  return id
}

/** Paragraphs, each of plain words or of one piece of text with a mark. */
type Words = string | { text: string; mark: object }
const doc = (...paragraphs: Words[]) => ({
  type: 'doc',
  content: paragraphs.map((words) => ({
    type: 'paragraph',
    content: [
      typeof words === 'string'
        ? { type: 'text', text: words }
        : { type: 'text', text: words.text, marks: [words.mark] },
    ],
  })),
})

const person = (id: string, displayName: string) => ({
  id: `0a1b2c3d-0000-4000-8000-0000000000${id}`,
  displayName,
})

/**
 * Answers the page's list and its versions' content, as the server would: newest first, a rename on top. Intercepted
 * without a reload, which WebKit's service worker would otherwise answer past the route. The middle version was written by
 * two people. Gives the versions whose content was read, in order.
 */
async function answerVersions(
  page: Page,
  pageId: string,
  title: string,
  { first, later }: { first: Words[]; later: Words[] } = {
    first: ['The first words'],
    later: ['The first words, and more of them'],
  },
) {
  const read: string[] = []
  const versions = [
    {
      id: 'v3',
      createdAt: '2026-11-12T12:00:00Z',
      kind: 'rename',
      title: `${title} renamed`,
      texts: later,
      by: true,
    },
    {
      id: 'v2',
      createdAt: '2026-11-12T11:00:00Z',
      kind: 'automatic',
      title,
      texts: later,
      by: false,
    },
    {
      id: 'v1',
      createdAt: '2026-11-12T10:00:00Z',
      kind: 'automatic',
      title,
      texts: first,
      by: false,
    },
  ].map((v) => ({
    ...v,
    id: `0a1b2c3d-0000-4000-8000-00000000000${v.id.slice(1)}`,
    createdBy: v.by ? person('aa', 'Someone') : null,
    authors: v.id === 'v2' ? [person('aa', 'Someone'), person('ab', 'Robin')] : [],
    guests: false,
    deletedAuthors: false,
    authorsComplete: true,
    bytes: 100,
  }))
  await page.route(
    (url) => url.pathname === `/api/pages/${pageId}/versions`,
    (route) =>
      route.fulfill({
        json: {
          versions: versions.map((v) => ({ ...v, texts: undefined, by: undefined })),
          activity: [],
          order: versions.map((v) => v.id),
          next: null,
          state: 'ready',
          failure: null,
          pageContent: '0.0',
        },
      }),
  )
  await page.route(
    (url) => url.pathname.startsWith(`/api/pages/${pageId}/versions/`),
    (route) => {
      const version = versions.find((v) => route.request().url().endsWith(v.id))!
      read.push(version.id)
      return route.fulfill({
        json: {
          id: version.id,
          createdAt: version.createdAt,
          kind: version.kind,
          title: version.title,
          content: doc(...version.texts),
        },
      })
    },
  )
  return read
}

async function closePanel(page: Page) {
  await panel(page).getByRole('button', { name: 'Close the history' }).click()
  await expect(panel(page)).toBeHidden()
}

test("a page's versions are listed and one is looked at, without changing the page", async ({
  page,
  isMobile,
}, testInfo) => {
  const title = unique(testInfo, 'History')
  const pageId = await newPage(page, title)
  await editorBody(page).click()
  await page.keyboard.type('What the page says now')

  // The real server answers for the page, in the shape the panel reads (asked past the routes below).
  const real = await page.request.get(`/api/pages/${pageId}/versions`)
  expect(real.status()).toBe(200)
  const body = (await real.json()) as { versions: unknown[]; state: string }
  expect(Array.isArray(body.versions)).toBe(true)
  expect(['ready', 'pending']).toContain(body.state)

  await answerVersions(page, pageId, title)
  const open = page.getByRole('button', { name: 'Page history' })
  await open.click()
  await expect(panel(page)).toBeVisible()
  await expect(panel(page).getByRole('heading', { name: `History of “${title}”` })).toBeVisible()
  await expect(rows(page)).toHaveCount(3)
  await expect(rows(page).nth(0)).toContainText('Renamed · Someone')
  await expect(rows(page).nth(0)).toContainText(`${title} renamed`)
  await expect(rows(page).nth(2)).toContainText('Saved automatically')

  // The oldest: the first words alone, under the first title.
  await rows(page).nth(2).click()
  const preview = panel(page).getByTestId('version-preview')
  await expect(preview.getByTestId('version-title')).toHaveText(title)
  const content = preview.getByTestId('version-content').locator('.ProseMirror')
  await expect(content).toHaveText('The first words')
  await expect(content).toHaveAttribute('contenteditable', 'false')
  if (isMobile) {
    // On a phone the version takes the list's place, and the way back is a button.
    await expect(rows(page).first()).toBeHidden()
    await panel(page).getByRole('button', { name: 'Back to the versions' }).click()
    await expect(rows(page).nth(2)).toBeFocused()
  }

  // Closed: the focus is back on the button, and the page is as it was.
  await closePanel(page)
  await expect(open).toBeFocused()
  await expect(editorBody(page)).toHaveText('What the page says now')
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue(title)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
})

test('a version says who wrote it, and shows what changed since the one before it', async ({
  page,
  isMobile,
}, testInfo) => {
  const title = unique(testInfo, 'Changes')
  const pageId = await newPage(page, title)
  const toNowhere = (text: string, digit: number) => ({
    text,
    mark: { type: 'link', attrs: { href: `/p/0a1b2c3d-0000-7000-8000-00000000000${digit}` } },
  })
  const stayed: Words[] = [
    { text: 'Crossed out by hand', mark: { type: 'strike' } },
    toNowhere('Stayed', 1),
  ]
  const read = await answerVersions(page, pageId, title, {
    first: ['The first words', 'A line that went', ...stayed, toNowhere('Gone', 2)],
    later: ['The first good words', 'A line that came later on', ...stayed, toNowhere('New', 3)],
  })
  await page.getByRole('button', { name: 'Page history' }).click()
  await expect(rows(page).nth(1)).toContainText('Edits by Someone and Robin')
  await rows(page).nth(1).click()

  const content = panel(page).getByTestId('version-content').locator('.ProseMirror')
  await expect(content).toContainText('The first good words')
  await expect(panel(page).getByTestId('selected-authors')).toHaveText('Edits by Someone and Robin')
  // Off until it is asked for, and the version before is not read until then.
  const changes = panel(page).getByRole('switch', { name: 'Show changes' })
  await expect(changes).not.toBeChecked()
  await expect(content.locator('ins, del')).toHaveCount(0)
  expect(read).toHaveLength(1)

  await changes.press('Space')
  await expect(content.locator('ins').first()).toContainText('good')
  await expect(content.locator('del').first()).toContainText('went')
  // Marked by a line, and not by a colour alone.
  await expect(content.locator('ins').first()).toHaveCSS('text-decoration-line', 'underline')
  await expect(content.locator('del').first()).toHaveCSS('text-decoration-line', 'line-through')
  // Only what was removed has a line through it: not a link to a page that is gone, and what someone crossed out
  // themselves has another one. Such a link that came or went keeps the line of its mark.
  const line = 'text-decoration-line'
  const link = (text: string) => content.locator('[data-broken-link]').filter({ hasText: text })
  await expect(content.locator('s')).toHaveCSS('text-decoration-style', 'dotted')
  await expect(link('Stayed')).toHaveCSS(line, 'none')
  await expect(content.locator('del').filter({ hasText: 'Gone' })).toHaveCSS(line, 'line-through')
  await expect(content.locator('ins').filter({ hasText: 'New' })).toHaveCSS(line, 'underline')
  for (const inside of await content.locator('ins [data-broken-link]').all())
    await expect(inside).toHaveCSS(line, 'none')
  await expect(panel(page).getByTestId('changes-note')).toContainText('Compared with the version')
  await expect(changes).toBeFocused()
  expect(read).toHaveLength(2)

  await changes.press('Space')
  await expect(content.locator('ins, del')).toHaveCount(0)
  await expect(content).toContainText('A line that came later on')
  await expect(content).not.toContainText('went')
  await expect(link('Stayed')).toHaveCSS(line, 'line-through')

  // The oldest version, with the switch on: nothing to compare it with, and it says so.
  await changes.press('Space')
  await expect(content.locator('ins').first()).toBeVisible()
  if (isMobile) await panel(page).getByRole('button', { name: 'Back to the versions' }).click()
  await rows(page).nth(2).click()
  await expect(panel(page).getByTestId('changes-oldest')).toBeVisible()
  await expect(content).toContainText('A line that went')
  await expect(content.locator('ins, del')).toHaveCount(0)
  await closePanel(page)
})

test('what happened to a page outside its text is in its history: a tick, a due date, a tag and a move', async ({
  page,
}, testInfo) => {
  const [title, parent] = [unique(testInfo, 'Active'), unique(testInfo, 'Garden')]
  await page.goto('/')
  const parentId = await pageIdOf(await createPageNamed(page, parent, 'folder'))
  const pageId = await newPage(page, title)
  // Changed over the API, as the app does it; the history below is the server's own.
  const headers = await csrf(page)
  const send = async (method: string, path: string, data: object) => {
    const response = await page.request.fetch(`/api/pages/${pageId}/${path}`, {
      method,
      headers,
      data,
    })
    expect(response.ok(), path).toBe(true)
  }
  await send('PATCH', 'todo', { isTodo: true, dueAt: '2027-03-01T09:30:00Z' })
  await send('PATCH', 'todo', { completed: true })
  await send('POST', 'tags', { add: ['history'], remove: [] })
  await send('POST', 'move', { parentId })

  await page.getByRole('button', { name: 'Page history' }).click()
  const lines = panel(page).getByTestId('activity-row')
  await expect(lines).toHaveCount(5)
  await expect(lines.nth(0)).toContainText(`moved it from the top level to “${parent}”`)
  await expect(lines.nth(1)).toContainText('added the tag “history”')
  await expect(lines.nth(2)).toContainText('ticked it off')
  await expect(lines.nth(3)).toContainText('set the due date to Mar 1, 2027')
  await expect(lines.nth(4)).toContainText('made it a to-do')
  await closePanel(page)
})

test('a version is restored after a confirmation: the panel closes and a notice says where the page as it was went', async ({
  page,
}, testInfo) => {
  const title = unique(testInfo, 'Restore')
  const pageId = await newPage(page, title)
  await answerVersions(page, pageId, title)
  let asked: Record<string, unknown> | null = null
  await page.route(
    (url) =>
      url.pathname.endsWith('/restore') &&
      url.pathname.startsWith(`/api/pages/${pageId}/versions/`),
    async (route) => {
      asked = route.request().postDataJSON() as Record<string, unknown>
      await route.fulfill({
        json: { beforeVersionId: 'b', restoreVersionId: 'r', title, version: 1 },
      })
    },
  )
  const open = page.getByRole('button', { name: 'Page history' })
  await open.click()
  await rows(page).nth(2).click()
  await panel(page).getByRole('button', { name: 'Restore this version' }).click()
  const confirm = panel(page).getByTestId('restore-confirm')
  await expect(confirm.getByRole('heading', { name: 'Restore this version?' })).toBeFocused()

  await confirm.getByRole('button', { name: 'Restore', exact: true }).click()

  await expect(panel(page)).toBeHidden()
  await expect(open).toBeFocused()
  // The toast itself, not the copy a screen reader is given.
  await expect(
    page
      .getByRole('region', { name: /^Notifications/ })
      .getByText(`“${title}” is back as it was then.`),
  ).toBeVisible()
  expect(asked).toMatchObject({
    expectedContent: expect.any(String),
    expectedVersion: expect.any(Number),
  })
})

test('a real version is restored, and so is the page as it was before it', async ({
  page,
  isMobile,
}, testInfo) => {
  test.skip(
    isMobile || testInfo.project.name !== 'desktop',
    'one real journey: it waits for a real capture',
  )
  // The capture keeps its own pace here: two idle minutes, then a round every thirty seconds.
  test.setTimeout(330_000)
  const title = unique(testInfo, 'Real restore')
  const pageId = await newPage(page, title)
  await editorBody(page).click()
  await page.keyboard.type('The words of then')

  await expect
    .poll(
      async () => {
        const list = (await (await page.request.get(`/api/pages/${pageId}/versions`)).json()) as {
          versions: unknown[]
          state: string
        }
        return list.state === 'ready' ? list.versions.length : 0
      },
      { timeout: 240_000, intervals: [5_000] },
    )
    .toBeGreaterThan(0)
  await editorBody(page).press('End')
  await page.keyboard.type(', and the words of now')
  await expect(editorBody(page)).toHaveText('The words of then, and the words of now')
  // Stored before the history is read: otherwise its content mark is already out of date, and the restore says so.
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-unsent', 'false')

  const open = page.getByRole('button', { name: 'Page history' })
  await open.click()
  await expect(rows(page)).toHaveCount(1)
  await rows(page).first().click()
  await expect(panel(page).getByTestId('version-content').locator('.ProseMirror')).toHaveText(
    'The words of then',
  )
  await panel(page).getByRole('button', { name: 'Restore this version' }).click()
  await panel(page)
    .getByTestId('restore-confirm')
    .getByRole('button', { name: 'Restore', exact: true })
    .click()

  // The content comes back through sync; the page as it was is kept, for a day, and can be restored in turn.
  await expect(panel(page)).toBeHidden()
  await expect(editorBody(page)).toHaveText('The words of then')
  await open.click()
  await expect(rows(page)).toHaveCount(3)
  await expect(rows(page).nth(0)).toContainText('Restored')
  await expect(rows(page).nth(1)).toContainText('Before a restore')
  await expect(rows(page).nth(1)).toContainText('Kept at least until')
  await rows(page).nth(1).click()
  await expect(panel(page).getByTestId('version-content').locator('.ProseMirror')).toHaveText(
    'The words of then, and the words of now',
  )
  await panel(page).getByRole('button', { name: 'Restore this version' }).click()
  await panel(page)
    .getByTestId('restore-confirm')
    .getByRole('button', { name: 'Restore', exact: true })
    .click()

  await expect(panel(page)).toBeHidden()
  await expect(editorBody(page)).toHaveText('The words of then, and the words of now')
})

test('a page without versions says so, and the history closes when another page is opened', async ({
  page,
  isMobile,
}, testInfo) => {
  const otherId = await newPage(page, unique(testInfo, 'Other page'))
  // Made from inside the app, so that the browser's back button goes to the other page and the page view stays.
  const pageId = await pageIdOf(await createPageNamed(page, unique(testInfo, 'Without history')))
  await backToPage(page)
  await expect(editorBody(page)).toHaveAttribute('contenteditable', 'true')
  // Answered here: the e2e server keeps a version of a new page (its naming) within seconds, so a real page is not
  // without versions for long enough to look at.
  await page.route(
    (url) => url.pathname === `/api/pages/${pageId}/versions`,
    (route) =>
      route.fulfill({
        json: {
          versions: [],
          activity: [],
          order: [],
          next: null,
          state: 'ready',
          failure: null,
          pageContent: '0.0',
        },
      }),
  )

  await page.getByRole('button', { name: 'Page history' }).click()
  await expect(panel(page).getByTestId('history-empty')).toHaveText(
    'No versions yet. A version is kept a few minutes after the page changes.',
  )
  await page.keyboard.press('Escape')
  await expect(panel(page)).toBeHidden()

  await page.getByRole('button', { name: 'Page history' }).click()
  await expect(panel(page)).toBeVisible()
  // Back to the other page, as the browser's back button does. On a phone the list is between them.
  await page.goBack()
  await expect(page).toHaveURL(isMobile ? '/' : new RegExp(`/p/${otherId}$`))
  await expect(panel(page)).toBeHidden()
})
