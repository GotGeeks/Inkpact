import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { useAccountMailStore } from '../stores/accountMail'
import { RouterView } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { jsonResponse, mountAt } from '../testing/helpers'
import { useNotificationsStore } from '../stores/notifications'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'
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
) {
  const server = fakeTree(options)
  const mounted = await mountAt(RouterView, path, locale)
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
    expect(wrapper!.find('[aria-label="Open the page list"]').exists()).toBe(false)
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

  it('keeps the sidebar and search while the sync socket reconnects, and leaves them only when the browser is offline', async () => {
    screen(true)
    await shell()
    useSyncStore().connection = 'offline'
    await flushPromises()

    expect(wrapper!.find('aside').exists()).toBe(true)
    expect(wrapper!.text()).not.toContain('Offline mode')
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }))
    await flushPromises()
    expect(document.body.querySelector('[data-testid="search-dialog"]')).not.toBeNull()
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
    await flushPromises()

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
    expect(wrapper!.get('aside').text()).toContain('Nieuwe pagina')
    expect(wrapper!.get('aside').text()).toContain('Prullenbak')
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
  async function loadingShell(list?: unknown[]) {
    const server = fakeTree({ pages })
    const answers = server.fetch.getMockImplementation()!
    let answer = () => {}
    const held = new Promise<void>((resolve) => (answer = resolve))
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== '/api/workspaces') return answers(input, init)
      await held
      return list ? jsonResponse(200, list) : answers(input, init)
    })
    wrapper = (await mountAt(RouterView, '/')).wrapper
    await flushPromises()
    return answer
  }
  const searchDialog = () => document.body.querySelector('[data-testid="search-dialog"]')
  const pressSearch = () =>
    window.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, cancelable: true }),
    )

  it.each([
    ['the sidebar', true, 'search-row'],
    ['the header of a phone', false, 'search-open'],
  ])('offers the search in %s only once there is a workspace', async (_, wide, testId) => {
    screen(wide)
    const answer = await loadingShell()
    const button = () => wrapper!.get<HTMLButtonElement>(`[data-testid="${testId}"]`)
    expect(button().element.disabled).toBe(true)

    answer()
    await vi.waitFor(() => expect(button().element.disabled).toBe(false))
    await button().trigger('click')
    await flushPromises()

    expect(searchDialog()).not.toBeNull()
  })

  it('keeps the shortcut from the browser meanwhile, and opens the search with it afterwards', async () => {
    screen(true)
    const answer = await loadingShell()

    // False: the app took the key, so the browser does not open a search of its own.
    expect(pressSearch()).toBe(false)
    await flushPromises()
    expect(searchDialog()).toBeNull()

    answer()
    await vi.waitFor(() => expect(useTreeStore().workspace).not.toBeNull())
    pressSearch()
    await flushPromises()
    expect(searchDialog()).not.toBeNull()
  })

  it('does not offer the search to someone without any workspace', async () => {
    screen(true)
    const answer = await loadingShell([])

    answer()
    await vi.waitFor(() => expect(useTreeStore().listedIds).toEqual([]))
    await flushPromises()

    expect(wrapper!.get<HTMLButtonElement>('[data-testid="search-row"]').element.disabled).toBe(
      true,
    )
  })
})

describe('AppShell on a narrow screen', () => {
  const menu = () => document.body.querySelector<HTMLElement>('[role="dialog"]')
  const inMenu = <T extends HTMLElement>(selector: string) => menu()!.querySelector<T>(selector)
  async function openMenu(options?: Parameters<typeof shell>[1]) {
    screen(false)
    const mounted = await shell('/', options)
    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()
    return mounted
  }

  it('closes the menu with its close button', async () => {
    const { router } = await openMenu()

    inMenu('button[aria-label="Close the page list"]')!.click()
    await flushPromises()

    expect(menu()).toBeNull()
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('starts on the menu itself, so that no button shows a focus ring', async () => {
    await openMenu()

    expect(document.activeElement).toBe(menu())
  })

  /** Presses + in the bar and picks one of what it offers. */
  async function add(kind: 'page' | 'todo' | 'folder') {
    inMenu('nav [data-testid="add-menu-button"]')!.click()
    await flushPromises()
    document.body.querySelector<HTMLElement>(`[data-testid="add-${kind}"]`)!.click()
  }

  it('offers a page, a to-do and a folder at the + in the bar', async () => {
    await openMenu()

    inMenu('nav [aria-label="Add"]')!.click()
    await flushPromises()

    const items = [...document.body.querySelectorAll('[role="menuitem"]')]
    expect(items.map((el) => el.textContent?.trim())).toEqual([
      'PageText, lists and pictures',
      'To-doWith a due date and a reminder',
      'FolderTo put other pages in',
    ])
  })

  it.each([
    ['todo', { isTodo: true }, []],
    ['folder', {}, [{ method: 'PATCH', path: '/api/pages/new/icon', body: { icon: '📁' } }]],
  ] as const)('makes a %s, and lets it be named in the open menu', async (kind, extra, then) => {
    const { server } = await openMenu()
    server.setPages([
      ...pages,
      { id: 'new', parentId: null, title: '', sortKey: 'z', version: 1, updatedAt: '' },
    ])

    await add(kind)
    await vi.waitFor(() => expect(inMenu('[data-page-id="new"] input')).not.toBeNull())

    // Without the visit that the page view records once the page is open.
    const [created, ...rest] = server.writes().filter((w) => !w.path.endsWith('/visit'))
    expect(created).toEqual({
      method: 'POST',
      path: '/api/workspaces/w1/pages',
      body: { title: '', parentId: null, afterId: null, beforeId: null, ...extra },
    })
    expect(rest).toMatchObject(then)
    expect(rest).toHaveLength(then.length)
  })

  it('makes a page from the bar at the bottom, and lets it be named in the open menu', async () => {
    const { server } = await openMenu()
    server.setPages([
      ...pages,
      { id: 'new', parentId: null, title: '', sortKey: 'z', version: 1, updatedAt: '' },
    ])

    await add('page')
    await vi.waitFor(() => expect(inMenu('[data-page-id="new"] input')).not.toBeNull())

    expect(server.writes()).toContainEqual({
      method: 'POST',
      path: '/api/workspaces/w1/pages',
      body: { title: '', parentId: null, afterId: null, beforeId: null },
    })
  })

  it('does not offer to create pages to a viewer', async () => {
    await openMenu({ pages, role: 'viewer' })

    expect(inMenu('[data-testid="add-menu-button"]')).toBeNull()
    expect(menu()!.textContent).not.toContain('New page')
  })

  it('has the lists and the person in the bar, with how many to-dos are overdue and pages in the trash', async () => {
    const [first, ...rest] = pages
    await openMenu({
      pages: [{ ...first!, isTodo: true, dueAt: '2020-01-06T09:30:00Z' }, ...rest],
      trash: outline(['Old', 'Older']),
    })

    const bar = inMenu('nav[aria-label="Tags, to-dos, trash and account"]')!
    expect([...bar.querySelectorAll('a')].map((link) => link.getAttribute('href'))).toEqual([
      '/tags',
      '/todos',
      '/trash',
    ])
    expect(bar.querySelector('[data-testid="todos-overdue-count"]')!.textContent).toBe('1')
    expect(bar.querySelector('a[href="/todos"] .sr-only')!.textContent).toContain('1')
    expect(bar.querySelector('[data-testid="trash-count"]')!.textContent).toBe('2')
    expect(bar.querySelector('[data-testid="user-name"]')!.textContent).toBe('Jos')
  })

  it('has a menu button instead of the sidebar, and opens the page list in a drawer', async () => {
    screen(false)
    await shell()

    expect(wrapper!.find('aside').exists()).toBe(false)
    expect(wrapper!.find('[role="tree"]').exists()).toBe(false)

    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()

    const drawer = document.body.querySelector('[role="dialog"]')
    expect(drawer).not.toBeNull()
    expect(drawer!.querySelector('[role="tree"]')).not.toBeNull()
    expect(drawer!.querySelector('[data-page-id="Work"]')).not.toBeNull()
  })

  it('closes the drawer when a page is chosen, and shows it', async () => {
    screen(false)
    const { router } = await shell()
    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()

    ;(document.body.querySelector('[role="dialog"] [data-page-id="Work"]') as HTMLElement).click()
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Work'))
    await flushPromises()

    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    await vi.waitFor(() =>
      expect(
        (wrapper!.get('[data-testid="page-title"]').element as HTMLTextAreaElement).value,
      ).toBe('Work'),
    )
  })

  it('closes the drawer when the trash is opened from it', async () => {
    screen(false)
    const { router } = await shell()
    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()

    ;(document.body.querySelector('[role="dialog"] a[href="/trash"]') as HTMLElement).click()
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('trash'))
    await flushPromises()

    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
  })

  it('stays open when a page is trashed, and shows the notice with Undo inside it', async () => {
    screen(false)
    const { server } = await shell()
    const notices = useNotificationsStore()
    const noticed = () => [...document.body.querySelectorAll('[data-notice-id]')]
    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()

    notices.post({ type: 'trashed', pageId: 'Work', title: 'Work' })
    await flushPromises()

    expect(menu()).not.toBeNull()
    expect(noticed()).toHaveLength(1)
    // Outside the dialog it could not be pressed, and a screen reader would not find it.
    expect(menu()!.contains(noticed()[0]!)).toBe(true)
    const undo = [...menu()!.querySelectorAll('button')].find(
      (el) => el.textContent?.trim() === 'Undo',
    )!
    undo.click()
    await flushPromises()
    expect(server.writes()).toEqual([{ method: 'POST', path: '/api/pages/Work/restore', body: {} }])
    expect(menu()).not.toBeNull()
  })

  it('keeps the notices when it closes, and takes over those that were there when it opens', async () => {
    screen(false)
    await shell()
    // The shell is not in the document here; the menu is.
    const inShell = () => wrapper!.element.querySelectorAll('[data-notice-id]').length
    const inMenu = () => menu()?.querySelectorAll('[data-notice-id]').length
    useNotificationsStore().post({ type: 'trashed', pageId: 'Work', title: 'Work' })
    await flushPromises()
    expect(inShell()).toBe(1)

    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()
    expect([inShell(), inMenu()]).toEqual([0, 1])

    document.body.querySelector<HTMLElement>('[data-testid="menu-close"]')!.click()
    await flushPromises()
    expect(menu()).toBeNull()
    expect(inShell()).toBe(1)
  })

  it('names the dialog for assistive technology', async () => {
    screen(false)
    await shell()

    await wrapper!.get('button[aria-label="Open the page list"]').trigger('click')
    await flushPromises()

    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('Navigation')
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
