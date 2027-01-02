import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { useAccountMailStore } from '../stores/accountMail'
import { RouterView } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useAuthStore } from '../stores/auth'
import { useSearchStore } from '../stores/search'
import { jsonResponse, mountAt } from '../testing/helpers'
import { registerText } from '../editor/textFocusRegistry'
import { useNotificationsStore } from '../stores/notifications'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'
import { useRecentStore } from '../stores/recent'
import { useTreeStore } from '../stores/tree'
import { fakeTree, outline } from '../testing/treeFixtures'

const pages = outline(['Notes', '  Ideas', 'Work'])

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

function screen(wide: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(min-width: 48rem)' ? wide : query === '(pointer: fine)',
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }))
}

async function shell(
  path = '/',
  options: Parameters<typeof fakeTree>[0] = { pages },
  locale: 'en' | 'nl' = 'en',
  attach = false,
) {
  const server = fakeTree(options)
  const mounted = await mountAt(RouterView, path, locale, { attach })
  wrapper = mounted.wrapper
  await flushPromises()
  await vi.waitFor(() => expect(wrapper!.find('main').text().length).toBeGreaterThan(0))
  return { server, ...mounted }
}

describe('AppShell on a wide screen', () => {
  it('shows the sidebar next to the page, with the workspace, the tree, the trash link and the person', async () => {
    screen(true)
    await shell()

    expect(wrapper!.find('aside').exists()).toBe(true)
    expect(wrapper!.get('[data-testid="workspace-name"]').text()).toBe('Private')
    expect(
      wrapper!.findAll('[role="treeitem"]').map((el) => el.attributes('data-page-id')),
    ).toEqual(['Notes', 'Work'])
    expect(wrapper!.find('a[href="/trash"]').exists()).toBe(true)
    expect(wrapper!.get('[data-testid="user-name"]').text()).toBe('Jos')
    expect(wrapper!.find('[data-testid="bottom-bar"]').exists()).toBe(false)
  })

  it('shows the start page, which asks for a page to be picked', async () => {
    screen(true)
    await shell()

    expect(wrapper!.get('main h1').text()).toBe('Welcome')
    expect(wrapper!.get('main').text()).toContain('Pick a page in the sidebar')
  })

  it('shields a home tab without a sync client after another tab changes the offline identity', async () => {
    screen(true)
    await shell()
    localStorage.setItem('inkpact.offline.user', 'different-account')

    window.dispatchEvent(new StorageEvent('storage', { key: 'inkpact.offline.user' }))
    await flushPromises()

    expect(wrapper!.get('main h1').text()).toBe('Your session changed')
    expect(wrapper!.find('[data-testid="user-name"]').exists()).toBe(false)
  })

  it('leaves going to the login page to whoever signs the person out, and looks again when that failed', async () => {
    screen(true)
    const { router } = await shell('/trash')
    const auth = useAuthStore()

    // The socket says so before the answer to the request is there.
    auth.signingOut = true
    auth.user = null
    useSyncStore().sessionEnded = true
    await flushPromises()
    expect(router.currentRoute.value.fullPath).toBe('/trash')

    auth.signingOut = false
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))
  })

  it('keeps the sidebar and search while the sync socket reconnects, and leaves them only when the browser is offline', async () => {
    screen(true)
    await shell()
    useSyncStore().connection = 'offline'
    await flushPromises()

    expect(wrapper!.find('aside').exists()).toBe(true)
    expect(wrapper!.text()).not.toContain('Offline mode')
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }))
    await flushPromises()
    expect(wrapper!.get<HTMLInputElement>('[data-testid="search-input"]').element.disabled).toBe(
      false,
    )

    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
    window.dispatchEvent(new Event('offline'))
    await flushPromises()
    expect(wrapper!.find('aside').exists()).toBe(false)
    expect(wrapper!.text()).toContain('Offline mode')
    vi.restoreAllMocks()
  })

  it('shows what others changed in the tree when the tab comes back into view, and after an outage', async () => {
    screen(true)
    const { server } = await shell()
    const rows = () =>
      wrapper!.findAll('[role="treeitem"]').map((el) => el.attributes('data-page-id'))
    const sync = useSyncStore()
    const reads = () =>
      server.fetch.mock.calls.filter(([path]) => String(path).endsWith('/w1/pages')).length

    // The first connection says nothing new.
    const before = reads()
    sync.connection = 'open'
    await flushPromises()
    expect(reads()).toBe(before)

    server.setPages(outline(['Notes', 'From a member']))
    document.dispatchEvent(new Event('visibilitychange'))
    await vi.waitFor(() => expect(rows()).toEqual(['Notes', 'From a member']))

    sync.connection = 'offline'
    server.setPages(outline(['Notes', 'From a member', 'During the outage']))
    await flushPromises()
    sync.connection = 'open'
    await vi.waitFor(() => expect(rows()).toHaveLength(3))
  })

  it('opens the sync socket without a page, and not for someone who left while the tree was read', async () => {
    screen(true)
    const sockets = vi.fn()
    const Idle = globalThis.WebSocket
    vi.stubGlobal(
      'WebSocket',
      class extends Idle {
        constructor(url: string) {
          super(url)
          sockets(url)
        }
      },
    )
    await shell()
    await vi.waitFor(() => expect(sockets).toHaveBeenCalledOnce())
    wrapper!.unmount()
    wrapper = null
    sockets.mockClear()

    const server = fakeTree({ pages })
    const original = server.fetch.getMockImplementation()!
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    let asked = false
    server.fetch.mockImplementation(async (input, init) => {
      if (String(input).endsWith('/w1/pages')) {
        asked = true
        await held
      }
      return original(input, init)
    })
    const mounted = await mountAt(RouterView, '/')
    await vi.waitFor(() => expect(asked).toBe(true))
    mounted.wrapper.unmount()
    release()
    await flushPromises()
    await flushPromises()
    expect(sockets).not.toHaveBeenCalled()
  })

  it('removes the device’s copy of a workspace the person is no longer in (run 2.1)', async () => {
    screen(true)
    await shell('/', {
      pages,
      otherWorkspaces: [
        { summary: { id: 'w2', name: 'Club', role: 'editor', createdAt: '2026-03-01T00:00:00Z' } },
      ],
    })
    const forget = vi.spyOn(useOfflineStore(), 'forgetWorkspacesLeft').mockResolvedValue(0)
    const tree = useTreeStore()

    tree.updateWorkspaces(tree.workspaces.filter((item) => item.id !== 'w2'))
    await flushPromises()

    expect(forget).toHaveBeenCalledExactlyOnceWith('u1', ['w1'])
  })

  it('removes nothing for a list this tab changed itself, or one with the same workspaces', async () => {
    screen(true)
    await shell()
    const forget = vi.spyOn(useOfflineStore(), 'forgetWorkspacesLeft').mockResolvedValue(0)
    const tree = useTreeStore()

    await tree.createWorkspace('Household')
    await tree.renameWorkspace('Home')
    tree.updateWorkspaces([{ ...tree.workspace!, role: 'editor' }])
    await flushPromises()

    expect(forget).not.toHaveBeenCalled()
  })

  it('invites the first page when there are none', async () => {
    screen(true)
    await shell('/', { pages: [] })

    expect(wrapper!.get('main').text()).toContain('You have no pages yet')
  })

  it('opens a page in the page area when it is clicked in the tree, and marks it', async () => {
    screen(true)
    const { router } = await shell()

    await wrapper!.get('[data-page-id="Work"]').trigger('click')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('page'))
    await flushPromises()

    expect(router.currentRoute.value.params.pageId).toBe('Work')
    await vi.waitFor(() =>
      expect(
        (wrapper!.get('[data-testid="page-title"]').element as HTMLTextAreaElement).value,
      ).toBe('Work'),
    )
    expect(wrapper!.get('[data-page-id="Work"]').attributes('aria-selected')).toBe('true')
  })

  it('opens the branches above the page that is open, so it can be seen in the tree', async () => {
    screen(true)
    await shell('/p/Ideas')

    await vi.waitFor(() => expect(wrapper!.find('[data-page-id="Ideas"]').exists()).toBe(true))
    expect(wrapper!.get('[data-page-id="Ideas"]').attributes('aria-selected')).toBe('true')
  })

  it('counts what is in the trash next to its link', async () => {
    screen(true)
    await shell('/', { pages, trash: outline(['Old', 'Older']) })

    expect(wrapper!.get('[data-testid="trash-count"]').text()).toBe('2')
  })

  it('shows no count for an empty trash', async () => {
    screen(true)
    await shell()

    expect(wrapper!.find('[data-testid="trash-count"]').exists()).toBe(false)
  })

  it('does not offer to create pages to a viewer', async () => {
    screen(true)
    await shell('/', { pages, role: 'viewer' })

    expect(wrapper!.find('aside').text()).not.toContain('New page')
    expect(wrapper!.find('main').text()).not.toContain('New page')
  })

  it('speaks Dutch when the page is Dutch', async () => {
    screen(true)
    await shell('/', { pages }, 'nl')

    expect(wrapper!.get('main h1').text()).toBe('Welkom')
    expect(wrapper!.get('aside [data-testid="add-menu-button"]').attributes('aria-label')).toBe(
      'Toevoegen',
    )
    expect(wrapper!.get('aside').text()).toContain('Prullenbak')
  })
})

describe('AppShell and the address of a folder (run 2.10c)', () => {
  const list = pages.map((page) =>
    page.id === 'Notes' ? { ...page, kind: 'folder' as const } : page,
  )
  const row = (id: string) =>
    wrapper!.element.parentElement!.querySelector(`[data-page-id="${id}"]`)

  it('shows it in the list, and leaves what is open', async () => {
    screen(true)
    const { router } = await shell('/trash', { pages: list })

    await router.push('/p/Notes')
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('trash')
    expect(row('Notes')!.getAttribute('aria-selected')).toBe('true')
    expect(row('Ideas')).not.toBeNull()
  })

  it('goes to the list for it on a narrow screen, and back to the page with the link', async () => {
    screen(false)
    const { router } = await shell('/p/Work', { pages: list })
    expect(row('Notes')).toBeNull()

    await router.push('/p/Notes')
    await vi.waitFor(() => expect(row('Ideas')).not.toBeNull())

    expect(router.currentRoute.value.name).toBe('home')
    expect(row('Notes')!.getAttribute('aria-selected')).toBe('true')
    expect(useTreeStore().selectedFolder?.id).toBe('Notes')
  })

  it('goes to the start page when the app begins with it', async () => {
    screen(true)
    const { router } = await shell('/p/Notes', { pages: list })
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))

    expect(row('Notes')!.getAttribute('aria-selected')).toBe('true')
    expect(row('Ideas')).not.toBeNull()
  })

  it('makes a new page in it with the shortcut, and keeps it selected; another page lets go of it', async () => {
    screen(true)
    const { router, server } = await shell('/', { pages: list })
    const tree = useTreeStore()
    tree.selectFolder('Notes')
    const made = {
      id: 'new',
      parentId: 'Notes',
      title: '',
      sortKey: 'z',
      version: 1,
      updatedAt: '',
    }
    server.setPages([...list, made])

    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'n', ctrlKey: true, altKey: true }))
    await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/p/new'))

    expect(server.writes()[0]!.body).toMatchObject({ parentId: 'Notes' })
    expect(tree.selectedFolder?.id).toBe('Notes')

    await router.push('/p/Work')
    await flushPromises()
    expect(tree.selectedFolder).toBeNull()
  })
})

describe('AppShell when the pages cannot be loaded', () => {
  it('says so and tries again on request', async () => {
    screen(true)
    const server = fakeTree({ pages })
    const failing = server.fetch.getMockImplementation()!
    let fail = true
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      fail && String(input) === '/api/workspaces'
        ? jsonResponse(500, { code: 'server_error' })
        : failing(input, init),
    )
    const mounted = await mountAt(RouterView, '/')
    wrapper = mounted.wrapper
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="shell-load-error"]').exists()).toBe(true),
    )

    expect(wrapper!.get('[data-testid="shell-load-error"]').text()).toContain(
      'The pages could not be loaded.',
    )

    fail = false
    await wrapper!.get('[data-testid="shell-load-error"] button').trigger('click')
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="shell-load-error"]').exists()).toBe(false),
    )
    await vi.waitFor(() => expect(wrapper!.findAll('[role="treeitem"]').length).toBe(2))
  })
})

describe('AppShell while the workspace is still loading', () => {
  /** The shell with the list of workspaces held back until `answer` is called. */
  async function loadingShell(list?: unknown[], path = '/') {
    const server = fakeTree({ pages })
    const answers = server.fetch.getMockImplementation()!
    let answer = () => {}
    const held = new Promise<void>((resolve) => (answer = resolve))
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== '/api/workspaces') return answers(input, init)
      await held
      return list ? jsonResponse(200, list) : answers(input, init)
    })
    wrapper = (await mountAt(RouterView, path, 'en', { attach: true })).wrapper
    await flushPromises()
    return answer
  }
  const searchField = () =>
    document.body.querySelector<HTMLInputElement>('[data-testid="search-input"]')
  const pressSearch = () =>
    window.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, cancelable: true }),
    )

  it('has the search field in the sidebar at once, and lets it be used once there is a workspace', async () => {
    screen(true)
    const answer = await loadingShell()
    expect(searchField()!.disabled).toBe(true)

    answer()
    await vi.waitFor(() => expect(searchField()!.disabled).toBe(false))
  })

  it('offers the search in the header of a phone only once there is a workspace', async () => {
    screen(false)
    const answer = await loadingShell(undefined, '/tags')
    const button = () => wrapper!.get<HTMLButtonElement>('[data-testid="search-open"]')
    expect(button().element.disabled).toBe(true)

    answer()
    await vi.waitFor(() => expect(button().element.disabled).toBe(false))
    await button().trigger('click')
    await vi.waitFor(() => expect(document.activeElement).toBe(searchField()))
  })

  it('keeps the shortcut from the browser meanwhile, and goes to the field with it afterwards', async () => {
    screen(true)
    const answer = await loadingShell()

    // False: the app took the key, so the browser does not open a search of its own.
    expect(pressSearch()).toBe(false)
    await flushPromises()
    expect(document.activeElement).not.toBe(searchField())

    answer()
    await vi.waitFor(() => expect(useTreeStore().workspace).not.toBeNull())
    pressSearch()
    await flushPromises()
    expect(document.activeElement).toBe(searchField())
  })

  it('does not offer the search to someone without any workspace', async () => {
    screen(true)
    const answer = await loadingShell([])

    answer()
    await vi.waitFor(() => expect(useTreeStore().listedIds).toEqual([]))
    await flushPromises()

    expect(searchField()!.disabled).toBe(true)
  })
})

describe('AppShell on a narrow screen', () => {
  const at = <T extends HTMLElement>(testId: string) =>
    wrapper!.find<T>(`[data-testid="${testId}"]`)
  const row = (id: string) => wrapper!.find<HTMLElement>(`[data-page-id="${id}"]`)
  const rows = () =>
    wrapper!.findAll('[role="treeitem"]').map((el) => el.attributes('data-page-id'))
  /** The list stays in the app once it was there: out of sight while another screen is open. */
  const listShown = () => at('home-list').exists() && !at('home-list').classes('hidden')
  const withFolder = pages.map((page) =>
    page.id === 'Notes' ? { ...page, kind: 'folder' as const } : page,
  )
  function phone(path = '/', options?: Parameters<typeof shell>[1]) {
    screen(false)
    return shell(path, options, 'en', true)
  }
  async function press(testId: string) {
    await at(testId).trigger('click')
    await flushPromises()
  }

  it('has the list of pages as its home screen, with the app’s name and the search above it', async () => {
    await phone()

    expect(listShown()).toBe(true)
    expect(rows()).toEqual(['Notes', 'Work'])
    expect(wrapper!.get('main h1').text()).toBe('Pages')
    expect(wrapper!.find('aside').exists()).toBe(false)
    expect(wrapper!.get('header').text()).toContain('Inkpact')
    expect(wrapper!.find('header [data-testid="search-open"]').exists()).toBe(true)
    // There is nothing to go back to. The workspaces are in the account menu, and the field comes when it is asked for.
    expect(at('back').exists()).toBe(false)
    expect(at('workspace-name').exists()).toBe(false)
    expect(at('search-input').exists()).toBe(false)
  })

  describe('the search in the top bar', () => {
    const field = () => wrapper!.find<HTMLInputElement>('header [data-testid="search-input"]')

    it('takes the place of the app’s name, and gives it back with the arrow', async () => {
      await phone()
      await press('search-open')

      expect(document.activeElement).toBe(field().element)
      expect(wrapper!.get('header').text()).not.toContain('Inkpact')
      expect(at('search-open').exists()).toBe(false)

      await field().setValue('work')
      await flushPromises()
      expect(rows()).toEqual(['Work'])
      await press('search-close')
      expect(field().exists()).toBe(false)
      expect(rows()).toEqual(['Notes', 'Work'])
      expect(document.activeElement).toBe(at('search-open').element)
    })

    it('stays when it is emptied to type something else, and goes with Escape', async () => {
      await phone()
      await press('search-open')
      await field().setValue('work')
      await press('search-clear')
      expect(field().element.value).toBe('')
      expect(document.activeElement).toBe(field().element)

      await field().trigger('keydown', { key: 'Escape' })
      await flushPromises()
      expect(field().exists()).toBe(false)
      expect(document.activeElement).toBe(at('search-open').element)
    })

    it('comes at once from a page, and is gone on the next visit when nothing was typed', async () => {
      const { router } = await phone('/p/Work')
      await press('search-open')
      await vi.waitFor(() => expect(document.activeElement).toBe(field().element))

      await router.push('/todos')
      await flushPromises()
      expect(field().exists()).toBe(false)
      await press('bar-pages')
      await vi.waitFor(() => expect(listShown()).toBe(true))
      expect(field().exists()).toBe(false)
      expect(wrapper!.get('header').text()).toContain('Inkpact')
    })
  })

  it('opens a page in the place of the list, and goes back to the list with the arrow', async () => {
    const { router } = await phone()
    const before = row('Work').element

    await row('Work').trigger('click')
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Work'))
    await vi.waitFor(() =>
      expect((at('page-title').element as HTMLTextAreaElement).value).toBe('Work'),
    )
    expect(listShown()).toBe(false)
    expect(wrapper!.get('header').text()).not.toContain('Inkpact')
    expect(at('back').attributes('aria-label')).toBe('Back')

    await press('back')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(listShown()).toBe(true)
    // The same list, and not one that is made again.
    expect(row('Work').element).toBe(before)
  })

  it('has the pages opened last on top of the list, and not in a search', async () => {
    await phone('/', { pages, recent: [{ pageId: 'Ideas', openedAt: '2027-01-01T10:00:00Z' }] })
    const opened = () => at('recent-pages').findAll('a')
    await vi.waitFor(() => expect(opened().map((link) => link.text())).toEqual(['Ideas']))

    await row('Work').trigger('click')
    await vi.waitFor(() => expect(at('page-title').exists()).toBe(true))
    await press('back')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    await vi.waitFor(() => expect(opened().map((link) => link.text())).toEqual(['Work', 'Ideas']))

    await press('search-open')
    await at('search-input').setValue('wo')
    await flushPromises()
    expect(at('recent-pages').exists()).toBe(false)
  })

  it('lights the page that someone comes back from, wherever it is in the lists, and for a moment', async () => {
    const { router } = await phone('/', { pages, favorites: ['Work'] })
    const lit = () =>
      wrapper!.findAll('.animate-landed').map((el) => el.element.closest('nav, [role="tree"]'))
    const favorites = at('favorites').element
    expect(lit()).toEqual([])

    await row('Work').trigger('click')
    await vi.waitFor(() => expect(at('page-title').exists()).toBe(true))
    await press('back')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(lit()).toEqual([favorites, row('Work').element.closest('[role="tree"]')])
    await vi.waitFor(() => expect(lit()).toEqual([]), { timeout: 3_000 })

    // Back from a screen that is no page, and on the way to the search, nothing is lit.
    await router.push('/tags')
    await press('bar-pages')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(lit()).toEqual([])
    await router.push('/p/Work')
    await press('search-open')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(lit()).toEqual([])
  })

  it('opens the branches above a page that was left for the list before the tree was there', async () => {
    screen(false)
    fakeTree({ pages })
    const answer = globalThis.fetch
    let release = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    vi.stubGlobal('fetch', async (...request: Parameters<typeof fetch>) => {
      if (String(request[0]).endsWith('/pages')) await held
      return answer(...request)
    })
    const mounted = await mountAt(RouterView, '/p/Ideas', 'en', { attach: true })
    wrapper = mounted.wrapper
    await flushPromises()

    await press('bar-pages')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(rows()).toEqual([])
    release()
    await vi.waitFor(() => expect(rows()).toEqual(['Notes', 'Ideas', 'Work']))
  })

  it('shows the list as it was left: its open branches, its search and its place', async () => {
    const { router } = await phone()
    await wrapper!.get('[data-page-id="Notes"] button').trigger('click')
    expect(rows()).toEqual(['Notes', 'Ideas', 'Work'])
    at('home-list-scroller').element.scrollTop = 120

    await row('Work').trigger('click')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('page'))
    // As a browser does with what is out of sight.
    at('home-list-scroller').element.scrollTop = 0
    await press('back')
    await vi.waitFor(() => expect(listShown()).toBe(true))

    expect(rows()).toEqual(['Notes', 'Ideas', 'Work'])
    expect(at('home-list-scroller').element.scrollTop).toBe(120)

    await press('search-open')
    await at('search-input').setValue('ide')
    await flushPromises()
    await row('Ideas').trigger('click')
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Ideas'))
    await press('back')
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(at<HTMLInputElement>('search-input').element.value).toBe('ide')
  })

  it.each([
    ['/', 'bar-pages', 'page', false],
    ['/p/Notes', 'bar-pages', 'true', true],
    ['/trash', 'bar-pages', 'true', true],
    ['/todos', 'todos', 'page', false],
    ['/tags', 'tags', 'page', false],
    ['/settings', null, null, true],
  ] as const)(
    'has the bar on %s, which says where that is, and an arrow only where there is a way back',
    async (path, entry, says, arrow) => {
      await phone(path)

      const marked = at('bottom-bar').findAll('[aria-current]')
      expect(marked.map((el) => el.attributes('aria-current'))).toEqual(says ? [says] : [])
      if (entry === 'bar-pages') expect(marked[0]!.attributes('data-testid')).toBe(entry)
      else if (entry) expect(marked[0]!.attributes('href')).toBe(`/${entry}`)
      expect(at('back').exists()).toBe(arrow)
    },
  )

  it('slides the bar away as a page is scrolled down, and has it on the next screen and for the Tab key', async () => {
    const { router } = await phone('/p/Notes')
    const main = wrapper!.get('#main')
    Object.defineProperty(main.element, 'clientHeight', { value: 600 })
    Object.defineProperty(main.element, 'scrollHeight', { value: 3000 })
    const away = () => at('bottom-bar').attributes('data-away') !== undefined
    async function scrollTo(top: number) {
      main.element.scrollTop = top
      await main.trigger('scroll')
    }
    expect(away()).toBe(false)

    await scrollTo(300)
    expect(away()).toBe(true)
    await scrollTo(250)
    expect(away()).toBe(false)

    await scrollTo(400)
    expect(away()).toBe(true)
    at('bar-pages').element.focus()
    await flushPromises()
    expect(away()).toBe(false)

    await scrollTo(600)
    await router.push('/p/Work')
    await flushPromises()
    expect(away()).toBe(false)
  })

  it('goes to the list with Pages from any screen, and in the list to its start', async () => {
    const { router } = await phone('/tags')
    expect(listShown()).toBe(false)

    await press('bar-pages')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(listShown()).toBe(true)

    await press('search-open')
    await at('search-input').setValue('work')
    await flushPromises()
    expect(rows()).toEqual(['Work'])
    await press('bar-pages')
    expect(rows()).toEqual(['Notes', 'Work'])
    expect(at('search-input').exists()).toBe(false)
  })

  it('has the lists and the person in the bar, with how many to-dos are overdue', async () => {
    const [first, ...rest] = pages
    await phone('/', {
      pages: [{ ...first!, isTodo: true, dueAt: '2020-01-06T09:30:00Z' }, ...rest],
    })

    const bar = at('bottom-bar')
    expect(bar.attributes('aria-label')).toBe('Pages, to-dos, tags and account')
    expect(bar.findAll('a').map((link) => link.attributes('href'))).toEqual([
      '/',
      '/todos',
      '/tags',
    ])
    expect(bar.get('[data-testid="todos-overdue-count"]').text()).toBe('1')
    expect(bar.get('a[href="/todos"] .sr-only').text()).toContain('1')
    expect(bar.get('[data-testid="user-name"]').text()).toBe('Jos')
  })

  it('has the trash at the end of the list, with how many pages are in it', async () => {
    const { router } = await phone('/', { pages, trash: outline(['Old', 'Older']) })

    const link = wrapper!.get('[data-testid="home-list"] a[href="/trash"]')
    expect(link.get('[data-testid="trash-count"]').text()).toBe('2')
    await link.trigger('click')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('trash'))
    await flushPromises()

    expect(listShown()).toBe(false)
  })

  describe('the + in the bar', () => {
    const made = { id: 'new', title: '', sortKey: 'z', version: 1, updatedAt: '' }
    async function add(kind: 'page' | 'todo' | 'folder') {
      await press('add-menu-button')
      document.body.querySelector<HTMLElement>(`[data-testid="add-${kind}"]`)!.click()
      await flushPromises()
    }
    /** Without the visit that the page view records once the page is open. */
    const created = (server: ReturnType<typeof fakeTree>) =>
      server.writes().filter((write) => !write.path.endsWith('/visit'))

    it('offers a page, a to-do and a folder', async () => {
      await phone()
      await press('add-menu-button')

      const items = [...document.body.querySelectorAll('[role="menuitem"]')]
      expect(items.map((el) => el.textContent?.trim())).toEqual([
        'PageText, lists and pictures',
        'To-doWith a due date and a reminder',
        'FolderTo put other pages in',
      ])
    })

    it.each([
      ['page', {}],
      ['todo', { isTodo: true }],
    ] as const)('makes a %s and opens it, to type its title', async (kind, extra) => {
      const { server, router } = await phone()
      server.setPages([...pages, { ...made, parentId: null }])

      await add(kind)
      await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('new'))
      await vi.waitFor(() => expect(document.activeElement).toBe(at('page-title').element))

      expect(created(server)).toEqual([
        {
          method: 'POST',
          path: '/api/workspaces/w1/pages',
          body: { title: '', parentId: null, afterId: null, beforeId: null, ...extra },
        },
      ])
    })

    it.each(['/', '/p/Work'])('makes a folder from %s, and names it in the list', async (path) => {
      const { server, router } = await phone(path)
      server.setPages([...pages, { ...made, parentId: null, kind: 'folder' }])

      await add('folder')
      await vi.waitFor(() => expect(row('new').find('input').exists()).toBe(true))

      expect(router.currentRoute.value.name).toBe('home')
      expect(listShown()).toBe(true)
      expect(document.activeElement).toBe(row('new').get('input').element)
      expect(created(server)).toMatchObject([{ body: { parentId: null, kind: 'folder' } }])
    })

    it('puts it in the folder that is selected in the list, and from a page beside that page', async () => {
      const { server, router } = await phone('/', { pages: withFolder })
      useTreeStore().selectFolder('Notes')
      await flushPromises()
      server.setPages([...withFolder, { ...made, parentId: 'Notes' }])
      await add('page')
      await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('new'))

      await router.push('/p/Ideas')
      await flushPromises()
      await add('page')
      await vi.waitFor(() => expect(created(server)).toHaveLength(2))
      expect(created(server).map((write) => write.body)).toMatchObject([
        { parentId: 'Notes' },
        { parentId: 'Notes' },
      ])

      // A page at the top level has no folder around it.
      await router.push('/p/Work')
      await flushPromises()
      await add('todo')
      await vi.waitFor(() => expect(created(server)).toHaveLength(3))
      expect(created(server)[2]!.body).toMatchObject({ parentId: null, isTodo: true })
    })

    it('is not there for a viewer', async () => {
      await phone('/', { pages, role: 'viewer' })

      expect(at('add-menu-button').exists()).toBe(false)
      expect(wrapper!.text()).not.toContain('New page')
    })
  })

  describe('the open page’s buttons', () => {
    const bar = () => wrapper!.find('[data-testid="page-bar"]')
    const inBar = (testId: string) => bar().find(`[data-testid="${testId}"]`)
    const inPage = (testId: string) => wrapper!.find(`main [data-testid="${testId}"]`)
    const buttons = ['favorite-toggle', 'page-todo-toggle', 'history-open', 'page-share']

    async function openPage() {
      await shell('/p/Notes')
      await vi.waitFor(() =>
        expect(wrapper!.find('[data-testid="history-open"]').exists()).toBe(true),
      )
    }

    it('are in the bar, with the share button as an icon that keeps its name', async () => {
      screen(false)
      await openPage()

      for (const button of [...buttons, 'sync-status']) {
        expect(inBar(button).exists(), button).toBe(true)
        expect(inPage(button).exists(), button).toBe(false)
      }
      expect(inBar('page-share').text()).toBe('')
      expect(inBar('page-share').attributes('aria-label')).toBe('Share “Notes”')
    })

    it('stay above the title on a wide screen', async () => {
      screen(true)
      await openPage()

      expect(bar().exists()).toBe(false)
      for (const button of [...buttons, 'sync-status'])
        expect(inPage(button).exists(), button).toBe(true)
      expect(inPage('page-share').text()).toBe('Share')
    })

    it('leave the bar with the page', async () => {
      screen(false)
      const { router } = await shell('/p/Notes')
      await vi.waitFor(() => expect(inBar('history-open').exists()).toBe(true))

      await router.push('/')
      await vi.waitFor(() => expect(bar().element.children).toHaveLength(0))
    })

    it('come back in the new bar after the app was offline, which has none', async () => {
      screen(false)
      await openPage()
      const online = vi.spyOn(navigator, 'onLine', 'get')

      // Twice: the bar is another element each time.
      for (let round = 0; round < 2; round++) {
        online.mockReturnValue(false)
        window.dispatchEvent(new Event('offline'))
        await flushPromises()
        expect(bar().exists()).toBe(false)
        // The words are back on the page, where there is room for them.
        expect(inPage('sync-status').exists()).toBe(true)

        online.mockReturnValue(true)
        window.dispatchEvent(new Event('online'))
        await vi.waitFor(() => expect(inBar('history-open').exists()).toBe(true))
        expect(inBar('sync-status').exists()).toBe(true)
        expect(inPage('sync-status').exists()).toBe(false)
      }
      vi.restoreAllMocks()
    })
  })

  describe('the workspace', () => {
    const club = {
      summary: {
        id: 'w2',
        name: 'Club',
        role: 'viewer' as const,
        createdAt: '2026-03-01T00:00:00Z',
      },
      pages: outline(['Agenda']),
    }
    const dialog = () =>
      document.body.querySelector<HTMLElement>('[data-testid="workspace-dialog"]')
    const choices = () => [
      ...dialog()!.querySelectorAll<HTMLElement>('[data-testid="workspace-choice"]'),
    ]
    async function openPicker(path = '/') {
      const mounted = await phone(path, { pages, otherWorkspaces: [club] })
      await press('user-name')
      const item = document.body.querySelector<HTMLElement>('[data-testid="workspace-switcher"]')!
      expect(item.textContent?.replace(/\s+/g, '')).toBe('WorkspacePrivate')
      item.click()
      await flushPromises()
      return mounted
    }

    it.each(['/', '/todos'])(
      'is in the account menu on %s, and opens a dialog with all of them',
      async (path) => {
        await openPicker(path)

        expect(choices().map((el) => el.textContent?.replace(/\s+/g, ''))).toEqual([
          'ClubViewer',
          'PrivateOwner',
        ])
        expect(choices().map((el) => el.getAttribute('aria-current'))).toEqual([null, 'true'])
      },
    )

    it('opens another one, and shows its pages', async () => {
      const { server } = await openPicker()

      choices()[0]!.click()

      await vi.waitFor(() => expect(useTreeStore().workspace?.id).toBe('w2'))
      await flushPromises()
      expect(dialog()).toBeNull()
      expect(rows()).toEqual(['Agenda'])
      // The pages opened last are this workspace's: read after those of the other one were cleared.
      expect(server.fetch.mock.calls.map(([path]) => String(path))).toContain(
        '/api/workspaces/w2/recent',
      )
      await vi.waitFor(() => expect(useRecentStore().loaded).toBe(true))
    })

    it('changes nothing when the open one is chosen again', async () => {
      await openPicker()

      choices()[1]!.click()
      await flushPromises()

      expect(dialog()).toBeNull()
      expect(listShown()).toBe(true)
      expect(useTreeStore().workspace?.id).toBe('w1')
    })

    it('makes a new one and opens it', async () => {
      await openPicker()

      dialog()!.querySelector<HTMLElement>('[data-testid="workspace-new"]')!.click()
      await flushPromises()
      const field = document.getElementById('new-workspace-name') as HTMLInputElement
      field.value = 'Household'
      field.dispatchEvent(new Event('input'))
      field.form!.dispatchEvent(new Event('submit'))

      await vi.waitFor(() => expect(useTreeStore().workspace?.name).toBe('Household'))
      await flushPromises()
      expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    })
  })

  it('shows the notice of a page that was trashed above the bar, and puts it back with Undo', async () => {
    const { server } = await phone()

    useNotificationsStore().post({ type: 'trashed', pageId: 'Work', title: 'Work' })
    await flushPromises()
    const notice = wrapper!.get('[data-notice-id]')
    await notice
      .findAll('button')
      .find((button) => button.text() === 'Undo')!
      .trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([{ method: 'POST', path: '/api/pages/Work/restore', body: {} }])
    expect(listShown()).toBe(true)
  })

  it('has no list and no bar without a connection, and has them again after it', async () => {
    await phone()
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
    window.dispatchEvent(new Event('offline'))
    await flushPromises()
    expect(at('home-list').exists()).toBe(false)
    expect(at('bottom-bar').exists()).toBe(false)

    online.mockReturnValue(true)
    window.dispatchEvent(new Event('online'))
    await vi.waitFor(() => expect(listShown()).toBe(true))
    expect(at('bottom-bar').exists()).toBe(true)
    vi.restoreAllMocks()
  })
})

describe('AppShell for keyboards and screen readers', () => {
  it('has a skip link first, which takes the focus to the page', async () => {
    screen(true)
    await shell()

    const link = wrapper!.get('[data-testid="skip-link"]')
    expect(wrapper!.element.firstElementChild).toBe(link.element)
    expect(link.text()).toBe('Skip to the page')
    const main = wrapper!.get('main').element as HTMLElement
    const focus = vi.spyOn(main, 'focus')

    await link.trigger('click')

    expect(focus).toHaveBeenCalled()
  })

  it('says which page opened, once, and nothing on other screens', async () => {
    screen(true)
    const { router } = await shell()
    const announcer = () => wrapper!.get('[data-testid="announcer"]')
    expect(announcer().text()).toBe('')

    await router.push('/p/Work')
    await flushPromises()
    expect(announcer().text()).toBe('Opened: Work')

    await router.push('/trash')
    await flushPromises()
    expect(announcer().text()).toBe('')
  })

  it('says a page in the trash too, which the live tree does not hold', async () => {
    screen(true)
    const old = { ...pages[2]!, id: 'Old', title: 'Old plans', parentId: null }
    const { router } = await shell('/', { pages, trash: [old] })

    await router.push('/p/Old')
    await flushPromises()

    expect(wrapper!.get('[data-testid="announcer"]').text()).toBe('Opened: Old plans')
  })

  it('says a second page with the same title again: the text is cleared first, so it changes', async () => {
    screen(true)
    const blank = (id: string) => ({ ...pages[2]!, id, title: '', parentId: null })
    const { router } = await shell('/', { pages: [...pages, blank('A'), blank('B')] })
    await router.push('/p/A')
    await flushPromises()
    const announcer = wrapper!.get('[data-testid="announcer"]').element
    expect(announcer.textContent).toBe('Opened: Untitled')

    const said: string[] = []
    const observer = new MutationObserver(() => said.push(announcer.textContent ?? ''))
    observer.observe(announcer, { childList: true, characterData: true, subtree: true })
    await router.push('/p/B')
    await flushPromises()
    observer.disconnect()

    expect(said).toEqual(['', 'Opened: Untitled'])
  })

  it('says it in Dutch', async () => {
    screen(true)
    const { router } = await shell('/', { pages }, 'nl')

    expect(wrapper!.get('[data-testid="skip-link"]').text()).toBe('Ga naar de pagina')
    await router.push('/p/Notes')
    await flushPromises()
    expect(wrapper!.get('[data-testid="announcer"]').text()).toBe('Geopend: Notes')
  })
})

describe('the key that goes to the list of pages and back', () => {
  const press = (key: string, more: KeyboardEventInit = {}) => {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...more })
    document.activeElement!.dispatchEvent(event)
    return flushPromises().then(() => event.defaultPrevented)
  }
  const row = () => document.activeElement?.getAttribute('data-page-id')
  const open = async (wide: boolean, path: string) => {
    screen(wide)
    const mounted = await shell(path, { pages }, 'en', true)
    await flushPromises()
    return mounted
  }

  it('lands on the page that is open, also in a branch that is closed, and goes back', async () => {
    await open(true, '/p/Ideas')
    useTreeStore().setExpanded('Notes', false)
    const title = wrapper!.get<HTMLElement>('main [data-testid="page-title"]').element
    title.focus()

    expect(await press('F6')).toBe(true)
    expect(row()).toBe('Ideas')
    await press('F6')
    expect(document.activeElement).toBe(title)

    // Escape does the same, from any row.
    await press('F6')
    await press('ArrowDown')
    expect(row()).toBe('Work')
    await press('Escape')
    expect(document.activeElement).toBe(title)
  })

  it('goes to the caret in the text, and to the text when the person was nowhere yet', async () => {
    // The editor itself is not made here: keyboard.spec.ts has the real caret.
    await open(true, '/')
    const text = document.body.appendChild(document.createElement('div'))
    text.tabIndex = 0
    const focus = vi.fn(() => text.focus())
    const stop = registerText({ element: () => text, focus })

    await press('F6')
    expect(row()).toBe('Notes')
    await press('F6')
    expect(focus).toHaveBeenCalledOnce()
    expect(document.activeElement).toBe(text)
    stop()

    await press('F6')
    await press('F6')
    expect(document.activeElement?.id).toBe('main')
  })

  it('takes the selection off a folder first with Escape', async () => {
    screen(true)
    const folder = pages.map((page) =>
      page.id === 'Notes' ? { ...page, kind: 'folder' as const } : page,
    )
    await shell('/', { pages: folder }, 'en', true)
    const tree = useTreeStore()
    await press('F6')
    tree.selectFolder('Notes')
    await flushPromises()

    await press('Escape')
    expect(tree.selectedFolder).toBeNull()
    expect(row()).toBe('Notes')
    await press('Escape')
    expect(document.activeElement?.id).toBe('main')
  })

  it('stays where it is in a dialog, and leaves F6 with Ctrl, Alt or Cmd alone', async () => {
    await open(true, '/')
    useSearchStore().showHelp()
    await vi.waitFor(() =>
      expect(document.activeElement?.closest('[data-testid="shortcut-dialog"]')).not.toBeNull(),
    )
    const inDialog = document.activeElement
    expect(await press('F6')).toBe(false)
    expect(document.activeElement).toBe(inDialog)
    await press('Escape')

    for (const modifier of [{ ctrlKey: true }, { altKey: true }, { metaKey: true }])
      expect(await press('F6', modifier)).toBe(false)
  })

  it('goes from the search to the list, and brings that back when tags are looked for', async () => {
    await open(true, '/p/Ideas')
    await press('k', { ctrlKey: true, altKey: true, code: 'KeyK' })
    expect(document.querySelector('[data-testid="search-commands"]')).not.toBeNull()
    await press('F6')
    await vi.waitFor(() => expect(row()).toBe('Ideas'))
    expect(document.querySelector('[data-testid="search-commands"]')).toBeNull()
  })

  it('goes to the list on a narrow screen, to the page that was open, and back to that page', async () => {
    await open(false, '/p/Ideas')
    const path = () => wrapper!.vm.$route.path

    await press('F6')
    await vi.waitFor(() => expect(row()).toBe('Ideas'))
    expect(path()).toBe('/')
    await press('F6')
    await vi.waitFor(() => expect(path()).toBe('/p/Ideas'))
    // What had the focus is out of sight. The next Tab starts at the page.
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('main'))
  })
})

describe('a link that goes away with its view', () => {
  it('leaves the focus at the view that came', async () => {
    screen(true)
    const { router } = await shell('/tags', { pages }, 'en', true)
    const link = wrapper!.get('main').element.appendChild(document.createElement('a'))
    link.href = '#'
    link.focus()
    link.remove()

    await router.push('/trash')
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('main'))
  })

  it('takes the focus from nothing else', async () => {
    screen(true)
    const { router } = await shell('/', { pages }, 'en', true)
    const row = wrapper!.get<HTMLElement>('[data-page-id="Work"]').element
    row.focus()

    await router.push('/p/Work')
    await flushPromises()
    expect(document.activeElement).toBe(row)
  })
})

describe('another language', () => {
  it('goes to the mails of the account as well', async () => {
    screen(true)
    const { i18n } = await shell()
    const follow = vi.spyOn(useAccountMailStore(), 'followLanguage').mockResolvedValue()

    i18n.global.locale.value = 'nl'
    await flushPromises()

    expect(follow).toHaveBeenCalledExactlyOnceWith('nl')
  })
})
