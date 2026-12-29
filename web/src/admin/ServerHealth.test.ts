import { config } from '@vue/test-utils'
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { locales, type Locale } from '../i18n'
import { jsonResponse, type Route } from '../testing/helpers'
import AdminPage from './AdminPage.vue'
import {
  constantsOf,
  get,
  offline,
  openPart,
  robins,
  status as statusOf,
  words,
  work,
} from './testing'
import type { Attention } from './types'

// Mounted without the app around it, the page's router view would show the app's own frame.
beforeAll(() => (config.global.stubs = { RouterView: true }))
afterAll(() => (config.global.stubs = {}))

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function open(routes: Route[], locale: Locale = 'en', user = {}) {
  const page = await openPart(AdminPage, routes, locale, user)
  wrapper = page.wrapper
  const health = page.wrapper.find('[data-testid="server-health"]')
  const lines = () =>
    page.wrapper.findAll('[data-testid="attention"]').map((line) => words(line.text()))
  return { ...page, health, lines }
}
const answering = (attention: Attention[]) => get('/api/admin/status', statusOf({ attention }))

const since = new Date(Date.now() - 3 * 24 * 3600_000 - 60_000).toISOString()
const each: Record<string, { item: Attention; en: string; nl: string; link: string | null }> = {
  backup_failed: {
    item: { code: 'backup_failed', reason: 'no_room' },
    en: 'was not made. There is not enough room on the disk.',
    nl: 'is niet gemaakt. Er is niet genoeg ruimte op de schijf.',
    link: '/admin/backups',
  },
  backup_overdue: {
    item: { code: 'backup_overdue' },
    en: 'no daily backup of the database for two days',
    nl: 'al twee dagen geen dagelijkse back-up',
    link: '/admin/backups',
  },
  disk_low: {
    item: { code: 'disk_low', disk: { free: 1_500_000_000, total: 1e12 }, needed: 2_000_000_000 },
    en: '1.5 GB is free, and Inkpact wants at least 2 GB',
    nl: 'er is 1,5 GB vrij, en Inkpact wil minstens 2 GB',
    link: '/admin/storage',
  },
  sidecar_unavailable: {
    item: { code: 'sidecar_unavailable' },
    en: 'Search, history and imports wait for it',
    nl: 'Zoeken, geschiedenis en importeren wachten erop',
    link: null,
  },
  mail_failed: {
    item: { code: 'mail_failed', reason: 'credentials' },
    en: 'The last mail did not go out. The mail server refused the login.',
    nl: 'De laatste mail is niet verstuurd. De mailserver weigerde de aanmelding.',
    link: null,
  },
  changes_refused: {
    item: { code: 'changes_refused', count: 1200 },
    en: '1,200 changes were refused in the last 30 days',
    nl: 'In de laatste 30 dagen zijn 1.200 wijzigingen geweigerd',
    link: '/admin/storage',
  },
  compaction_failing: {
    item: {
      code: 'compaction_failing',
      count: 5,
      pages: [
        { page: { id: 'p1', title: 'Budget' }, workspace: work, times: 1, since },
        { page: { id: 'p2', title: null }, workspace: robins, times: 4, since },
      ],
    },
    en: '5 pages cannot be tidied up',
    nl: '5 pagina’s kunnen niet worden opgeruimd',
    link: null,
  },
}

describe('how the server is doing', () => {
  it('has a line for everything the server can warn of', () => {
    expect(Object.keys(each).sort()).toEqual(
      constantsOf('Inkpact.Api/Admin/StatusEndpoints.cs', 'AttentionCodes').sort(),
    )
  })

  describe.each([...locales])('in %s', (locale) => {
    it.each(Object.entries(each))('says %s, and where to read more', async (_, expected) => {
      const { lines, health } = await open([answering([expected.item])], locale)

      expect(lines()).toHaveLength(1)
      expect(lines()[0]).toContain(expected[locale])
      const link = health.find('[data-testid="attention"] a')
      expect(link.exists() ? link.attributes('href') : null).toBe(expected.link)
      expect(health.find('[data-testid="all-well"]').exists()).toBe(false)
    })
  })

  it('names the pages that fail only as far as the administrator may see them', async () => {
    const { lines } = await open([answering([each.compaction_failing!.item])])

    expect(lines()[0]).toContain('“Budget” in Work: failed 1 time, first 3 days ago')
    expect(lines()[0]).toContain('a page in a workspace of Robin: failed 4 times, first 3 days ago')
    expect(lines()[0]).toContain('And 3 more.')
  })

  it('shows the code of something it does not know', async () => {
    const { lines } = await open([answering([{ code: 'something_new' }])])

    expect(lines()).toEqual(['Something needs a look: something_new'])
  })

  it('says that all is well, which Inkpact runs and that a newer one is out', async () => {
    const update = { version: '0.16.0', url: 'https://example.com/' }
    const { health } = await open([get('/api/admin/status', statusOf({ update }))])

    expect(health.get('[data-testid="all-well"]').text()).toBe('Everything works as it should.')
    expect(health.text()).toContain('Version 0.15.0')
    const link = health.get('a')
    expect(link.text()).toBe('Inkpact 0.16.0 is out')
    expect(link.attributes('href')).toBe('/settings/about')
  })

  it('never says that all is well while the server cannot be reached, and tries again', async () => {
    let away = true
    const { health } = await open([
      {
        method: 'GET',
        path: '/api/admin/status',
        respond: () =>
          away ? Promise.reject(new TypeError('Failed')) : jsonResponse(200, statusOf()),
      },
    ])

    expect(health.get('[role="alert"]').text()).toContain('Could not reach the server.')
    expect(health.find('[data-testid="all-well"]').exists()).toBe(false)

    away = false
    await health.get('button').trigger('click')
    await vi.waitFor(() => expect(health.find('[data-testid="all-well"]').exists()).toBe(true))
    expect(health.find('[role="alert"]').exists()).toBe(false)
  })
})

describe('the administrator’s page', () => {
  it('has four parts, each with an address, and marks the one that is open', async () => {
    const { wrapper } = await open([answering([])])

    const links = wrapper.findAll('nav a')
    expect(links.map((link) => [link.text(), link.attributes('href')])).toEqual([
      ['People', '/admin/people'],
      ['Storage', '/admin/storage'],
      ['Backups', '/admin/backups'],
      ['Security log', '/admin/log'],
    ])
    expect(links.map((link) => link.attributes('aria-current'))).toEqual([
      'page',
      undefined,
      undefined,
      undefined,
    ])
  })

  it('asks how the server is doing again with every part, and not on the way out', async () => {
    const { calls, router } = await open([answering([])])
    expect(calls()).toHaveLength(1)

    await router.push('/admin/storage')
    await vi.waitFor(() => expect(calls()).toHaveLength(2))

    await router.push('/login')
    await router.push('/settings')
    expect(calls()).toHaveLength(2)
  })

  it('tells someone else whom it is for, and asks the server nothing', async () => {
    const { wrapper, calls } = await open([offline('GET', '/api/admin/status')], 'en', {
      isAdmin: false,
    })

    expect(wrapper.get('[data-testid="admin-only"]').text()).toBe(
      'This page is for whoever runs this server.',
    )
    expect(wrapper.find('nav').exists()).toBe(false)
    expect(calls()).toEqual([])
  })
})
