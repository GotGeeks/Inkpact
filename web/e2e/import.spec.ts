import { Buffer } from 'node:buffer'
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './fixtures'
import { backToPage, caretToStart, chooseLanguage, openSidebar, rowFor } from './helpers'
import { importJex, openImportPage } from './importHelpers'
import { generateJex, generateLargeJex, generateLinkedJex, NOTEBOOK_ICON } from './jex'

const editorBody = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')

const unique = (project: string) => `${project}-${Date.now().toString(36)}`

const countOf = (page: Page, kind: string) => page.getByTestId(`import-count-${kind}`)

function reportRow(page: Page, title: string): Locator {
  return page.getByTestId('import-report').getByRole('listitem').filter({ hasText: title }).first()
}

/** The image has been loaded from the server and drawn: the address, the session and the policy all let it through. */
async function expectShown(image: Locator) {
  await expect(image).toHaveAttribute('src', /^\/api\/attachments\/[0-9a-f-]{36}$/)
  await expect
    .poll(() =>
      image.evaluate((element: HTMLImageElement) => element.complete && element.naturalWidth),
    )
    .toBe(1)
}

test('a Joplin export is imported and reported, and its notes open with their picture and file', async ({
  page,
}, testInfo) => {
  const jex = generateJex(unique(testInfo.project.name))
  await openImportPage(page)

  await importJex(page, jex)

  await expect(page.getByTestId('import-result')).toHaveText(
    'The import has finished, with some things to look at',
  )
  await expect(countOf(page, 'notebooks')).toContainText('2')
  await expect(countOf(page, 'notes')).toContainText('3')
  await expect(countOf(page, 'todos')).toContainText('1')
  await expect(countOf(page, 'tags')).toContainText('1')
  await expect(countOf(page, 'images')).toContainText('1')
  await expect(countOf(page, 'files')).toContainText('1')

  // What did not come across as it was, with the reason in words.
  const clipping = reportRow(page, jex.titles.clipping)
  await expect(clipping).toContainText('Imported, with changes')
  await expect(clipping).toContainText('The “svg” element was removed, with what was inside it.')
  const secret = reportRow(page, jex.titles.secret)
  await expect(secret).toContainText('Skipped')
  await expect(secret).toContainText('It is encrypted in the export, so it was skipped.')
  // An item that came across whole is not in the report; a skipped one has no page to link to.
  await expect(reportRow(page, jex.titles.pictures)).toHaveCount(0)
  await expect(secret.getByRole('link')).toHaveCount(0)

  // Nothing runs off the side of a phone.
  await expect
    .poll(() =>
      page.evaluate(() => {
        const main = document.querySelector('main')!
        return main.scrollWidth - main.clientWidth
      }),
    )
    .toBeLessThanOrEqual(0)

  // The sidebar has heard of the pages the server made.
  await openSidebar(page)
  await expect(rowFor(page, jex.titles.notebook)).toBeVisible()
  // With the icon the notebook had in Joplin (issue 54).
  await expect(rowFor(page, jex.titles.notebook).getByTestId('page-icon')).toHaveText(NOTEBOOK_ICON)
  await backToPage(page)

  // The clipping links to its page, and what is in it is there, without the picture that did not come across.
  await expect(clipping.getByRole('link', { name: jex.titles.clipping })).toBeVisible()
  await page.getByTestId('import-report').getByRole('link').first().click()
  await expect(page).toHaveURL(/\/p\//)
  await expect(editorBody(page)).toContainText('Hello')
  await expect(editorBody(page)).not.toContainText('circle')
})

test('an imported notebook is a folder with its sub-notebook and its notes, and a note opens', async ({
  page,
}, testInfo) => {
  const jex = generateJex(unique(testInfo.project.name))
  await openImportPage(page)
  await importJex(page, jex)

  await openSidebar(page)
  const notebook = rowFor(page, jex.titles.notebook)
  await notebook.click()
  await expect(notebook).toHaveAttribute('aria-expanded', 'true')
  await expect(notebook).toHaveAttribute('aria-selected', 'true')

  // Sub-notebooks first, then notes. A folder has no page: the import stays on the screen.
  const inside = page.locator('[role="treeitem"][aria-level="2"]')
  await expect(
    inside
      .filter({ hasText: jex.titles.subNotebook })
      .or(inside.filter({ hasText: jex.titles.pictures })),
  ).toContainText([jex.titles.subNotebook, jex.titles.pictures])
  await backToPage(page)
  await expect(page).toHaveURL(/\/import/)

  await openSidebar(page)
  await rowFor(page, jex.titles.pictures).click()
  await expect(editorBody(page)).toContainText('Rent and bold words.')
})

test('the pictures page has its image and its file', async ({ page }, testInfo) => {
  const jex = generateJex(unique(testInfo.project.name))
  await openImportPage(page)
  await importJex(page, jex)

  // The page is in the tree, one notebook down; the report does not list it because it came across whole.
  await openSidebar(page)
  const notebook = rowFor(page, jex.titles.notebook)
  await notebook.getByRole('button', { name: `Expand ${jex.titles.notebook}` }).click()
  await rowFor(page, jex.titles.pictures).click()

  await expect(editorBody(page)).toContainText('Rent and bold words.')
  await expectShown(editorBody(page).locator('img[data-attachment-id]'))
  const file = editorBody(page).locator('a[data-attachment-id]')
  await expect(file).toContainText('manual.pdf')
})

test('the same export again changes nothing, and the address still shows how an import went', async ({
  page,
}, testInfo) => {
  const jex = generateJex(unique(testInfo.project.name))
  await openImportPage(page)
  await importJex(page, jex)
  await expect(countOf(page, 'notes')).toContainText('3')

  await page.getByRole('button', { name: 'Import another file' }).click()
  await expect(page).toHaveURL(/\/import\/joplin$/)
  await importJex(page, jex)

  await expect(countOf(page, 'notebooks')).toContainText('0')
  await expect(countOf(page, 'notes')).toContainText('0')
  await expect(page.getByTestId('import-left')).toContainText('already imported earlier')

  // A reload, or a link to this address, shows the same import again.
  await page.reload()
  await expect(page.getByTestId('import-result')).toBeVisible()
  await expect(page.getByTestId('import-left')).toContainText('already imported earlier')
})

test('the import page is in Dutch for someone who chose Dutch', async ({ page }, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'the language is the same on every device')
  const jex = generateJex(unique(testInfo.project.name))
  await page.goto('/')
  await chooseLanguage(page, 'Nederlands')

  await page.goto('/settings/workspace')
  await page.getByRole('button', { name: 'Importeren uit Joplin', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Importeren uit Joplin' })).toBeVisible()
  await importJex(page, jex)

  await expect(page.getByTestId('import-result')).toHaveText(
    'De import is klaar, met een paar dingen om te bekijken',
  )
  await expect(countOf(page, 'notebooks')).toContainText('Notitieboeken')
  await expect(reportRow(page, jex.titles.clipping)).toContainText('Geïmporteerd, met wijzigingen')
  await expect(reportRow(page, jex.titles.secret)).toContainText('Overgeslagen')
})

test('a file that is not a Joplin export is refused with a message', async ({ page }, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'the message is the same on every device')
  // As long as the tries below may take: the test's usual 30 seconds ended them early while other imports ran.
  test.setTimeout(150_000)
  await openImportPage(page)

  // Another device's import may be running in the shared workspace: then the answer is that one, and this tries again.
  await expect(async () => {
    await page.getByTestId('import-file').setInputFiles({
      name: 'notes.jex',
      mimeType: 'application/octet-stream',
      buffer: Buffer.from('this is not a tar file, only some text. '.repeat(40)),
    })
    await expect(page.getByTestId('import-error')).toContainText('That is not a Joplin export.', {
      timeout: 3_000,
    })
  }).toPass({ timeout: 120_000, intervals: [1_000, 2_000, 4_000] })
  await expect(page.getByTestId('import-choose')).toBeVisible()
})

test('a link between two imported notes opens the other note, and back', async ({
  page,
}, testInfo) => {
  const jex = generateLinkedJex(unique(testInfo.project.name))
  await openImportPage(page)
  await importJex(page, jex)
  // Both notes are in the export, so nothing about their links needs a line in the report.
  await expect(page.getByTestId('import-report')).toHaveCount(0)

  await openSidebar(page)
  await rowFor(page, jex.titles.notebook)
    .getByRole('button', { name: `Expand ${jex.titles.notebook}` })
    .click()
  await rowFor(page, jex.titles.first).click()
  await expect(editorBody(page)).toContainText('Start of the trail.')

  // A click places the cursor in the link, as in any text; the menu under it opens the page.
  const start = page.url()
  await editorBody(page).getByRole('link', { name: 'Go to the destination' }).click()
  await expect(page.getByTestId('link-open')).toHaveText('Open page')
  expect(page.url()).toBe(start)
  await page.getByTestId('link-open').click()
  await expect(editorBody(page)).toContainText('Destination page text.')
  await expect(page).toHaveURL(/\/p\/[0-9a-f-]{36}$/)
  expect(page.url()).not.toBe(start)

  await editorBody(page).getByRole('link', { name: 'Back to the start' }).click()
  await page.getByTestId('link-open').click()
  await expect(editorBody(page)).toContainText('Start of the trail.')
  // One tab: opening a page did not open another.
  expect(page.context().pages()).toHaveLength(1)
})

test('a note of about 6 MB imports as content, opens with a notice, and stays in step with the server', async ({
  page,
}, testInfo) => {
  // A phone adds a minute of upload for nothing more: the page, the notice and the sync are the same.
  test.skip(testInfo.project.name !== 'desktop', 'checked on the desktop')
  test.setTimeout(240_000)
  const jex = generateLargeJex(unique(testInfo.project.name), 6_000_000)
  await openImportPage(page)
  await importJex(page, jex)
  // Content, not a file: nothing in the report says it was stored as one.
  await expect(page.getByTestId('import-report')).toHaveCount(0)

  await openSidebar(page)
  await rowFor(page, jex.titles.notebook)
    .getByRole('button', { name: `Expand ${jex.titles.notebook}` })
    .click()
  await rowFor(page, jex.titles.note).click()

  await expect(page.getByTestId('large-page')).toContainText('This page is large', {
    timeout: 60_000,
  })
  await expect(editorBody(page)).toContainText(jex.firstLine, { timeout: 60_000 })
  const status = page.getByTestId('sync-status')
  await expect(status).toHaveAttribute('data-state', 'live')

  // Not dropped and reconnecting: the connection stays live for a while, and a small edit reaches the server.
  await page.waitForTimeout(20_000)
  await expect(status).toHaveAttribute('data-state', 'live')
  await editorBody(page).click()
  await caretToStart(page, editorBody(page))
  await page.keyboard.type('Saved: ')
  // At its place before the reload, so that when it is missing after it, it was really lost.
  await expect(editorBody(page)).toContainText('Saved: Line 0')
  await expect(status).toHaveAttribute('data-state', 'live')
  await page.waitForTimeout(2_000)
  await page.reload()
  await expect(editorBody(page)).toContainText('Saved: Line 0', { timeout: 60_000 })
})

test('a note of about 4.5 MB that changes in Joplin is replaced as content, not turned into a file, and opens with the new text', async ({
  page,
}, testInfo) => {
  test.skip(testInfo.project.name !== 'desktop', 'checked on the desktop')
  test.setTimeout(420_000)
  const label = unique(testInfo.project.name)
  const first = generateLargeJex(label, 4_500_000, label)
  const changed = generateLargeJex(label, 4_500_000, label, 'Changed. ')
  await openImportPage(page)
  await importJex(page, first)

  // The page is large: its update is about 5.5 MB, so the old and new content together (10.5 MiB) are more than a client is
  // sent for a page (8 MiB, before run 1.22 this became a file). The import compacts the page at once.
  await openImportPage(page)
  await importJex(page, changed)

  await expect(page.getByTestId('import-left')).toContainText(
    '1 item changed in Joplin and was brought up to date here.',
  )
  await expect(page.getByTestId('import-report')).toHaveCount(0)
  await openSidebar(page)
  await rowFor(page, changed.titles.notebook)
    .getByRole('button', { name: `Expand ${changed.titles.notebook}` })
    .click()
  await rowFor(page, changed.titles.note).click()
  await expect(editorBody(page)).toContainText(changed.firstLine, { timeout: 60_000 })
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
})
