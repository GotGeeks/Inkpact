import type { Browser, Page } from '@playwright/test'
import { SIGNED_OUT } from '../e2e/credentials'
import { expect, test } from '../e2e/fixtures'
import { csrf, expectHome, inviteThroughApi } from '../e2e/helpers'
import { drawn, keep } from './picture'
import {
  EDITOR,
  FJORD_SVG,
  FRIEND,
  MANUAL_PDF,
  NOTE_ICONS,
  OWNER,
  PACKING,
  RECIPE,
  SETUP_CODE,
  TRIP,
  WORKSPACE,
  sampleJex,
} from './sample'
import { EDITOR_STATE, OWNER_STATE, keepSample } from './state'
import { allKept } from './versions'

/**
 * Fills an empty server with the sample: the owner's account, the notes (through the import from Joplin), a second person who
 * edits, a friend with one shared page, a share link, an open invite, and a page with a few versions.
 */
test('the sample', async ({ page, browser }) => {
  test.setTimeout(180_000)

  await test.step('the first account', async () => {
    await page.goto('/')
    await expect(page.getByRole('heading', { name: 'Welcome to Inkpact' })).toBeVisible()
    await page.getByLabel('Setup code').fill(SETUP_CODE)
    await page.getByLabel('Your name').fill(OWNER.name)
    await page.getByLabel('Email').fill(OWNER.email)
    await page.getByLabel('Password').fill(OWNER.password)
    await page.getByLabel('Name of your first workspace').fill(WORKSPACE)
    await page.getByLabel('Name of your first workspace').blur()
    await keep(browser, page, 'desktop-setup.webp')
    await page.getByRole('button', { name: 'Create account' }).click()
    await expectHome(page)
  })

  const workspaces = (await read(page, '/api/workspaces')) as { id: string }[]
  const workspaceId = workspaces[0]!.id

  const importId = await test.step('the notes', async () => {
    const jex = sampleJex({
      'fjord.png': await drawn(browser, FJORD_SVG),
      'boiler-manual.pdf': MANUAL_PDF,
    })
    const started = await page.request.post(
      `/api/workspaces/${workspaceId}/imports/joplin?name=notes.jex&copyTitle=${encodeURIComponent('{title} (Joplin)')}`,
      {
        headers: { ...(await csrf(page)), 'Content-Type': 'application/octet-stream' },
        data: jex,
      },
    )
    expect(started.ok(), await started.text()).toBe(true)
    const { id } = (await started.json()) as { id: string }
    await expect
      .poll(async () => ((await read(page, `/api/imports/${id}`)) as { state: string }).state, {
        timeout: 60_000,
      })
      .toBe('completed')
    return id
  })

  const listed = (await read(page, `/api/workspaces/${workspaceId}/pages`)) as
    { id: string; title: string }[] | { pages: { id: string; title: string }[] }
  const tree = Array.isArray(listed) ? listed : listed.pages
  const pages = Object.fromEntries(tree.map((item) => [item.title, item.id]))

  await test.step('icons, favorites and a page in the trash', async () => {
    for (const note of NOTE_ICONS)
      await send(page, 'PATCH', `/api/pages/${pages[note.title]}/icon`, { icon: note.icon })
    for (const title of [TRIP, 'Kitchen', RECIPE])
      await send(page, 'PUT', `/api/pages/${pages[title]}/favorite`)
    for (const title of ['Paint colours', 'Compost'])
      await send(page, 'POST', `/api/pages/${pages[title]}/trash`)
  })

  const editor = await test.step('someone who edits too', async () => {
    const person = await join(browser, page, workspaceId, EDITOR, 'editor')
    await person.context().storageState({ path: EDITOR_STATE })
    return person
  })

  const links = await test.step('a friend with one page, a link and an open invite', async () => {
    const friend = await join(browser, page, workspaceId, FRIEND, 'viewer')
    await friend.context().close()
    const members = (await read(page, `/api/workspaces/${workspaceId}/members`)) as {
      userId: string
      email: string
    }[]
    const { userId } = members.find((member) => member.email === FRIEND.email)!
    await send(page, 'DELETE', `/api/workspaces/${workspaceId}/members/${userId}`)
    await send(page, 'POST', `/api/pages/${pages[TRIP]}/shares`, {
      email: FRIEND.email,
      role: 'viewer',
    })
    // One in the list of the trip's dialog, and one that a guest opens.
    const linkTo = async (title: string) =>
      (await send(page, 'POST', `/api/pages/${pages[title]}/links`, {
        role: 'viewer',
        expiresAt: new Date(Date.now() + 30 * 86_400_000).toISOString(),
      })) as { url: string }
    await linkTo(TRIP)
    return {
      shareLink: `/s${new URL((await linkTo(RECIPE)).url).hash}`,
      inviteLink: await inviteThroughApi(page, workspaceId, 'lotte@example.com', 'editor'),
    }
  })

  await test.step('versions of a page, by two people', async () => {
    const packing = pages[PACKING]!
    await write(page, packing, 'Binoculars', 'Swimming things')
    await allKept(page, packing, 2)
    await write(editor, packing, 'Walking boots', 'Woolly hats, it is cold on the mountain')
    await allKept(page, packing, 3)
  })

  // Opened last, so these are the recent pages.
  for (const title of ['Boiler', 'Thai green curry', 'What to sow when', PACKING, TRIP])
    await send(page, 'POST', `/api/pages/${pages[title]}/visit`)

  await editor.context().close()
  await page.context().storageState({ path: OWNER_STATE })
  keepSample({ workspaceId, pages, importId, ...links })
})

async function read(page: Page, path: string): Promise<unknown> {
  const response = await page.request.get(path)
  expect(response.status(), path).toBe(200)
  return response.json()
}

async function send(page: Page, method: string, path: string, data: object = {}): Promise<unknown> {
  const response = await page.request.fetch(path, { method, headers: await csrf(page), data })
  expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(
    true,
  )
  const text = await response.text()
  return text ? JSON.parse(text) : null
}

/** Someone new, who makes an account with an invite. Gives their browser, signed in. */
async function join(
  browser: Browser,
  owner: Page,
  workspaceId: string,
  person: { name: string; email: string; password: string },
  role: 'editor' | 'viewer',
): Promise<Page> {
  const link = await inviteThroughApi(owner, workspaceId, person.email, role)
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const page = await context.newPage()
  await page.goto(link)
  await page.getByLabel('Your name').fill(person.name)
  await page.getByLabel('Password').fill(person.password)
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(page)
  return page
}

/** Adds a line after the one that starts with `after`, as someone typing would. */
async function write(page: Page, pageId: string, after: string, text: string) {
  await page.goto(`/p/${pageId}`)
  const body = page.getByTestId('editor').locator('.ProseMirror')
  await expect(body).toHaveAttribute('contenteditable', 'true')
  // On the text itself, and then a moment for the editor to take the caret over from the browser: a person is slower too.
  await body.getByText(after, { exact: true }).click({ position: { x: 12, y: 10 } })
  await page.waitForTimeout(300)
  await page.keyboard.press('End')
  await page.waitForTimeout(100)
  await page.keyboard.press('Enter')
  await page.keyboard.type(text)
  await expect(body.locator('li').filter({ hasText: text })).toHaveCount(1)
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
}
