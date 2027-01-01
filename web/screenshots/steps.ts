import { readFileSync } from 'node:fs'
import type { Browser, Page } from '@playwright/test'
import { expect } from '../e2e/fixtures'
import { openSidebar } from '../e2e/helpers'
import type { Device } from './shots'
import { PACKING, RECIPE, TRIP } from '../demo/sample'
import { EDITOR_STATE, type Sample } from './state'
import { allKept } from './versions'

/**
 * How each shot of `shots.ts` comes about: from a new tab, signed in as the owner, to what the picture shows. A step finds
 * what it needs by its name or test id, as the end-to-end tests do, so a control that is gone fails the run and says which.
 */

export interface Stage {
  page: Page
  browser: Browser
  sample: Sample
  device: Device
}

export interface Steps {
  /** Without an account: the login page, and what someone sees who was sent a link. */
  signedOut?: boolean
  /** Brings the page into the state the picture shows. */
  prepare: (stage: Stage) => Promise<void>
}

/** The latest release, as release-please keeps it. */
const VERSION = (
  JSON.parse(
    readFileSync(new URL('../../.release-please-manifest.json', import.meta.url), 'utf8'),
  ) as Record<string, string>
)['.']!

const body = (page: Page) => page.getByTestId('editor').locator('.ProseMirror')

/** Opens a page of the sample and waits until its text and pictures are there. */
async function openPage({ page, sample }: Stage, title: string) {
  await page.goto(`/p/${sample.pages[title]}`)
  await expect(body(page)).toHaveAttribute('contenteditable', 'true')
  await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'live')
  for (const picture of await body(page).locator('img:not(.ProseMirror-separator)').all())
    await expect
      .poll(() => picture.evaluate((image: HTMLImageElement) => image.naturalWidth))
      .toBeGreaterThan(0)
}

/** A line of text is as wide as the page, and a click goes to the middle of it: this is on its first word. */
const AT_ITS_START = { position: { x: 12, y: 10 } }
const onWord = (page: Page, word: string) => body(page).getByText(word, { exact: true })

/** The end of the page's text, with a new empty line. */
async function newLine(page: Page) {
  await body(page).click()
  await page.keyboard.press('Control+End')
  await page.keyboard.press('Enter')
}

async function settings({ page }: Stage, tab: 'account' | 'workspace', testId: string) {
  await page.goto(`/settings/${tab}`)
  await page.getByTestId(testId).scrollIntoViewIfNeeded()
}

/** Puts the top of a part of the page at the top of the picture, a little below its edge. */
async function scrollToTop(page: Page, testId: string) {
  await page.getByTestId(testId).evaluate((part) => part.scrollIntoView({ block: 'start' }))
}

/** The server is built from the source, without a version. The administration page shows the latest release's instead. */
async function asReleased(page: Page) {
  await page.route('**/api/admin/status', async (route) => {
    const response = await route.fetch()
    const status = (await response.json()) as object
    await route.fulfill({ json: { ...status, version: VERSION, development: false } })
  })
}

export const STEPS: Record<string, Steps> = {
  login: {
    signedOut: true,
    prepare: async ({ page }) => {
      await page.goto('/login')
      await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible()
    },
  },
  page: { prepare: (stage) => openPage(stage, TRIP) },
  sidebar: {
    prepare: async (stage) => {
      await openPage(stage, TRIP)
      await openSidebar(stage.page)
      await expect(stage.page.getByRole('treeitem').first()).toBeVisible()
    },
  },
  together: {
    prepare: async (stage) => {
      await openPage(stage, PACKING)
      const context = await stage.browser.newContext({ storageState: EDITOR_STATE })
      const other = await context.newPage()
      await other.goto(`/p/${stage.sample.pages[PACKING]}`)
      await expect(body(other)).toHaveAttribute('contenteditable', 'true')
      // Selecting a word shows their caret and their selection, and leaves the text as it is.
      await onWord(other, 'Binoculars').dblclick(AT_ITS_START)
      await expect(body(stage.page).getByTestId('presence-caret')).toBeAttached()
      await expect(stage.page.getByTestId('page-presence')).toBeVisible()
    },
  },
  'slash-menu': {
    prepare: async (stage) => {
      // A page that no other shot shows: what is typed here stays in it.
      await openPage(stage, 'Apple pie')
      await newLine(stage.page)
      await stage.page.keyboard.type('/')
      await expect(stage.page.getByTestId('slash-menu')).toBeVisible()
    },
  },
  'block-menu': {
    prepare: async (stage) => {
      await openPage(stage, 'Kitchen')
      await body(stage.page).locator('p').first().hover()
      await stage.page.getByTestId('block-handle').click()
      await expect(stage.page.getByTestId('block-menu')).toBeVisible()
    },
  },
  'link-picker': {
    prepare: async (stage) => {
      await openPage(stage, 'Boiler')
      await body(stage.page).getByText('Serviced').dblclick(AT_ITS_START)
      await stage.page.keyboard.press('ControlOrMeta+k')
      await stage.page.getByTestId('link-picker-input').fill('kit')
      await expect(stage.page.getByTestId('link-picker').getByRole('option').first()).toBeVisible()
    },
  },
  icon: {
    prepare: async (stage) => {
      await openPage(stage, 'Thai green curry')
      await stage.page.getByTestId('page-icon-button').click()
      await expect(stage.page.getByTestId('icon-dialog')).toBeVisible()
    },
  },
  search: {
    prepare: async (stage) => {
      await openPage(stage, TRIP)
      const { page } = stage
      // On a phone the button goes to the home screen, which has the field.
      if (stage.device === 'phone') await page.getByTestId('search-open').click()
      await page.getByTestId('search-advanced').click()
      await page.getByTestId('search-input').fill('train')
      await expect(page.getByTestId('search-hits').getByRole('link').nth(1)).toBeVisible()
    },
  },
  commands: {
    prepare: async (stage) => {
      await openPage(stage, 'Kitchen')
      await stage.page.keyboard.press('Control+Alt+k')
      await expect(stage.page.getByTestId('search-commands')).toBeVisible()
    },
  },
  tags: {
    prepare: async ({ page }) => {
      await page.goto('/tags')
      await expect(page.getByTestId('tags-list')).toBeVisible()
    },
  },
  todos: {
    prepare: async ({ page }) => {
      await page.goto('/todos')
      await expect(page.getByTestId('todos-overdue')).toBeVisible()
    },
  },
  'todo-page': { prepare: (stage) => openPage(stage, 'Book the night train') },
  history: {
    prepare: async (stage) => {
      await openPage(stage, PACKING)
      await allKept(stage.page, stage.sample.pages[PACKING]!)
      await stage.page.getByTestId('history-open').click()
      const rows = stage.page.getByTestId('version-row')
      await expect(rows.nth(1)).toBeVisible()
      await rows.first().click()
      await expect(stage.page.getByTestId('version-content')).toBeVisible()
      await stage.page.getByTestId('show-changes').click()
      await expect(stage.page.getByTestId('version-content')).toContainText('Woolly hats')
    },
  },
  trash: {
    prepare: async ({ page }) => {
      await page.goto('/trash')
      await expect(page.getByTestId('trash-list')).toBeVisible()
    },
  },
  share: {
    prepare: async (stage) => {
      await openPage(stage, TRIP)
      await stage.page.getByTestId('page-share').click()
      await expect(stage.page.getByTestId('share-row').first()).toBeVisible()
      await expect(stage.page.getByTestId('link-row').first()).toBeVisible()
    },
  },
  'share-guest': {
    signedOut: true,
    prepare: async ({ page, sample }) => {
      await page.goto(sample.shareLink)
      await expect(page.getByTestId('guest-title')).toContainText(RECIPE)
      await expect(body(page)).toContainText('100 g starter')
    },
  },
  invite: {
    prepare: async (stage) => {
      await settings(stage, 'workspace', 'workspace-members')
      await expect(stage.page.getByTestId('open-invite').first()).toBeVisible()
      await scrollToTop(stage.page, 'workspace-members')
    },
  },
  'invite-open': {
    signedOut: true,
    prepare: async ({ page, sample }) => {
      await page.goto(sample.inviteLink)
      await expect(page.getByTestId('invite-sign-up')).toBeVisible()
    },
  },
  import: {
    prepare: async ({ page }) => {
      await page.goto('/import/joplin')
      await expect(page.getByTestId('import-choose')).toBeVisible()
    },
  },
  'import-report': {
    prepare: async ({ page, sample }) => {
      await page.goto(`/import/joplin/${sample.importId}`)
      await expect(page.getByTestId('import-result')).toBeVisible()
    },
  },
  offline: {
    prepare: async (stage) => {
      const { page } = stage
      // The first visit puts the app itself on the device; the page is kept once it was open after that. A page without a
      // picture: those are not kept on the device.
      await openPage(stage, 'Kitchen')
      await page.evaluate(async () => void (await navigator.serviceWorker.ready))
      await openPage(stage, 'Kitchen')
      await expect(page.getByTestId('sync-status')).toContainText('saved on this device')
      await page.context().setOffline(true)
      await page.reload()
      await expect(page.getByTestId('sync-status')).toHaveAttribute('data-state', 'offline')
      await expect(body(page)).toContainText('The plan')
    },
  },
  account: {
    // Already at the top, and longer than the picture: scrolling to it would hide the tabs.
    prepare: async ({ page }) => {
      await page.goto('/settings/account')
      await expect(page.getByTestId('account')).toBeVisible()
    },
  },
  'admin-people': {
    prepare: async ({ page }) => {
      await asReleased(page)
      await page.goto('/admin/people')
      await expect(page.getByTestId('person').nth(2)).toBeVisible()
    },
  },
  'admin-storage': {
    prepare: async ({ page }) => {
      await asReleased(page)
      await page.route('**/api/admin/storage', async (route) => {
        const response = await route.fetch()
        const use = (await response.json()) as object
        // Not the disk of whoever takes the pictures.
        await route.fulfill({
          json: { ...use, disk: { free: 412_000_000_000, total: 1_000_000_000_000 } },
        })
      })
      await page.goto('/admin/storage')
      await expect(page.getByTestId('storage')).toBeVisible()
    },
  },
  'admin-backups': {
    prepare: async ({ page }) => {
      await asReleased(page)
      // The tests' server has no pg_dump, so the list is what a server that ran for a week would answer.
      const day = 86_400_000
      const dumps = [
        { at: Date.now() - 2.4 * day, label: `before-${VERSION}`, kind: 'migration' },
        ...[0, 1, 2, 3, 4, 5, 6].map((n) => ({
          at: Date.now() - (n + 0.3) * day,
          label: 'daily',
          kind: 'daily',
        })),
      ]
        .sort((a, b) => b.at - a.at)
        .map(({ at, label, kind }, n) => {
          const time = new Date(at).toISOString()
          const name = `inkpact-${time.slice(0, 19).replace(/[-:]/g, '')}Z-${label}.dump`
          return { name, at: time, kind, bytes: 4_830_000 - n * 41_000 }
        })
      await page.route('**/api/admin/backups', (route) =>
        route.fulfill({ json: { daily: true, keep: 7, running: false, failure: null, dumps } }),
      )
      await page.goto('/admin/backups')
      await expect(page.getByTestId('dump').first()).toBeVisible()
    },
  },
  'admin-log': {
    prepare: async ({ page }) => {
      await asReleased(page)
      await page.goto('/admin/log')
      await expect(page.getByTestId('event').first()).toBeVisible()
    },
  },
}

/** Before the picture: nothing half loaded. */
export async function settle({ page }: Stage) {
  await page.evaluate(() => document.fonts.ready)
  await page.waitForLoadState('networkidle').catch(() => {})
}
