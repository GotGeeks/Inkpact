import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import type { Route } from '../testing/helpers'
import StorageSection from './StorageSection.vue'
import { get, jos, offline, openPart, robin, robins, words, work } from './testing'
import type { RefusedChanges, StorageUse } from './types'

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const use: StorageUse = {
  database: 25_000_000,
  files: 3_400_000_000,
  dumps: 7_000_000,
  disk: { free: 500_000_000_000, total: 2_000_000_000_000 },
  unused: { count: 0, bytes: 0, from: null, until: null, keptForDump: null },
  people: [
    {
      person: robin,
      limit: null,
      pages: 1300,
      files: 3_000_000_000,
      versions: 5_000_000,
      workspaces: [
        { workspace: robins, pages: 1299, files: 3_000_000_000, versions: 4_000_000 },
        {
          workspace: { ...robins, id: 'w3', name: 'Shared' },
          pages: 1,
          files: 0,
          versions: 1_000_000,
        },
      ],
    },
    {
      person: jos,
      limit: null,
      pages: 0,
      files: 400_000_000,
      versions: 0,
      workspaces: [{ workspace: work, pages: 0, files: 400_000_000, versions: 0 }],
    },
  ],
}
const none = get('/api/admin/refused', { refused: [], more: false })
const line = (over: Partial<RefusedChanges> = {}): RefusedChanges => ({
  page: { id: 'p', title: null },
  workspace: robins,
  person: robin,
  count: 3,
  bytes: 1500,
  firstAt: '2026-12-01T10:00:00Z',
  lastAt: '2026-12-05T10:00:00Z',
  ...over,
})

async function open(routes: Route[], locale: Locale = 'en') {
  const part = await openPart(StorageSection, routes, locale)
  wrapper = part.wrapper
  const total = (key: string) => part.wrapper.get(`[data-testid="total-${key}"] dd`).text()
  const people = () =>
    part.wrapper.findAll('[data-testid="person-use"]').map((row) => words(row.text()))
  const lines = () =>
    part.wrapper.findAll('[data-testid="refused-line"]').map((row) => words(row.text()))
  return { ...part, total, people, lines }
}

describe('the limit on files', () => {
  it('stands beside what someone uses, and says when it is reached', async () => {
    const [first, second] = use.people
    const { people, wrapper } = await open([
      get('/api/admin/storage', {
        ...use,
        people: [
          { ...first!, limit: 5_000_000_000 },
          { ...second!, limit: 400_000_000 },
        ],
      }),
      none,
    ])

    expect(people()[0]).toContain('files 3 GB of at most 5 GB')
    expect(people()[0]).not.toContain('The limit is reached')
    // Of each workspace only what it takes: the limit is for all of them together.
    expect(people()[0]!.match(/at most/g)).toHaveLength(1)
    expect(people()[1]).toContain('files 400 MB of at most 400 MB')
    expect(people()[1]).toContain('The limit is reached: no new files.')
    expect(wrapper.findAll('[data-testid="person-full"]')).toHaveLength(1)
  })
})

describe('the files that no page has any more', () => {
  const DAY = 24 * 60 * 60 * 1000
  const inDays = (days: number) => new Date(Date.now() + days * DAY).toISOString()
  const date = (iso: string, locale = 'en') =>
    new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(new Date(iso))
  async function unused(over: Partial<StorageUse['unused']>, locale: Locale = 'en') {
    const { wrapper } = await open(
      [
        get('/api/admin/storage', {
          ...use,
          unused: {
            count: 3,
            bytes: 1_000_000,
            from: null,
            until: null,
            keptForDump: null,
            ...over,
          },
        }),
        none,
      ],
      locale,
    )
    const line = wrapper.find('[data-testid="unused-files"]')
    return line.exists() ? words(line.text()) : null
  }

  it('says nothing when there are none', async () => {
    expect(await unused({ count: 0, bytes: 0 })).toBeNull()
  })

  it('says how much room comes back, and between which days', async () => {
    const [from, until] = [inDays(10), inDays(25)]
    expect(await unused({ from, until })).toBe(
      `3 files are on no page any more (1 MB). The room comes back between ${date(from)} and ${date(until)}.`,
    )
  })

  it('names one day when they all go on it, or when the first are due already', async () => {
    const until = inDays(25)
    const one = `The room comes back around ${date(until)}.`
    expect(await unused({ from: until, until })).toContain(one)
    wrapper!.unmount()
    expect(await unused({ from: inDays(-1), until })).toContain(one)
  })

  it('says that they stay when the server is set to keep them', async () => {
    expect(await unused({ count: 1 })).toBe(
      '1 file is on no page any more (1 MB). This server is set to keep them.',
    )
  })

  it('says that they go with the next look once their days are over', async () => {
    const past = inDays(-1)
    expect(await unused({ from: past, until: past })).toContain('The room comes back within a day.')
  })

  it('names the backup that holds files whose days are over, and promises no day for those', async () => {
    const [past, dump] = [inDays(-1), inDays(-50)]
    expect(await unused({ from: past, until: past, keptForDump: dump })).toBe(
      `3 files are on no page any more (1 MB). Some stay longer, because the backup of ${date(dump)} may still need them. They go once that backup is gone.`,
    )
  })

  it('is in Dutch for someone who chose Dutch', async () => {
    const until = inDays(25)
    expect(await unused({ from: until, until }, 'nl')).toContain(
      `3 bestanden staan op geen enkele pagina meer (1 MB). De ruimte komt rond ${date(until, 'nl')} terug.`,
    )
  })
})

describe('StorageSection', () => {
  it('shows what takes the room, and whose it is', async () => {
    const { total, people, wrapper } = await open([get('/api/admin/storage', use), none])

    expect(total('database')).toBe('25 MB')
    expect(total('files')).toBe('3.4 GB')
    expect(total('dumps')).toBe('7 MB')
    expect(total('disk')).toBe('500 GB of 2 TB')
    expect(people()[0]).toContain('Robin1,300 pages · files 3 GB · history 5 MB')
    // A name the administrator cannot see is not made up.
    expect(people()[0]).toContain('a workspace of Robin1,299 pages')
    expect(people()[0]).toContain('Shared1 page')
    // Someone with one workspace: that would be the same line twice.
    expect(people()[1]).toBe('Josno pages · files 400 MB · history 0 bytes')
    expect(wrapper.text()).toContain('together they can be more than the total')
  })

  it('says what is not known, in Dutch too', async () => {
    const unknown = { ...use, dumps: null, disk: null }
    const { total, people } = await open([get('/api/admin/storage', unknown), none], 'nl')

    expect(total('dumps')).toBe('Niet bekend')
    expect(total('disk')).toBe('Niet bekend')
    expect(people()[0]).toContain('een werkruimte van Robin')
  })

  it('lists the changes that were refused, by page and person', async () => {
    const { lines, wrapper } = await open([
      get('/api/admin/storage', use),
      get('/api/admin/refused', {
        refused: [
          line(),
          line({
            page: { id: 'q', title: 'Budget' },
            workspace: work,
            person: null,
            count: 1,
            lastAt: '2026-12-01T11:00:00Z',
          }),
        ],
        more: true,
      }),
    ])

    expect(lines()).toEqual([
      'a page in a workspace of Robin3 changes (1.5 kB) by Robin, from Dec 1, 2026 to Dec 5, 2026',
      '“Budget” in Work1 change (1.5 kB) by someone, on Dec 1, 2026',
    ])
    expect(wrapper.text()).toContain('Only the newest are shown.')
  })

  it('says that nothing was refused', async () => {
    const { wrapper } = await open([get('/api/admin/storage', use), none])

    expect(wrapper.get('[data-testid="refused"]').text()).toContain('No change has been refused.')
  })

  it('shows one of the two when the other cannot be read', async () => {
    const { wrapper } = await open([offline('GET', '/api/admin/storage'), none])

    expect(wrapper.get('[data-testid="storage"] [role="alert"]').text()).toContain(
      'Could not reach the server.',
    )
    expect(wrapper.get('[data-testid="refused"]').text()).toContain('No change has been refused.')
    wrapper.unmount()

    const other = await open([get('/api/admin/storage', use), offline('GET', '/api/admin/refused')])
    expect(other.wrapper.find('[data-testid="refused"] [role="alert"]').exists()).toBe(true)
    expect(other.wrapper.get('[data-testid="refused"]').text()).not.toContain('No change has been')
    expect(other.total('database')).toBe('25 MB')
  })
})
