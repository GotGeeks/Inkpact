import type { BrowserContextOptions } from '@playwright/test'
import { SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { newPage, openClient, typeText, type Client } from './syncClients'

/**
 * The spike's browser scenarios (1, 2, 4 and 5 of docs/spike-findings.md), against the real server and the real editor:
 * two browsers of the same person edit one page; one loses its connection in different ways; they must always end with
 * the same page that has every character in it.
 */

const unique = (project: string, name: string) => `${name}-${project}-${Date.now().toString(36)}`

/** True when every character of `part` appears in `whole`, in order. */
function isSubsequence(part: string, whole: string) {
  let i = 0
  for (const char of whole) if (char === part[i]) i++
  return i === part.length
}

/**
 * Both editors have the same text, with every typed piece in it in order, and exactly one paragraph: two clients typing
 * into a new page used to make a paragraph each (run 0.3), which the first paragraph made at page creation prevents.
 */
async function expectConverged(a: Client, b: Client, pieces: string[], timeout = 15_000) {
  const total = pieces.join('').length
  await expect
    .poll(
      async () => {
        const [textA, textB] = [await a.editor.innerText(), await b.editor.innerText()]
        const paragraphs = [
          await a.editor.locator('p').count(),
          await b.editor.locator('p').count(),
        ]
        const converged =
          textA === textB &&
          textA.length === total &&
          paragraphs[0] === 1 &&
          paragraphs[1] === 1 &&
          pieces.every((piece) => isSubsequence(piece, textA))
        return converged
          ? 'converged'
          : `A=${JSON.stringify(textA)} B=${JSON.stringify(textB)} p=${paragraphs}`
      },
      { timeout, message: `both editors should converge on all of: ${pieces.join(' | ')}` },
    )
    .toBe('converged')
}

test('two browsers typing at the same time converge with nothing lost, in one paragraph', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const id = await newPage(page, unique(testInfo.project.name, 'Concurrent'))
  const [a, b] = [
    await openClient(browser, testInfo, baseURL, id),
    await openClient(browser, testInfo, baseURL, id),
  ]

  await Promise.all([
    typeText(a, 'alpha-alpha-alpha-alpha'),
    typeText(b, 'BRAVO-BRAVO-BRAVO-BRAVO'),
  ])

  const pieces = ['alpha-alpha-alpha-alpha', 'BRAVO-BRAVO-BRAVO-BRAVO']
  await expectConverged(a, b, pieces)

  // A third browser gets the same text from the server alone.
  const fresh = await openClient(browser, testInfo, baseURL, id)
  await expectConverged(a, fresh, pieces)
  for (const client of [a, b, fresh]) await client.context.close()
})

test('a browser that goes offline merges its edits when it comes back', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const id = await newPage(page, unique(testInfo.project.name, 'Offline'))
  const [a, b] = [
    await openClient(browser, testInfo, baseURL, id),
    await openClient(browser, testInfo, baseURL, id),
  ]
  await typeText(a, 'base')
  await expect(b.editor).toContainText('base')

  a.setOffline(true)
  await expect(a.status).toHaveAttribute('data-state', 'offline')
  await typeText(a, ' offline-A')
  await typeText(b, ' online-B')
  // The other side must not see the offline edit yet.
  await expect(b.editor).not.toContainText('offline-A')

  a.setOffline(false)

  await expectConverged(a, b, ['base', ' offline-A', ' online-B'])
  for (const client of [a, b]) await client.context.close()
})

test('a connection that dies silently (Wi-Fi lost on a phone) is noticed, and its edits merge after reconnecting', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const id = await newPage(page, unique(testInfo.project.name, 'Silent'))
  const [a, b] = [
    await openClient(browser, testInfo, baseURL, id),
    await openClient(browser, testInfo, baseURL, id),
  ]
  await typeText(a, 'base')
  await expect(b.editor).toContainText('base')

  // Nothing passes any more, but the browser is not told: the socket still looks open.
  a.blackhole()
  await typeText(a, ' typed-on-phone')
  await typeText(b, ' typed-on-laptop')
  await expect(b.editor).not.toContainText('typed-on-phone')

  // The client has to notice by itself, reconnect, and send what the server is missing.
  await expectConverged(a, b, ['base', ' typed-on-phone', ' typed-on-laptop'], 40_000)
  for (const client of [a, b]) await client.context.close()
})

test('the browser going offline and online drops the connection at once and reconnects without waiting', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const id = await newPage(page, unique(testInfo.project.name, 'Events'))
  const [a, b] = [
    await openClient(browser, testInfo, baseURL, id),
    await openClient(browser, testInfo, baseURL, id),
  ]
  await typeText(a, 'base')
  await expect(b.editor).toContainText('base')

  // The browser's offline mode fires the page's offline and online events; the socket is left alone.
  await a.context.setOffline(true)
  await expect(a.status).toHaveAttribute('data-state', 'offline', { timeout: 2_000 })
  await typeText(a, ' while-offline')
  await typeText(b, ' meanwhile')

  await a.context.setOffline(false)
  await expect(a.status).toHaveAttribute('data-state', 'live', { timeout: 3_000 })
  await expectConverged(a, b, ['base', ' while-offline', ' meanwhile'], 5_000)
  for (const client of [a, b]) await client.context.close()
})

test('a page is not shown empty where WebSockets are blocked, and comes once they are not', async ({
  page,
  browser,
  baseURL,
}, testInfo) => {
  const title = unique(testInfo.project.name, 'Blocked socket')
  const id = await newPage(page, title)
  await page.getByTestId('editor').locator('.ProseMirror').click()
  await page.keyboard.type('It is here')
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-unsent', 'false')

  // Another browser of the same person, that never had the page: everything but the socket works, as behind such a proxy.
  const context = await browser.newContext({
    ...(testInfo.project.use as BrowserContextOptions),
    baseURL,
  })
  const other = await context.newPage()
  let blocked = true
  await other.routeWebSocket(/\/api\/sync(?:\?.*)?$/, (route) => {
    if (blocked) void route.close()
    else route.connectToServer()
  })
  await other.goto(`/p/${id}`)

  const status = other.getByTestId('sync-status')
  const editor = other.getByTestId('editor').locator('.ProseMirror')
  await expect(other.getByTestId('page-not-loaded')).toContainText('has not been loaded')
  await expect(editor).toBeHidden()
  await expect(other.getByRole('textbox', { name: 'Title' })).toHaveValue(title)
  await expect(status).toHaveText('Offline · not loaded')

  blocked = false
  await expect(editor).toHaveText('It is here', { timeout: 30_000 })
  await expect(other.getByTestId('page-not-loaded')).toBeHidden()
  await expect(status).toHaveAttribute('data-local', 'saved')
  await context.close()
})

test.describe('with an account of its own', () => {
  // The tests above, side by side, come close to the connections that one person may have open (Sync:MaxConnectionsPerUser).
  const account = { storageState: SOLO_STATE_FILE }
  test.use(account)

  test('text typed into a block that somebody without a connection made a heading ends up in the heading', async ({
    page,
    browser,
    baseURL,
  }, testInfo) => {
    const id = await newPage(page, unique(testInfo.project.name, 'Unseen'))
    const typist = await openClient(browser, testInfo, baseURL, id, account)
    const changer = await openClient(browser, testInfo, baseURL, id, account)
    // Two lines: what the last block of a page is made into leaves its old paragraph behind, with what was typed in it.
    await typeText(typist, 'Shopping')
    await typist.page.keyboard.press('Enter')
    await typist.page.keyboard.type('Milk', { delay: 15 })
    await expect(changer.editor.locator('p')).toHaveText(['Shopping', 'Milk'])

    /**
     * Types at one end of the first line. Again when it came elsewhere: a caret that is at the start of the page within 200 ms
     * of the focus, ProseMirror takes for the browser's and puts back where the click was. A person is never that quick.
     */
    const typeInFirstLine = async (client: Client, key: 'Home' | 'End', text: string) => {
      const [first, rest] = [text.slice(0, 1), text.slice(1)]
      const line = client.editor.locator('p').first()
      await expect(async () => {
        await line.click()
        await client.page.keyboard.press(key)
        await client.page.waitForTimeout(100)
        await client.page.keyboard.type(first)
        const found = (await line.textContent())?.replaceAll('\u00a0', ' ')
        if (found === (key === 'Home' ? `${first}Shopping` : `Shopping${first}`)) return
        await client.page.keyboard.press('Backspace')
        throw new Error(`The caret was not at the ${key} of the line: ${found}`)
      }).toPass({ timeout: 10_000 })
      await client.page.keyboard.type(rest, { delay: 15 })
    }

    changer.setOffline(true)
    await expect(changer.status).toHaveAttribute('data-state', 'offline')
    await typeInFirstLine(changer, 'Home', '# ')
    await expect(changer.editor.locator('h1')).toHaveText('Shopping')

    await typeInFirstLine(typist, 'End', ' for the whole weekend')
    await expect(typist.editor).toContainText('weekend')
    await expect(typist.status).toHaveAttribute('data-unsent', 'false')

    changer.setOffline(false)
    for (const { editor } of [changer, typist]) {
      await expect(editor.locator('h1')).toHaveText('Shopping for the whole weekend', {
        timeout: 30_000,
      })
      await expect(editor.locator('p')).toHaveText(['Milk'])
    }
    for (const client of [typist, changer]) await client.context.close()
  })
  test('the caret stays in a line that somebody else makes a heading', async ({
    page,
    browser,
    baseURL,
  }, testInfo) => {
    const id = await newPage(page, unique(testInfo.project.name, 'Caret'))
    const typist = await openClient(browser, testInfo, baseURL, id, account)
    const changer = await openClient(browser, testInfo, baseURL, id, account)
    await typeText(typist, 'Milk')
    await typist.page.keyboard.press('Enter')
    await typist.page.keyboard.type('Shopping', { delay: 15 })
    await typist.page.keyboard.press('Enter')
    await typist.page.keyboard.type('Eggs', { delay: 15 })
    await expect(changer.editor.locator('p')).toHaveText(['Milk', 'Shopping', 'Eggs'])

    // The caret in the second line, where a click puts it: at the end of a short line.
    await typist.editor.locator('p').nth(1).click()
    await typist.page.keyboard.type(' for', { delay: 15 })
    await expect(changer.editor.locator('p').nth(1)).toHaveText('Shopping for')

    await changer.editor.locator('p').nth(1).click()
    await changer.page.keyboard.press('Home')
    await changer.page.keyboard.type('# ', { delay: 50 })
    await expect(typist.editor.locator('h1')).toHaveText('Shopping for')

    // Typing goes on without another click.
    await typist.page.keyboard.type(' Sunday', { delay: 15 })
    for (const { editor } of [typist, changer]) {
      await expect(editor.locator('h1')).toHaveText('Shopping for Sunday')
      await expect(editor.locator('p')).toHaveText(['Milk', 'Eggs'])
    }
    for (const client of [typist, changer]) await client.context.close()
  })
})
