import type { JSONContent } from '@tiptap/core'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { createAppI18n, type Locale } from '../i18n'
import { useTreeStore } from '../stores/tree'
import { jsonResponse, stubApi, type Route } from '../testing/helpers'
import HistoryPanel from './HistoryPanel.vue'
import type {
  ActivitySummary,
  HistoryState,
  VersionDetail,
  VersionList,
  VersionSummary,
} from './types'

const pageId = '0a1b2c3d-0000-4000-8000-000000000001'
const owner = { id: '0a1b2c3d-0000-4000-8000-0000000000aa', displayName: 'Jos' }
const listPath = `/api/pages/${pageId}/versions?limit=50`
const versionPath = (id: string) => `/api/pages/${pageId}/versions/${id}`

/** As a version from before run 2.7: it names nobody. */
const nobody = { authors: [], guests: false, deletedAuthors: false, authorsComplete: false }
const maria = { id: '0a1b2c3d-0000-4000-8000-0000000000ab', displayName: 'Maria' }
const ahmed = { id: '0a1b2c3d-0000-4000-8000-0000000000ac', displayName: 'Ahmed' }

const newest: VersionSummary = {
  id: 'v3',
  createdAt: '2026-11-12T11:30:00Z',
  kind: 'rename',
  title: 'Plans, renamed',
  createdBy: owner,
  bytes: 120,
  ...nobody,
}
const middle: VersionSummary = {
  id: 'v2',
  createdAt: '2026-11-12T10:00:00Z',
  kind: 'automatic',
  title: 'Plans',
  createdBy: null,
  bytes: 110,
  ...nobody,
}
const oldest: VersionSummary = { ...middle, id: 'v1', createdAt: '2026-11-11T09:00:00Z' }

function list(
  versions: VersionSummary[],
  state: HistoryState = 'ready',
  next: string | null = null,
  activity: ActivitySummary[] = [],
): VersionList {
  const entries = [
    ...versions.map(({ id, createdAt }) => ({ id, at: createdAt })),
    ...activity.map(({ id, at }) => ({ id, at })),
  ]
  return {
    versions,
    activity,
    order: entries.sort((a, b) => b.at.localeCompare(a.at)).map(({ id }) => id),
    next,
    state,
    failure: state === 'failed' ? 'unreadable' : null,
    pageContent: '12.4',
  }
}

function detailOf(version: VersionSummary, text: string, extra: JSONContent[] = []): VersionDetail {
  return {
    id: version.id,
    createdAt: version.createdAt,
    kind: version.kind,
    title: version.title,
    content: {
      type: 'doc',
      content: [{ type: 'paragraph', content: [{ type: 'text', text }] }, ...extra],
    },
  }
}

const get = (path: string, respond: Route['respond']): Route => ({ method: 'GET', path, respond })
const treeNode = (version: number) => ({
  id: pageId,
  parentId: null,
  title: 'Plans, renamed',
  sortKey: 'a0',
  version,
  updatedAt: '2026-11-12T11:30:00Z',
})

let wrapper: VueWrapper | null = null

/** What the browser says about the screen: from `md` the list and the version are side by side. */
function stubScreen(wide: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('min-width') ? wide : false,
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {},
  }))
}

let i18n = createAppI18n('en')

async function open(
  routes: Route[],
  locale: Locale = 'en',
  extra: { canEdit?: boolean; inTrash?: boolean; pageVersion?: number } = {},
) {
  const fetchMock = stubApi(routes)
  const pinia = createPinia()
  setActivePinia(pinia)
  i18n = createAppI18n(locale)
  // The page as the tree has it: a restore sends its metadata version.
  const { pageVersion, ...props } = extra
  if (pageVersion !== undefined) useTreeStore().pages = [treeNode(pageVersion)]
  wrapper = mount(HistoryPanel, {
    props: { pageId, pageTitle: 'Plans, renamed', ...props },
    global: { plugins: [pinia, i18n] },
    attachTo: document.body,
  })
  await flushPromises()
  return fetchMock
}

const panel = () => document.body.querySelector<HTMLElement>('[data-testid="history-panel"]')!
const rows = () => [
  ...document.body.querySelectorAll<HTMLButtonElement>('[data-testid="version-row"]'),
]
const preview = () => document.body.querySelector<HTMLElement>('[data-testid="version-preview"]')!
const text = (element: Element | null) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? ''
const buttonNamed = (name: string) =>
  [...panel().querySelectorAll('button')].find((button) => text(button) === name)

const when = (iso: string, locale = 'en') =>
  new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso))

beforeEach(() => stubScreen(true))
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

describe('HistoryPanel', () => {
  it('is a dialog named after the page that lists the versions newest first: when, what kind, who and the title then', async () => {
    await open([get(listPath, () => jsonResponse(200, list([newest, middle])))])

    expect(panel().getAttribute('role')).toBe('dialog')
    expect(text(panel().querySelector('h2'))).toBe('History of “Plans, renamed”')
    // One line each, which a browser separates when it reads the row's name.
    expect(rows().map((row) => [...row.querySelectorAll('span')].map(text))).toEqual([
      [when(newest.createdAt), 'Renamed · Jos', 'Plans, renamed'],
      [when(middle.createdAt), 'Saved automatically', 'Plans'],
    ])
    // Nothing is chosen, so nothing is read yet.
    expect(text(preview())).toBe('Choose a version to see it.')
  })

  it('says it is loading, and says so to a screen reader', async () => {
    let answer: (response: Response) => void = () => {}
    stubApi([get(listPath, () => new Promise<Response>((resolve) => (answer = resolve)))])
    setActivePinia(createPinia())
    wrapper = mount(HistoryPanel, {
      props: { pageId, pageTitle: 'Plans' },
      global: { plugins: [createPinia(), createAppI18n('en')] },
      attachTo: document.body,
    })
    await nextTick()

    expect(text(panel().querySelector('[role="status"]'))).toBe('Loading the history…')
    answer(jsonResponse(200, list([middle])))
    await flushPromises()
    expect(rows()).toHaveLength(1)
  })

  it.each([
    ['pending', 'status', 'The latest changes are not in a version yet.'],
    ['failed', 'alert', 'could not be kept as a version'],
    ['full', 'status', 'The history of this workspace is full'],
    ['off', 'status', 'History is off for this workspace'],
  ] as const)('says when the history is %s', async (state, role, words) => {
    await open([get(listPath, () => jsonResponse(200, list([middle], state)))])

    const notice = panel().querySelector('[data-testid="history-state"]')!
    expect(notice.getAttribute('role')).toBe(role)
    expect(text(notice)).toContain(words)
    expect(rows()).toHaveLength(1)
  })

  it('says nothing about a history that is ready', async () => {
    await open([get(listPath, () => jsonResponse(200, list([middle])))])

    expect(panel().querySelector('[data-testid="history-state"]')).toBeNull()
  })

  it('has a word for a page without versions, also when history is off', async () => {
    await open([get(listPath, () => jsonResponse(200, list([])))])
    expect(text(panel().querySelector('[data-testid="history-empty"]'))).toBe(
      'No versions yet. A version is kept a few minutes after the page changes.',
    )
    wrapper?.unmount()
    document.body.innerHTML = ''

    await open([get(listPath, () => jsonResponse(200, list([], 'off')))])
    expect(text(panel().querySelector('[data-testid="history-empty"]'))).toBe(
      'No versions were kept.',
    )
  })

  it('says when the history could not be loaded, and loads it when asked again', async () => {
    let fail = true
    await open([
      get(listPath, () =>
        fail ? jsonResponse(500, { code: 'server_error' }) : jsonResponse(200, list([middle])),
      ),
    ])
    expect(text(panel().querySelector('[role="alert"]'))).toContain(
      'The history could not be loaded.',
    )

    fail = false
    buttonNamed('Try again')!.click()
    await flushPromises()
    expect(panel().querySelector('[role="alert"]')).toBeNull()
    expect(rows()).toHaveLength(1)
  })

  it('shows older versions when asked, and says when they could not be read', async () => {
    let fail = true
    await open([
      get(listPath, () => jsonResponse(200, list([newest], 'ready', 'cursor'))),
      get(`${listPath}&before=cursor`, () =>
        fail ? jsonResponse(500, {}) : jsonResponse(200, list([middle, oldest])),
      ),
    ])

    buttonNamed('Show older')!.click()
    await flushPromises()
    expect(text(panel().querySelector('[role="alert"]'))).toBe(
      'The older versions could not be loaded.',
    )
    expect(rows()).toHaveLength(1)

    fail = false
    buttonNamed('Show older')!.click()
    await flushPromises()
    expect(rows().map((row) => row.dataset.versionId)).toEqual(['v3', 'v2', 'v1'])
    expect(buttonNamed('Show older')).toBeUndefined()
  })

  it('shows a chosen version read-only, with its title then and its content, and reads it once', async () => {
    const fetchMock = await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      get(versionPath('v2'), () => jsonResponse(200, detailOf(middle, 'What it said then'))),
      get(versionPath('v3'), () => jsonResponse(200, detailOf(newest, 'What it says now'))),
    ])

    rows()[1]!.click()
    await flushPromises()

    expect(rows()[1]!.getAttribute('aria-current')).toBe('true')
    expect(text(preview().querySelector('h3'))).toBe(
      `${when(middle.createdAt)} · Saved automatically`,
    )
    expect(text(preview().querySelector('[data-testid="version-title"]'))).toBe('Plans')
    const content = preview().querySelector<HTMLElement>('.ProseMirror')!
    expect(text(content)).toBe('What it said then')
    expect(content.getAttribute('contenteditable')).toBe('false')
    expect(content.getAttribute('aria-label')).toBe('The content of this version')

    // Another, and back: the first is not read again.
    rows()[0]!.click()
    await flushPromises()
    expect(text(preview().querySelector('.ProseMirror'))).toBe('What it says now')
    rows()[1]!.click()
    await flushPromises()
    expect(text(preview().querySelector('.ProseMirror'))).toBe('What it said then')
    const reads = fetchMock.mock.calls.filter(([input]) => String(input) === versionPath('v2'))
    expect(reads).toHaveLength(1)
  })

  it('shows a link of a version only with an address the editor allows, and a picture only from the app', async () => {
    const hostile = {
      ...detailOf(middle, 'Click', []),
      content: {
        type: 'doc',
        content: [
          {
            type: 'paragraph',
            content: [
              {
                type: 'text',
                text: 'bad',
                marks: [{ type: 'link', attrs: { href: 'javascript:alert(1)' } }],
              },
              {
                type: 'text',
                text: ' good',
                marks: [{ type: 'link', attrs: { href: 'https://example.com/' } }],
              },
            ],
          },
          { type: 'image', attrs: { attachmentId: 'https://evil.example/x.png', alt: 'outside' } },
        ],
      },
    }
    await open([
      get(listPath, () => jsonResponse(200, list([middle]))),
      get(versionPath('v2'), () => jsonResponse(200, hostile)),
    ])

    rows()[0]!.click()
    await flushPromises()

    const hrefs = [...preview().querySelectorAll('a')].map((a) => a.getAttribute('href'))
    expect(hrefs).not.toContain('javascript:alert(1)')
    expect(hrefs).toContain('https://example.com/')
    const image = preview().querySelector('img')!
    expect(image.getAttribute('src')).toBeNull()
  })

  it.each([
    [
      'history_unavailable',
      503,
      'This version cannot be shown right now. Try again in a moment.',
      true,
    ],
    [
      'version_unreadable',
      409,
      'This version cannot be shown: it holds something this app cannot display.',
      false,
    ],
    ['version_not_found', 404, 'This version is no longer kept.', false],
    ['server_error', 500, 'This version could not be loaded.', true],
  ] as const)(
    'says why a version cannot be shown (%s), and offers to try again only when that can help',
    async (code, status, message, retry) => {
      let fail = true
      await open([
        get(listPath, () => jsonResponse(200, list([middle]))),
        get(versionPath('v2'), () =>
          fail ? jsonResponse(status, { code }) : jsonResponse(200, detailOf(middle, 'Back again')),
        ),
      ])

      rows()[0]!.click()
      await flushPromises()

      expect(text(preview().querySelector('[role="alert"] p'))).toBe(message)
      const again = [...preview().querySelectorAll('button')].find((b) => text(b) === 'Try again')
      expect(again !== undefined).toBe(retry)
      if (again) {
        fail = false
        again.click()
        await flushPromises()
        expect(text(preview().querySelector('.ProseMirror'))).toBe('Back again')
      }
    },
  )

  it('on a phone shows the version in place of the list, with the focus on it, and goes back to the row it came from', async () => {
    stubScreen(false)
    // An id with a quote and a backslash: the row is still found again (the id goes into a selector).
    const odd = { ...middle, id: 'v"2\\' }
    await open([
      get(listPath, () => jsonResponse(200, list([newest, odd]))),
      get(versionPath(encodeURIComponent(odd.id)), () => jsonResponse(200, detailOf(odd, 'Then'))),
    ])
    const listSection = panel().querySelector('[data-testid="version-list"]')!.parentElement!
    expect(listSection.classList.contains('hidden')).toBe(false)
    expect(preview().classList.contains('hidden')).toBe(true)

    rows()[1]!.click()
    await flushPromises()

    expect(listSection.classList.contains('hidden')).toBe(true)
    expect(preview().classList.contains('hidden')).toBe(false)
    expect(document.activeElement).toBe(preview().querySelector('h3'))

    buttonNamed('Back to the versions')!.click()
    await flushPromises()
    expect(preview().classList.contains('hidden')).toBe(true)
    expect(document.activeElement).toBe(rows()[1])
  })

  it('takes a click on a link in a version, so the browser does not follow it', async () => {
    const linked = {
      ...detailOf(middle, ''),
      content: {
        type: 'doc',
        content: [
          {
            type: 'paragraph',
            content: [
              {
                type: 'text',
                text: 'elsewhere',
                marks: [{ type: 'link', attrs: { href: 'https://example.com/' } }],
              },
            ],
          },
        ],
      },
    }
    await open([
      get(listPath, () => jsonResponse(200, list([middle]))),
      get(versionPath('v2'), () => jsonResponse(200, linked)),
    ])
    rows()[0]!.click()
    await flushPromises()

    const link = preview().querySelector('a')!
    const click = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 })
    link.dispatchEvent(click)

    expect(click.defaultPrevented).toBe(true)
    // Nor with Ctrl, which on the page opens a new tab.
    const newTab = new MouseEvent('click', {
      bubbles: true,
      cancelable: true,
      button: 0,
      ctrlKey: true,
    })
    link.dispatchEvent(newTab)
    expect(newTab.defaultPrevented).toBe(true)
  })

  it('strikes a link through when the page it points to goes to the trash while the version is shown, and not when it comes back', async () => {
    const target = '0a1b2c3d-0000-4000-8000-0000000000cc'
    const linked = {
      ...detailOf(middle, ''),
      content: {
        type: 'doc',
        content: [
          {
            type: 'paragraph',
            content: [
              {
                type: 'text',
                text: 'the other page',
                marks: [{ type: 'link', attrs: { href: `/p/${target}` } }],
              },
            ],
          },
        ],
      },
    }
    await open([
      get(listPath, () => jsonResponse(200, list([middle]))),
      get(versionPath('v2'), () => jsonResponse(200, linked)),
    ])
    const tree = useTreeStore()
    const node = {
      id: target,
      parentId: null,
      title: 'Other',
      sortKey: 'a0',
      version: 1,
      updatedAt: '2026-11-12T10:00:00Z',
    }
    tree.$patch({ loaded: true, pages: [node], trash: [] })
    rows()[0]!.click()
    await flushPromises()
    const struck = () => preview().querySelector('[data-broken-link="trash"]') !== null

    expect(struck()).toBe(false)
    tree.$patch({ pages: [], trash: [{ ...node, deletedAt: '2026-11-12T11:00:00Z' }] })
    await flushPromises()
    expect(struck()).toBe(true)
    expect(preview().querySelector('[data-broken-link="trash"]')!.classList).toContain(
      'line-through',
    )

    tree.$patch({ pages: [node], trash: [] })
    await flushPromises()
    expect(struck()).toBe(false)
  })

  it('shows a version in the language the person switches to while it is open', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([middle]))),
      get(versionPath('v2'), () => jsonResponse(200, detailOf(middle, 'Then'))),
    ])
    rows()[0]!.click()
    await flushPromises()
    expect(preview().querySelector('.ProseMirror')!.getAttribute('aria-label')).toBe(
      'The content of this version',
    )

    i18n.global.locale.value = 'nl'
    await flushPromises()

    expect(preview().querySelector('.ProseMirror')!.getAttribute('aria-label')).toBe(
      'De inhoud van deze versie',
    )
    expect(text(preview().querySelector('.ProseMirror'))).toBe('Then')
  })

  describe('restoring', () => {
    const restorePath = `/api/pages/${pageId}/versions/v2/restore`
    const answer = { beforeVersionId: 'v4', restoreVersionId: 'v5', title: 'Plans', version: 8 }
    const choose = async (
      routes: Route[],
      extra: Parameters<typeof open>[2] = { canEdit: true, pageVersion: 7 },
    ) => {
      const fetchMock = await open(
        [
          get(listPath, () => jsonResponse(200, list([newest, middle]))),
          get(versionPath('v2'), () => jsonResponse(200, detailOf(middle, 'What it said then'))),
          ...routes,
        ],
        'en',
        extra,
      )
      rows()[1]!.click()
      await flushPromises()
      return fetchMock
    }
    const area = () => preview().querySelector<HTMLElement>('[data-testid="restore-area"]')

    it('asks first, says what it replaces and what it leaves, and restores the chosen version', async () => {
      const fetchMock = await choose([
        { method: 'POST', path: restorePath, respond: () => jsonResponse(200, answer) },
      ])

      buttonNamed('Restore this version')!.click()
      await flushPromises()
      const confirm = preview().querySelector<HTMLElement>('[data-testid="restore-confirm"]')!
      expect(document.activeElement).toBe(confirm.querySelector('h4'))
      expect(text(confirm)).toContain('The page’s content and title become this version’s.')
      expect(text(confirm)).toContain(
        'Its place in the tree, its tags, favorites and to-do settings stay',
      )
      // Asking changed nothing yet.
      expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false)

      buttonNamed('Restore')!.click()
      await flushPromises()

      const post = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!
      expect(JSON.parse(String(post[1]!.body))).toMatchObject({
        expectedContent: '12.4',
        expectedVersion: 7,
      })
      expect(wrapper!.emitted('restored')).toEqual([[answer]])
    })

    it('goes back to the button when the person thinks again', async () => {
      await choose([])
      buttonNamed('Restore this version')!.click()
      await flushPromises()

      buttonNamed('Cancel')!.click()
      await flushPromises()

      expect(area()!.querySelector('[data-testid="restore-confirm"]')).toBeNull()
      expect(document.activeElement).toBe(buttonNamed('Restore this version'))
    })

    it('sends one request at a time, and says it is busy', async () => {
      let finish: (response: Response) => void = () => {}
      const fetchMock = await choose([
        {
          method: 'POST',
          path: restorePath,
          respond: () => new Promise<Response>((resolve) => (finish = resolve)),
        },
      ])
      buttonNamed('Restore this version')!.click()
      await flushPromises()

      buttonNamed('Restore')!.click()
      await flushPromises()
      const busy = buttonNamed('Restoring…')!
      expect(busy.disabled).toBe(true)
      busy.click()
      await flushPromises()
      // The answer belongs to the version on the screen: another one cannot be chosen meanwhile.
      expect(rows().every((row) => row.disabled)).toBe(true)
      rows()[0]!.click()
      await flushPromises()
      expect(rows()[1]!.getAttribute('aria-current')).toBe('true')

      expect(fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1)
      finish(jsonResponse(200, answer))
      await flushPromises()
      expect(wrapper!.emitted('restored')).toHaveLength(1)
    })

    it('lets the version be chosen again once the answer is in, without the answer of the other', async () => {
      await choose([
        {
          method: 'POST',
          path: restorePath,
          respond: () => jsonResponse(409, { code: 'history_full' }),
        },
      ])
      buttonNamed('Restore this version')!.click()
      await flushPromises()
      buttonNamed('Restore')!.click()
      await flushPromises()
      expect(area()!.querySelector('[role="alert"]')).not.toBeNull()

      rows()[0]!.click()
      await flushPromises()

      expect(rows()[0]!.disabled).toBe(false)
      expect(rows()[0]!.getAttribute('aria-current')).toBe('true')
      expect(document.body.querySelector('[data-testid="restore-error"]')).toBeNull()
    })

    it('says when the page changed, keeps the version on the screen, and reads the list again when asked', async () => {
      const fetchMock = await choose([
        {
          method: 'POST',
          path: restorePath,
          respond: () => jsonResponse(409, { code: 'page_changed' }),
        },
      ])
      buttonNamed('Restore this version')!.click()
      await flushPromises()
      buttonNamed('Restore')!.click()
      await flushPromises()

      expect(text(area()!.querySelector('[role="alert"]'))).toContain(
        'The page changed since the history was read.',
      )
      expect(wrapper!.emitted('restored')).toBeUndefined()
      const lists = () =>
        fetchMock.mock.calls.filter(([input]) => String(input) === listPath).length
      expect(lists()).toBe(1)
      // The title or place may have changed where this tab did not hear of it: the tree is read again too.
      const tree = useTreeStore()
      const readTree = vi.spyOn(tree, 'load').mockImplementation(async () => {
        tree.pages = [treeNode(9)]
        return true
      })

      buttonNamed('Refresh')!.click()
      await flushPromises()

      expect(lists()).toBe(2)
      expect(readTree).toHaveBeenCalledOnce()
      expect(text(preview().querySelector('.ProseMirror'))).toBe('What it said then')
      expect(rows()[1]!.getAttribute('aria-current')).toBe('true')
      expect(area()!.querySelector('[role="alert"]')).toBeNull()

      buttonNamed('Restore this version')!.click()
      await flushPromises()
      buttonNamed('Restore')!.click()
      await flushPromises()
      const posts = fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')
      expect(JSON.parse(String(posts[1]![1]!.body))).toMatchObject({ expectedVersion: 9 })
    })

    it.each([
      ['history_full', 'The history of this workspace is full'],
      ['attachment_missing', 'A picture or file in this version is no longer there'],
      ['content_too_large', 'The page would be too large to open'],
      ['forbidden', 'You may no longer edit this page.'],
      ['history_unavailable', 'This version cannot be shown right now. Try again in a moment.'],
      ['something_new', 'The version could not be restored. Nothing was changed.'],
      // No answer: the server may have restored it, so the panel does not say nothing changed.
      ['server_error', 'No answer came, so the version may already be restored. Try again'],
      ['network_error', 'No answer came, so the version may already be restored. Try again'],
    ])('says why a restore was refused (%s)', async (code, words) => {
      await choose([
        {
          method: 'POST',
          path: restorePath,
          respond: () =>
            code === 'network_error'
              ? Promise.reject(new TypeError('Failed to fetch'))
              : jsonResponse(code === 'server_error' ? 500 : 409, { code }),
        },
      ])
      buttonNamed('Restore this version')!.click()
      await flushPromises()
      buttonNamed('Restore')!.click()
      await flushPromises()

      expect(text(area()!.querySelector('[role="alert"]'))).toContain(words)
      expect(buttonNamed('Refresh')).toBeUndefined()
    })

    it('is not offered to someone who can only read', async () => {
      await choose([], { canEdit: false })

      expect(area()).toBeNull()
      expect(buttonNamed('Restore this version')).toBeUndefined()
    })

    it('says why it is not offered for a page in the trash, or with history off', async () => {
      await choose([], { canEdit: true, inTrash: true })
      expect(text(area())).toBe('The page is in the trash. Restore it from the trash first.')
      expect(buttonNamed('Restore this version')).toBeUndefined()
    })

    it('marks the version that is kept for a day, as the server says', async () => {
      // The server leaves the time out once it has passed: the browser's clock does not decide.
      const kept = {
        ...middle,
        kind: 'before_restore' as const,
        protectedUntil: new Date(Date.now() - 3600_000).toISOString(),
      }
      const old = { ...oldest, protectedUntil: null }
      await open([get(listPath, () => jsonResponse(200, list([kept, old])))])

      expect(text(rows()[0]!)).toContain(`Kept at least until ${when(kept.protectedUntil)}`)
      expect(text(rows()[1]!)).not.toContain('Kept at least until')
    })
  })

  it('leaves the focus in the list when the version shows beside it', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([middle]))),
      get(versionPath('v2'), () => jsonResponse(200, detailOf(middle, 'Then'))),
    ])
    rows()[0]!.focus()

    rows()[0]!.click()
    await flushPromises()

    expect(document.activeElement).toBe(rows()[0])
  })

  it('asks to be closed by its close button', async () => {
    await open([get(listPath, () => jsonResponse(200, list([middle])))])

    panel().querySelector<HTMLButtonElement>('button[aria-label="Close the history"]')!.click()
    await flushPromises()

    expect(wrapper!.emitted('close')).toHaveLength(1)
  })

  it('speaks Dutch, dates included', async () => {
    await open([get(listPath, () => jsonResponse(200, list([newest], 'off')))], 'nl')

    expect(text(panel().querySelector('h2'))).toBe('Geschiedenis van “Plans, renamed”')
    expect([...rows()[0]!.querySelectorAll('span')].map(text)).toEqual([
      when(newest.createdAt, 'nl'),
      'Hernoemd · Jos',
      'Plans, renamed',
    ])
    expect(text(panel().querySelector('[data-testid="history-state"]'))).toContain(
      'De geschiedenis staat uit',
    )
  })
})

describe('who wrote a version', () => {
  const authorsOf = (row: Element) => text(row.querySelector('[data-testid="version-authors"]'))
  const by = (...names: string[]) =>
    names.map((displayName, index) => ({ id: `person-${index}`, displayName }))

  async function lines(versions: Partial<VersionSummary>[], locale: Locale = 'en') {
    const made = versions.map((version, index) => ({
      ...middle,
      authorsComplete: true,
      ...version,
      id: `v${index}`,
    }))
    await open([get(listPath, () => jsonResponse(200, list(made)))], locale)
    return rows().map(authorsOf)
  }

  it('names the people, guests and deleted accounts, and says when there may be others', async () => {
    expect(
      await lines([
        { authors: [maria] },
        { authors: [ahmed, maria] },
        { authors: [maria], guests: true },
        { guests: true },
        { authors: [maria], deletedAuthors: true },
        { authors: [ahmed, maria], authorsComplete: false },
      ]),
    ).toEqual([
      'Edits by Maria',
      'Edits by Ahmed and Maria',
      'Edits by Maria and guests',
      'Edits by guests',
      'Edits by Maria and someone whose account is gone',
      'Edits by Ahmed, Maria, and possibly others',
    ])
  })

  it('says nothing when nobody is known, and does not name who restored twice', async () => {
    const restore = { kind: 'restore', createdBy: owner } as const
    expect(
      await lines([
        {},
        { authorsComplete: false },
        { ...restore, authors: [owner] },
        { ...restore, authors: [owner, maria] },
        { kind: 'rename', createdBy: owner, authors: [owner] },
      ]),
    ).toEqual(['', '', '', 'Edits by Jos and Maria', 'Edits by Jos'])
  })

  it('names three people in the list, and all of them above the version', async () => {
    const authors = by('Ada', 'Bo', 'Cas', 'Dee', 'Eva')
    const version = { ...middle, authors, authorsComplete: true }
    await open([
      get(listPath, () =>
        jsonResponse(200, list([version, { ...version, id: 'v1', authors: authors.slice(0, 4) }])),
      ),
      get(versionPath('v2'), () => jsonResponse(200, detailOf(version, 'Text'))),
    ])

    // A fourth is named: "1 other" is no shorter.
    expect(rows().map(authorsOf)).toEqual([
      'Edits by Ada, Bo, Cas, and 2 others',
      'Edits by Ada, Bo, Cas, and Dee',
    ])
    rows()[0]!.click()
    await flushPromises()
    expect(text(preview().querySelector('[data-testid="selected-authors"]'))).toBe(
      'Edits by Ada, Bo, Cas, Dee, and Eva',
    )
  })

  it('speaks Dutch', async () => {
    expect(
      await lines([{ authors: [ahmed, maria], guests: true, authorsComplete: false }], 'nl'),
    ).toEqual(['Bewerkt door Ahmed, Maria, gasten en mogelijk anderen'])
  })
})

describe('what else happened', () => {
  let ids = 0
  const change = (
    kind: ActivitySummary['kind'],
    extra: Partial<ActivitySummary> = {},
  ): ActivitySummary => ({
    id: `a${++ids}`,
    at: '2026-11-12T10:30:00Z',
    kind,
    by: { id: 'u2', displayName: 'Robin' },
    byImport: false,
    tag: null,
    due: null,
    from: null,
    to: null,
    ...extra,
  })
  const lines = () =>
    [...document.body.querySelectorAll('[data-testid="activity-row"] span:last-child')].map(text)
  const top = { kind: 'top' as const, title: null }
  const hidden = { kind: 'hidden' as const, title: null }
  const garden = { kind: 'page' as const, title: 'Garden' }

  it('stands between the versions, with its time, and is not something to press', async () => {
    await open([
      get(listPath, () =>
        jsonResponse(200, list([newest, middle], 'ready', null, [change('completed')])),
      ),
    ])

    const items = [...document.body.querySelectorAll('[data-testid="version-list"] > li')]
    expect(items.map((item) => item.querySelector('button') !== null)).toEqual([true, false, true])
    expect(text(items[1]!)).toBe(`${when('2026-11-12T10:30:00Z')}Robin ticked it off`)
    expect(rows()).toHaveLength(2)
  })

  it.each<[string, ActivitySummary]>([
    ['Robin made it a to-do', change('todo_on')],
    ['Robin made it an ordinary page again', change('todo_off')],
    ['Robin unticked it', change('reopened')],
    [
      `Robin set the due date to ${when('2027-03-01T09:30:00Z')}`,
      change('due_set', { due: '2027-03-01T09:30:00Z' }),
    ],
    ['Robin removed the due date', change('due_cleared')],
    ['Robin set the icon to 📁', change('icon_set', { icon: '📁' })],
    ['Robin removed the icon', change('icon_removed')],
    ['Robin added the tag “work”', change('tag_added', { tag: 'work' })],
    ['Robin removed the tag “work”', change('tag_removed', { tag: 'work' })],
    ['Robin put it in the trash', change('trashed')],
    ['Robin took it out of the trash', change('restored')],
    ['Robin took it out of the trash, to the top level', change('restored', { to: top })],
    ['Robin took it out of the trash', change('restored', { to: hidden })],
    ['Robin moved it from “Garden” to the top level', change('moved', { from: garden, to: top })],
    ['Robin moved it to “Garden”', change('moved', { from: hidden, to: garden })],
    ['Robin moved it out of “Garden”', change('moved', { from: garden, to: hidden })],
    ['Robin moved it', change('moved', { from: hidden, to: hidden })],
    [
      'Robin moved it to “Untitled”',
      change('moved', { from: hidden, to: { kind: 'page', title: '' } }),
    ],
    ['Robin ticked it off, through an import', change('completed', { byImport: true })],
    ['Someone whose account is gone ticked it off', change('completed', { by: null })],
  ])('says "%s"', async (line, activity) => {
    await open([get(listPath, () => jsonResponse(200, list([], 'ready', null, [activity])))])

    expect(lines()).toEqual([line])
    // A page with activity and no versions is not a page without a history.
    expect(document.body.querySelector('[data-testid="history-empty"]')).toBeNull()
  })

  it('leaves out what this app does not know, and does not call a list with more to come empty', async () => {
    const unknown = change('sealed' as ActivitySummary['kind'])
    await open([get(listPath, () => jsonResponse(200, list([], 'ready', 'older', [unknown])))])

    expect(lines()).toEqual([])
    expect(document.body.querySelector('[data-testid="history-empty"]')).toBeNull()
    expect(document.body.querySelector('[data-testid="history-more"]')).not.toBeNull()
  })

  it('speaks Dutch', async () => {
    await open(
      [
        get(listPath, () =>
          jsonResponse(
            200,
            list([], 'ready', null, [change('moved', { from: garden, to: top, byImport: true })]),
          ),
        ),
      ],
      'nl',
    )
    expect(lines()).toEqual([
      'Robin verplaatste de pagina van “Garden” naar het bovenste niveau, via een import',
    ])
  })
})

describe('what changed', () => {
  const ready = (version: VersionSummary, words: string, extra: JSONContent[] = []) =>
    get(versionPath(version.id), () => jsonResponse(200, detailOf(version, words, extra)))
  const toggle = async () => {
    preview().querySelector<HTMLInputElement>('[data-testid="show-changes"]')!.click()
    await flushPromises()
  }
  const content = () => preview().querySelector('[data-testid="version-content"]')!
  const note = () =>
    [...preview().querySelectorAll('[data-testid="changes-note"] p')].map(text).join(' ')
  const marked = (tag: 'ins' | 'del') => [...content().querySelectorAll(tag)].map(text)
  const labels = () => [...content().querySelectorAll('[data-change-label]')].map(text)
  const choose = async (index: number) => {
    rows()[index]!.click()
    await flushPromises()
  }

  it('marks what was added and removed since the version before, and stops when asked', async () => {
    const fetchMock = await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'Buy oat milk and cheese'),
      ready(middle, 'Buy milk and bread'),
    ])
    await choose(0)
    // The older one is read only when it is asked for.
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(text(content())).toBe('Buy oat milk and cheese')
    const crossesOutFinished = () =>
      content()
        .querySelector('.ProseMirror')!
        .className.includes('[data-checked=true]>div]:line-through')
    expect(crossesOutFinished()).toBe(true)

    await toggle()
    // A line through text says that it was removed, so a finished to-do has none here.
    expect(crossesOutFinished()).toBe(false)
    expect(marked('ins')).toEqual(['oat', 'cheese'])
    expect(marked('del')).toEqual(['bread'])
    expect(note()).toBe(
      `Compared with the version of ${when(middle.createdAt)}. On a tinted background, added text is underlined and removed text is struck through. The title was “Plans”.`,
    )
    // The policy blocks inline styles: the marks are classes.
    expect(content().querySelector('[style]')).toBeNull()

    await toggle()
    expect(text(content())).toBe('Buy oat milk and cheese')
    expect(note()).toBe('')
    await toggle()
    expect(fetchMock).toHaveBeenCalledTimes(3)
  })

  it('names what has no words of its own: a picture, a table, formatting, a ticked to-do', async () => {
    const task = (checked: boolean): JSONContent => ({
      type: 'taskList',
      content: [
        {
          type: 'taskItem',
          attrs: { checked },
          content: [{ type: 'paragraph', content: [{ type: 'text', text: 'Water the plants' }] }],
        },
      ],
    })
    const heading = (level: number): JSONContent => ({
      type: 'heading',
      attrs: { level },
      content: [{ type: 'text', text: 'Garden' }],
    })
    const rule: JSONContent = { type: 'horizontalRule' }
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'Same', [heading(2), task(true), rule]),
      ready(middle, 'Same', [heading(1), task(false)]),
    ])
    await choose(0)
    await toggle()

    expect(labels()).toEqual(['Formatting changed', 'Ticked', 'Added'])
    // Inside the item, not between the items of the list.
    expect(content().querySelector('ul > [data-change-label]')).toBeNull()
    expect(marked('ins')).toEqual([])
  })

  it('marks a whole paragraph that came or went, at its side too', async () => {
    const extra = { type: 'paragraph', content: [{ type: 'text', text: 'Something else' }] }
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'Same', [extra]),
      ready(middle, 'Same'),
    ])
    await choose(0)
    await toggle()

    expect(marked('ins')).toEqual(['Something else'])
    expect(text(content().querySelector('[data-change="added"]'))).toBe('Something else')
  })

  it('says which file in the text came and which went, in a sentence and alone in a paragraph', async () => {
    const file = (id: string): JSONContent => ({
      type: 'attachment',
      attrs: { attachmentId: `0a1b2c3d-0000-4000-8000-0000000000${id}`, fileName: 'plan.pdf' },
    })
    const sentence = (id: string): JSONContent => ({
      type: 'paragraph',
      content: [{ type: 'text', text: 'The plan for this year is ' }, file(id)],
    })
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'Same', [sentence('f2'), { type: 'paragraph', content: [file('f3')] }]),
      ready(middle, 'Same', [sentence('f1')]),
    ])
    await choose(0)
    await toggle()

    expect(labels()).toEqual(['Removed', 'Added', 'Added'])
  })

  it('says that nothing changed, after a rename', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'Same'),
      ready(middle, 'Same'),
    ])
    await choose(0)
    await toggle()

    expect(note()).toBe(
      `The text is the same as in the version of ${when(middle.createdAt)}. The title was “Plans”.`,
    )
  })

  it('stays on for the next version, and says so at the oldest', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle, oldest]))),
      ready(newest, 'One two three'),
      ready(middle, 'One two'),
      ready(oldest, 'One'),
    ])
    await choose(0)
    await toggle()
    await choose(1)
    expect(marked('ins')).toEqual(['two'])

    await choose(2)
    expect(text(preview().querySelector('[data-testid="changes-oldest"]'))).toBe(
      'This is the oldest version, so there is nothing to compare it with.',
    )
    expect(text(content())).toBe('One')
  })

  it('reads the next page of the list when the version before is on it', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([newest], 'ready', 'older'))),
      get(`${listPath}&before=older`, () => jsonResponse(200, list([middle]))),
      ready(newest, 'One two'),
      ready(middle, 'One'),
    ])
    await choose(0)
    await toggle()

    expect(marked('ins')).toEqual(['two'])
    expect(rows()).toHaveLength(2)
  })

  it('shows the version plainly when the one before cannot be read, and tries again', async () => {
    let answers = false
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'One two'),
      get(versionPath('v2'), () =>
        answers
          ? jsonResponse(200, detailOf(middle, 'One'))
          : jsonResponse(503, { code: 'history_unavailable' }),
      ),
    ])
    await choose(0)
    await toggle()
    expect(text(preview().querySelector('[role="alert"] p'))).toBe(
      'The version before this one could not be loaded, so what changed cannot be shown.',
    )
    expect(text(content())).toBe('One two')

    answers = true
    buttonNamed('Try again')!.click()
    await flushPromises()
    expect(marked('ins')).toEqual(['two'])
  })

  it('says so, and tries again, when the list was read again in vain while the version before was still missing', async () => {
    let online = false
    let lists = 0
    await open(
      [
        get(listPath, () =>
          ++lists === 1
            ? jsonResponse(200, list([newest], 'ready', 'older'))
            : jsonResponse(503, { code: 'history_unavailable' }),
        ),
        get(`${listPath}&before=older`, () =>
          online
            ? jsonResponse(200, list([middle]))
            : jsonResponse(503, { code: 'history_unavailable' }),
        ),
        ready(newest, 'One two'),
        ready(middle, 'One'),
        {
          method: 'POST',
          path: `${versionPath(newest.id)}/restore`,
          respond: () => jsonResponse(409, { code: 'page_changed' }),
        },
      ],
      'en',
      { canEdit: true, pageVersion: 7 },
    )
    vi.spyOn(useTreeStore(), 'load').mockResolvedValue(true)
    await choose(0)
    await toggle()
    const failed = () => preview().querySelector('[data-testid="changes-error"]')
    expect(failed()).not.toBeNull()

    buttonNamed('Restore this version')!.click()
    await flushPromises()
    buttonNamed('Restore')!.click()
    await flushPromises()
    buttonNamed('Refresh')!.click()
    await flushPromises()
    expect(lists).toBe(2)
    expect(failed()).not.toBeNull()

    online = true
    failed()!.querySelector('button')!.click()
    await flushPromises()
    expect(marked('ins')).toEqual(['two'])
  })

  it('keeps the version on the screen when the list, read again, starts without it, and still finds the one before', async () => {
    const tick = (id: string): ActivitySummary => ({
      id,
      at: '2026-11-12T12:30:00Z',
      kind: 'completed',
      by: null,
      byImport: false,
      tag: null,
      due: null,
      from: null,
      to: null,
    })
    let lists = 0
    await open(
      [
        get(listPath, () =>
          jsonResponse(
            200,
            ++lists === 1
              ? list([newest, middle])
              : list([], 'ready', 'older', [tick('t1'), tick('t2')]),
          ),
        ),
        get(`${listPath}&before=older`, () => jsonResponse(200, list([newest, middle]))),
        ready(newest, 'One two'),
        ready(middle, 'One'),
        {
          method: 'POST',
          path: `${versionPath(newest.id)}/restore`,
          respond: () => jsonResponse(409, { code: 'page_changed' }),
        },
      ],
      'en',
      { canEdit: true, pageVersion: 7 },
    )
    vi.spyOn(useTreeStore(), 'load').mockResolvedValue(true)
    await choose(0)
    buttonNamed('Restore this version')!.click()
    await flushPromises()
    buttonNamed('Restore')!.click()
    await flushPromises()
    buttonNamed('Refresh')!.click()
    await flushPromises()

    expect(rows()).toHaveLength(0)
    expect(text(content())).toBe('One two')
    expect(buttonNamed('Restore this version')).toBeDefined()

    await toggle()
    expect(marked('ins')).toEqual(['two'])
    expect(rows()).toHaveLength(2)
  })

  it('shows the version plainly when the one before holds something unknown, or when they are too large', async () => {
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle, oldest]))),
      ready(newest, 'One two'),
      ready(middle, 'One', [{ type: 'hologram' }]),
    ])
    await choose(0)
    await toggle()
    expect(note()).toContain('holds something this app cannot display')
    expect(text(content())).toBe('One two')
    wrapper!.unmount()

    const many = (word: string) =>
      Array.from({ length: 2200 }, (_, index) => ({
        type: 'paragraph',
        content: [{ type: 'text', text: `${word}${index}` }],
      }))
    await open([
      get(listPath, () => jsonResponse(200, list([newest, middle]))),
      ready(newest, 'One', many('a')),
      ready(middle, 'Two', many('b')),
    ])
    await choose(0)
    await toggle()
    expect(note()).toContain('These versions are too large to compare.')
    expect(content().querySelector('ins, del')).toBeNull()
  })

  it('speaks Dutch', async () => {
    await open(
      [
        get(listPath, () => jsonResponse(200, list([newest, middle]))),
        ready(newest, 'Same', [{ type: 'horizontalRule' }]),
        ready(middle, 'Same'),
      ],
      'nl',
    )
    await choose(0)
    expect(text(preview().querySelector('label'))).toBe('Wijzigingen tonen')
    await toggle()
    expect(labels()).toEqual(['Toegevoegd'])
    expect(note()).toContain('is toegevoegde tekst onderstreept')
  })
})
