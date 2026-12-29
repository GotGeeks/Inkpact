import { Buffer } from 'node:buffer'
import { readFile } from 'node:fs/promises'
import type { Browser, Download, Page, TestInfo } from '@playwright/test'
import { expect, test } from './fixtures'
import { chooseLanguage, closeDrawer, createPageNamed, openSettings, secondPerson } from './helpers'

const unique = () => `Export ${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`

/** Somebody new for each test: a person exports once at a time, and the specs run next to each other. */
function exporter(browser: Browser, admin: Page, testInfo: TestInfo) {
  const stamp = Math.random().toString(36).slice(2, 8)
  const email = `exporter-${testInfo.project.name}-${Date.now().toString(36)}-${stamp}@example.com`
  return secondPerson(browser, admin, 'Exporter', email)
}

/** From the workspace's settings, which are open. */
async function takeExport(page: Page, label: string): Promise<Download> {
  const button = page.getByRole('button', { name: label, exact: true })
  await expect(button).toBeVisible()
  const [download] = await Promise.all([page.waitForEvent('download'), button.click()])
  return download
}

async function bytesOf(download: Download) {
  expect(await download.failure()).toBeNull()
  return readFile(await download.path())
}

test('the settings download the library as a zip that is whole', async ({
  page: admin,
  browser,
}, testInfo) => {
  const { page, leave } = await exporter(browser, admin, testInfo)
  const title = unique()
  await page.goto('/')
  await createPageNamed(page, title)
  await closeDrawer(page)
  await openSettings(page, 'Workspace')

  const download = await takeExport(page, 'Export everything')

  expect(download.suggestedFilename()).toMatch(/^inkpact-.+-\d{4}-\d{2}-\d{2}\.zip$/)
  const zip = await bytesOf(download)
  // A local file header at the start, and the end of the central directory at the end: the zip was closed properly.
  expect(zip.subarray(0, 4).toString('latin1')).toBe('PK\u0003\u0004')
  expect(zip.subarray(-22).toString('latin1').startsWith('PK\u0005\u0006')).toBe(true)
  // Names are stored uncompressed.
  expect(zip.includes(Buffer.from(`${title}.md`))).toBe(true)
  expect(zip.includes(Buffer.from('README.md'))).toBe(true)
  await leave()
})

test('the export is offered in Dutch', async ({ page: admin, browser }, testInfo) => {
  const { page, leave } = await exporter(browser, admin, testInfo)
  await page.goto('/')
  await chooseLanguage(page, 'Nederlands')
  await page.goto('/settings/workspace')

  const download = await takeExport(page, 'Alles exporteren')

  expect(download.suggestedFilename()).toMatch(/\.zip$/)
  const zip = await bytesOf(download)
  expect(zip.includes(Buffer.from('README.md'))).toBe(true)
  await leave()
})
