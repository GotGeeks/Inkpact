import type { Page } from '@playwright/test'
import { expect, test } from './fixtures'
import { createPageNamed, pageIdOf } from './helpers'
import { openSyncSocket, sendFrame, socketLog } from './syncSocket'

const SUBSCRIBE = 0
const UPDATE = 2
const SYNC = 3
const AWARENESS = 4
const PING = 5
const TREE_CHANGED = 9
const LISTS_CHANGED = 10
const EMPTY_UPDATE = [0, 0]

/**
 * What a tab's own socket got about its pages: without who is on the page, as the app has the page open too and says so (run
 * 2.7), and without the changes of the page tree, which the other tests make all the time.
 */
const framesOf = async (tab: Page, name: string) =>
  (await socketLog(tab, name)).frames.filter(
    ({ type }) => type !== AWARENESS && type !== TREE_CHANGED && type !== LISTS_CHANGED,
  )

// The app's own client is tested in sync-client.spec.ts. This one writes the frames by hand and checks what only a real
// browser can: that the strict policy lets the app open its own socket (connect-src 'self' must cover ws: and wss:, which
// older WebKit did not), that the session cookie goes along, and that two tabs see each other's updates.
test('the app opens its own sync socket under the strict policy, and two tabs see each other', async ({
  page,
  context,
}, testInfo) => {
  await page.goto('/')
  const pageId = await pageIdOf(
    await createPageNamed(page, `Sync-${testInfo.project.name}-${Date.now().toString(36)}`),
  )
  const other = await context.newPage()
  await other.goto('/')

  const opened = await openSyncSocket(page, 'a')
  expect(opened).toMatchObject({ open: true, closed: null })
  await openSyncSocket(other, 'b')

  await sendFrame(page, 'a', SUBSCRIBE, pageId)
  await sendFrame(other, 'b', SUBSCRIBE, pageId)
  for (const [tab, name] of [
    [page, 'a'],
    [other, 'b'],
  ] as const) {
    await expect
      .poll(async () => (await framesOf(tab, name)).map((frame) => frame.type))
      .toEqual([SYNC])
  }

  // The update of an empty Yjs document: the hub relays any bytes, but this page stays in the workspace, and bytes Yjs
  // cannot decode would make every later compaction and export of it log an error.
  await sendFrame(page, 'a', UPDATE, pageId, EMPTY_UPDATE)

  await expect
    .poll(async () => (await framesOf(other, 'b')).at(-1))
    .toEqual({ type: UPDATE, pageId, bytes: EMPTY_UPDATE })
  // The sender does not get its own update back.
  await sendFrame(page, 'a', PING)
  await expect.poll(async () => (await socketLog(page, 'a')).pongs).toBe(1)
  expect((await framesOf(page, 'a')).map((frame) => frame.type)).toEqual([SYNC])
  await other.close()
})

test('a page that is not there is refused on the socket, not by closing it', async ({ page }) => {
  await page.goto('/')
  await openSyncSocket(page, 'a')

  await sendFrame(page, 'a', SUBSCRIBE, '00000000-0000-0000-0000-000000000000')

  await expect.poll(async () => (await framesOf(page, 'a')).map((frame) => frame.type)).toEqual([7])
  expect((await socketLog(page, 'a')).closed).toBeNull()
})
