import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import { createAppI18n } from '../i18n'
import SyncStatus from '../sync/SyncStatus.vue'
import { ChangedList, EVERY_WORKSPACE } from '../sync/protocol'
import { errorFrame, FakeSyncHub, listsFrame, treeFrame } from '../testing/fakeSyncHub'
import { jsonResponse, mountAt, signedOut, state, stubApi, type Route } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import { useAuthStore } from './auth'
import { useFavoritesStore } from './favorites'
import { useNotificationsStore } from './notifications'
import { useSharedStore } from './shared'
import { useSyncStore } from './sync'
import { useTagsStore } from './tags'
import { useTreeStore } from './tree'

const page = '0a1b2c3d-0000-4000-8000-000000000001'
const otherPage = '0a1b2c3d-0000-4000-8000-000000000002'

let hub: FakeSyncHub
let wrapper: VueWrapper | null = null

beforeEach(() => {
  hub = new FakeSyncHub()
  vi.stubGlobal('WebSocket', function () {
    return hub.createSocket()
  })
  setActivePinia(createPinia())
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.useRealTimers()
})

describe('the sync store', () => {
  it('makes the client when the first page opens, and shows live once the page is in step', async () => {
    const sync = useSyncStore()
    expect(sync.display).toBe('connecting')

    sync.open(page)
    await flushPromises()

    expect(sync.display).toBe('live')
    expect(sync.pages[page]).toEqual({
      state: 'synced',
      readOnly: false,
      unsent: false,
      firstSyncBytes: expect.any(Number),
      hasContent: false,
    })
    sync.destroy()
  })

  it('shows offline when the connection is lost, and live again after it is back', async () => {
    const sync = useSyncStore()
    sync.open(page)
    await flushPromises()

    hub.current.serverClose(1006)
    expect(sync.display).toBe('offline')
    expect(sync.pages[page]!.state).toBe('syncing')

    await vi.waitFor(() => expect(sync.display).toBe('live'), { timeout: 2000 })
    sync.destroy()
  })

  it('opens one socket for any number of pages, and forgets a page that is closed', async () => {
    const sync = useSyncStore()
    sync.open(page)
    sync.open(otherPage)
    await flushPromises()
    expect(hub.attempts).toBe(1)

    sync.close(page)
    expect(sync.pages[page]).toBeUndefined()
    expect(Object.keys(sync.pages)).toHaveLength(1)
    sync.destroy()
  })

  it('ends the socket on destroy, and starts a new one for the next page', async () => {
    const sync = useSyncStore()
    sync.open(page)
    await flushPromises()
    sync.destroy()
    expect(sync.pages).toEqual({})
    expect(hub.sockets).toHaveLength(0)

    sync.open(page)
    await flushPromises()
    expect(hub.attempts).toBe(2)
    sync.destroy()
  })

  it('checks the pages of one reconnect with one read of the workspaces', async () => {
    const user = { id: 'u1', email: 'jos@example.com', displayName: 'Jos', isAdmin: true }
    const workspace = { id: 'w1', name: 'Private', role: 'owner' }
    const detail = (id: string) => ({
      page: { id, title: 'Page', parentId: null },
      workspaceId: 'w1',
      inTrash: false,
      tags: [],
      role: 'owner',
    })
    const fetchMock = stubApi([
      state({ setupRequired: false, user, csrfToken: 't' }),
      { method: 'GET', path: '/api/workspaces', respond: () => jsonResponse(200, [workspace]) },
      { method: 'GET', path: `/api/pages/${page}`, respond: () => jsonResponse(200, detail(page)) },
      {
        method: 'GET',
        path: `/api/pages/${otherPage}`,
        respond: () => jsonResponse(200, detail(otherPage)),
      },
    ])
    await useAuthStore().load()
    const socket = vi.fn(function () {
      return hub.createSocket()
    })
    vi.stubGlobal('WebSocket', socket)
    const sync = useSyncStore()
    sync.open(page)
    sync.open(otherPage)
    await vi.waitFor(() => expect(sync.display).toBe('live'))
    // The account is a subprotocol, not part of the address a proxy logs.
    expect(socket).toHaveBeenCalledWith('ws://localhost:3000/api/sync', ['inkpact.user.u1'])

    const reads = (path: string) =>
      fetchMock.mock.calls.filter(([input]) => String(input) === path).length
    expect(reads('/api/workspaces')).toBe(1)
    expect(reads(`/api/pages/${page}`)).toBe(1)
    expect(reads(`/api/pages/${otherPage}`)).toBe(1)
    sync.destroy()
  })

  it('marks a missing page', async () => {
    hub.missing.add(page)
    const sync = useSyncStore()
    sync.open(page)
    await flushPromises()
    expect(sync.pages[page]!.state).toBe('missing')
    sync.destroy()
  })

  it('reads the workspaces again when the server ends a page, and leaves a workspace that is gone (run 2.1)', async () => {
    const user = { id: 'u1', email: 'jos@example.com', displayName: 'Jos', isAdmin: false }
    const shared = { id: 'w1', name: 'Club', role: 'editor', createdAt: '2026-03-01T00:00:00Z' }
    const own = { id: 'w2', name: 'Private', role: 'owner', createdAt: '2026-01-01T00:00:00Z' }
    let workspaces = [shared, own]
    const tree = (id: string): Route[] => [
      {
        method: 'GET',
        path: `/api/workspaces/${id}/pages`,
        respond: () => jsonResponse(200, { treeVersion: 1, pages: [] }),
      },
      { method: 'GET', path: `/api/workspaces/${id}/trash`, respond: () => jsonResponse(200, []) },
    ]
    const fetchMock = stubApi([
      state({ setupRequired: false, user, csrfToken: 't' }),
      { method: 'GET', path: '/api/workspaces', respond: () => jsonResponse(200, workspaces) },
      ...tree('w1'),
      ...tree('w2'),
      {
        method: 'GET',
        path: `/api/pages/${page}`,
        respond: () =>
          jsonResponse(200, {
            page: { id: page, title: 'Agenda', parentId: null },
            workspaceId: 'w1',
            inTrash: false,
            tags: [],
            role: 'owner',
          }),
      },
    ])
    await useAuthStore().load()
    const trees = useTreeStore()
    await trees.init()
    await trees.select('w1')
    const sync = useSyncStore()
    sync.open(page)
    await vi.waitFor(() => expect(sync.pages[page]?.state).toBe('synced'))
    const reads = () =>
      fetchMock.mock.calls.filter(([input]) => String(input) === '/api/workspaces').length
    const before = reads()

    workspaces = [own]
    hub.current.deliver(errorFrame(page, 'page_not_found'))

    await vi.waitFor(() => expect(trees.workspace?.id).toBe('w2'))
    expect(sync.pages[page]!.state).toBe('missing')
    expect(trees.workspaces.map((item) => item.id)).toEqual(['w2'])
    expect(reads()).toBe(before + 1)
    sync.destroy()
  })

  describe('the role on the page, not in the workspace (run 2.3)', () => {
    async function openWith(workspaceRole: 'viewer' | null, pageRole: 'viewer' | 'editor') {
      const user = { id: 'u1', email: 'jos@example.com', displayName: 'Jos', isAdmin: false }
      const workspace = {
        id: 'w1',
        name: 'Club',
        role: workspaceRole,
        createdAt: '2026-03-01T00:00:00Z',
      }
      const shares = [{ pageId: page, role: pageRole }]
      stubApi([
        state({ setupRequired: false, user, csrfToken: 't' }),
        { method: 'GET', path: '/api/workspaces', respond: () => jsonResponse(200, [workspace]) },
        {
          method: 'GET',
          path: '/api/workspaces/w1/pages',
          respond: () => jsonResponse(200, { treeVersion: 1, pages: [], shares }),
        },
        { method: 'GET', path: '/api/workspaces/w1/trash', respond: () => jsonResponse(200, []) },
        {
          method: 'GET',
          path: `/api/pages/${page}`,
          respond: () =>
            jsonResponse(200, {
              page: { id: page, title: 'Agenda', parentId: null },
              workspaceId: 'w1',
              inTrash: false,
              tags: [],
              role: pageRole,
            }),
        },
      ])
      await useAuthStore().load()
      const trees = useTreeStore()
      await trees.init()
      const sync = useSyncStore()
      sync.open(page)
      await vi.waitFor(() => expect(sync.pages[page]?.state).toBe('synced'))
      return { sync, trees }
    }

    it('opens a page for editing when a share gives the editor role, though the workspace gives viewer', async () => {
      const { sync, trees } = await openWith('viewer', 'editor')

      expect(sync.pages[page]!.readOnly).toBe(false)
      expect(trees.openRoles[page]).toBe('editor')
      sync.destroy()
    })

    it('opens it read-only for a viewer share, also with no role in the workspace at all', async () => {
      const { sync, trees } = await openWith(null, 'viewer')

      expect(sync.pages[page]!.readOnly).toBe(true)
      expect(trees.openRoles[page]).toBe('viewer')
      sync.destroy()
    })
  })

  it('tells the person about an error that belongs to the connection', async () => {
    const sync = useSyncStore()
    sync.open(page)
    await flushPromises()

    hub.current.deliver(errorFrame(page, 'too_many_pages'))

    expect(useNotificationsStore().notices).toMatchObject([
      { type: 'error', code: 'too_many_pages' },
    ])
    sync.destroy()
  })

  it('flags a session the server ended, after asking who is signed in', async () => {
    const fetchMock = stubApi([state(signedOut)])
    const sync = useSyncStore()
    sync.open(page)
    await flushPromises()

    hub.current.serverClose(4401, 'session_ended')

    await vi.waitFor(() => expect(sync.sessionEnded).toBe(true))
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/state', expect.anything())
    sync.destroy()
  })

  it('does not take an unreachable server for a signed-out person', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('offline')))
    vi.useFakeTimers()
    const sync = useSyncStore()
    sync.open(page)
    await vi.advanceTimersByTimeAsync(0)
    hub.refusing = true
    hub.current.serverClose(1006)

    await vi.advanceTimersByTimeAsync(5000)

    expect(sync.sessionEnded).toBe(false)
    sync.destroy()
  })

  it('asks before the tab closes only while an editable page has changes the server lacks', async () => {
    const sync = useSyncStore()
    const handle = sync.open(page)
    await flushPromises()
    const before = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(before)
    expect(before.defaultPrevented).toBe(false)

    hub.current.serverClose(1006)
    handle.doc.getText('t').insert(0, 'x')
    const during = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(during)
    expect(during.defaultPrevented).toBe(true)

    sync.destroy()
  })
})

describe('the sync pill', () => {
  it('shows each state in words, as a status for screen readers', async () => {
    const sync = useSyncStore()
    wrapper = mount(SyncStatus, { global: { plugins: [createAppI18n('en')] } })
    const pill = wrapper.get('[role="status"]')
    expect(pill.text()).toBe('Connecting…')

    sync.open(page)
    await flushPromises()
    expect(pill.text()).toBe('Live')
    expect(pill.attributes('data-state')).toBe('live')

    hub.current.serverClose(1006)
    await flushPromises()
    expect(pill.text()).toContain('Offline')
    expect(pill.attributes('data-state')).toBe('offline')
    sync.destroy()
  })

  it('says whether changes are still on their way to the server, for tests that must wait until they are there', async () => {
    const sync = useSyncStore()
    wrapper = mount(SyncStatus, { global: { plugins: [createAppI18n('en')] } })
    const pill = wrapper.get('[role="status"]')
    const handle = sync.open(page)
    await flushPromises()
    expect(pill.attributes('data-unsent')).toBe('false')

    hub.current.serverClose(1006)
    handle.doc.getText('t').insert(0, 'x')
    await flushPromises()
    expect(pill.attributes('data-unsent')).toBe('true')

    window.dispatchEvent(new Event('online'))
    await vi.waitFor(() => expect(pill.attributes('data-unsent')).toBe('false'), { timeout: 3000 })
    expect(pill.attributes('data-state')).toBe('live')
    sync.destroy()
  })

  describe('as a dot, in the bar of a narrow screen', () => {
    const words = () => wrapper!.get('[role="status"] > span:last-child')
    const dot = () => wrapper!.get('[role="status"] > span[aria-hidden]')
    const hidden = () => words().classes().includes('sr-only')

    it('is filled when all is saved and open while a change is on its way, with the words for a screen reader', async () => {
      const sync = useSyncStore()
      sync.open(page)
      wrapper = mount(SyncStatus, {
        props: { pageId: page, dotOnly: true },
        global: { plugins: [createAppI18n('en')] },
      })
      await flushPromises()
      expect(dot().classes()).toContain('bg-sync-active')
      expect(hidden()).toBe(true)
      expect(words().text()).toContain('Live')

      sync.pages[page] = { ...sync.pages[page]!, unsent: true }
      await flushPromises()
      expect(dot().classes()).toContain('border-sync-active')
      expect(dot().classes()).not.toContain('bg-sync-active')
      sync.destroy()
    })

    it('shows the words once the connection has been gone for a while, and hides them when it is back', async () => {
      vi.useFakeTimers()
      try {
        const sync = useSyncStore()
        wrapper = mount(SyncStatus, {
          props: { dotOnly: true },
          global: { plugins: [createAppI18n('en')] },
        })
        expect(hidden()).toBe(true)

        await vi.advanceTimersByTimeAsync(1000)
        expect(hidden()).toBe(false)
        expect(words().text()).toBe('Connecting…')

        sync.open(page)
        await vi.advanceTimersByTimeAsync(50)
        expect(wrapper.get('[role="status"]').attributes('data-state')).toBe('live')
        expect(hidden()).toBe(true)
        sync.destroy()
      } finally {
        vi.useRealTimers()
      }
    })
  })

  it('speaks Dutch', () => {
    wrapper = mount(SyncStatus, { global: { plugins: [createAppI18n('nl')] } })
    expect(wrapper.text()).toBe('Verbinden…')
  })
})

describe('the page and the shell', () => {
  it('opens the page over the socket and shows the pill; a new page gets its first paragraph once', async () => {
    fakeTree({ pages: outline(['Notes']) })
    const mounted = await mountAt(RouterView, '/p/Notes')
    wrapper = mounted.wrapper

    await vi.waitFor(() => expect(wrapper!.get('[data-testid="sync-status"]').text()).toBe('Live'))
    expect(hub.sent(0, 'Notes')).toHaveLength(1)
    expect(hub.sent(2, 'Notes')).toHaveLength(1)
  })

  it('goes to the login page, and back to this page after signing in, when the session ends', async () => {
    const server = fakeTree({ pages: outline(['Notes']) })
    const original = server.fetch.getMockImplementation()!
    let ended = false
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      ended && String(input) === '/api/auth/state'
        ? jsonResponse(200, signedOut)
        : original(input, init),
    )
    const mounted = await mountAt(RouterView, '/p/Notes')
    wrapper = mounted.wrapper
    await vi.waitFor(() => expect(wrapper!.get('[data-testid="sync-status"]').text()).toBe('Live'))

    ended = true
    hub.current.serverClose(4401, 'session_ended')

    await vi.waitFor(() => expect(mounted.router.currentRoute.value.name).toBe('login'))
    expect(mounted.router.currentRoute.value.query.redirect).toBe('/p/Notes')
  })

  it('says when the page is full, and opens it again as the server has it once the change is discarded', async () => {
    fakeTree({ pages: outline(['Notes']) })
    const mounted = await mountAt(RouterView, '/p/Notes')
    wrapper = mounted.wrapper
    await vi.waitFor(() => expect(wrapper!.get('[data-testid="sync-status"]').text()).toBe('Live'))
    const editable = () => wrapper!.get('.ProseMirror').attributes('contenteditable')
    await vi.waitFor(() => expect(editable()).toBe('true'))

    // The server refused a change: the page is at its size limit.
    hub.current.deliver(errorFrame('Notes', 'page_too_large'))
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="refused-full"]').exists()).toBe(true),
    )
    const notice = () => wrapper!.get('[data-testid="refused-full"]')
    expect(notice().get('[role="alert"]').text()).toContain('reached its size limit')
    expect(editable()).toBe('false')

    await notice()
      .findAll('button')
      .find((button) => button.text() === 'Discard unsaved change')!
      .trigger('click')
    expect(notice().text()).toContain('Discard the change that was not saved?')
    await notice()
      .findAll('button')
      .find((button) => button.text() === 'Discard')!
      .trigger('click')

    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="refused-full"]').exists()).toBe(false),
    )
    await vi.waitFor(() => expect(editable()).toBe('true'))
    expect(hub.sent(1, 'Notes')).toHaveLength(1)
    expect(hub.sent(0, 'Notes')).toHaveLength(2)
  })

  it('discards the same refused change when another tab of this browser discarded it', async () => {
    fakeTree({ pages: outline(['Notes']) })
    const mounted = await mountAt(RouterView, '/p/Notes')
    wrapper = mounted.wrapper
    await vi.waitFor(() => expect(wrapper!.get('[data-testid="sync-status"]').text()).toBe('Live'))
    hub.current.deliver(errorFrame('Notes', 'page_too_large'))
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="refused-full"]').exists()).toBe(true),
    )

    const told = (userId: string) =>
      window.dispatchEvent(
        new StorageEvent('storage', {
          key: 'inkpact.discardedChange',
          newValue: JSON.stringify({ pageId: 'Notes', userId, at: Date.now() }),
        }),
      )
    // Someone else's discard says nothing to this account.
    told('somebody-else')
    await flushPromises()
    expect(wrapper.find('[data-testid="refused-full"]').exists()).toBe(true)

    told(useAuthStore().user!.id)

    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="refused-full"]').exists()).toBe(false),
    )
    await vi.waitFor(() =>
      expect(wrapper!.get('.ProseMirror').attributes('contenteditable')).toBe('true'),
    )
    expect(hub.sent(1, 'Notes')).toHaveLength(1)
  })

  it('keeps the change when the person thinks again', async () => {
    fakeTree({ pages: outline(['Notes']) })
    const mounted = await mountAt(RouterView, '/p/Notes')
    wrapper = mounted.wrapper
    await vi.waitFor(() => expect(wrapper!.get('[data-testid="sync-status"]').text()).toBe('Live'))
    hub.current.deliver(errorFrame('Notes', 'page_too_large'))
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="refused-full"]').exists()).toBe(true),
    )
    const notice = () => wrapper!.get('[data-testid="refused-full"]')
    const button = (name: string) =>
      notice()
        .findAll('button')
        .find((item) => item.text() === name)!

    await button('Discard unsaved change').trigger('click')
    await button('Keep it for now').trigger('click')

    expect(notice().text()).not.toContain('Discard the change that was not saved?')
    expect(button('Discard unsaved change')).toBeDefined()
    expect(hub.sent(1, 'Notes')).toHaveLength(0)
  })

  it('shows the not-found message when the server has no such page', async () => {
    hub.missing.add('Ghost')
    // The tree knows the page, so only the sync socket says it is gone.
    fakeTree({ pages: outline(['Ghost']) })
    const mounted = await mountAt(RouterView, '/p/Ghost')
    wrapper = mounted.wrapper

    await vi.waitFor(() => expect(wrapper!.get('main').text()).toContain('could not be found'))
  })
})

describe('what the server says changed beside the page tree', () => {
  /** A device with everything read and the socket open; what the server has changes behind its back. */
  async function device() {
    const server = fakeTree({ pages: outline(['A', 'B']) })
    const [tree, favorites, tags, shared] = [
      useTreeStore(),
      useFavoritesStore(),
      useTagsStore(),
      useSharedStore(),
    ]
    await tree.init()
    await Promise.all([favorites.load(), tags.load(), shared.load()])
    useSyncStore().start()
    await flushPromises()
    await server.fetch('/api/pages/A/tags', { method: 'POST', body: '{"add":["Work"]}' })
    server.setFavorites(['B'])
    const told = (workspaceId: string, lists: number) =>
      hub.current.deliver(listsFrame(workspaceId, lists))
    return { server, tree, favorites, tags, shared, told, workspaceId: tree.workspace!.id }
  }
  const reads = (server: ReturnType<typeof fakeTree>, path: string) =>
    server.fetch.mock.calls.filter(([url]) => String(url) === path).length

  afterEach(() => useSyncStore().destroy())

  it('reads the tags or the favorites again, and only what changed', async () => {
    const { told, tags, favorites, workspaceId } = await device()

    told(workspaceId, ChangedList.Tags)
    await vi.waitFor(() => expect(tags.items.map((tag) => tag.name)).toEqual(['Work']))
    expect(favorites.ids).toEqual([])

    told(workspaceId, ChangedList.Favorites)
    await vi.waitFor(() => expect(favorites.ids).toEqual(['B']))
  })

  it('leaves another workspace’s tags and favorites, which are read when it opens', async () => {
    const { told, server } = await device()
    const before = server.fetch.mock.calls.length

    told('another', ChangedList.Tags | ChangedList.Favorites)
    await flushPromises()

    expect(server.fetch.mock.calls).toHaveLength(before)
  })

  it('reads the workspaces, what is shared and the tree again when sharing changed', async () => {
    const { told, server, shared, workspaceId } = await device()
    const paths = ['/api/workspaces', '/api/shared', `/api/workspaces/${workspaceId}/pages`]
    const before = paths.map((path) => reads(server, path))

    told(workspaceId, ChangedList.Sharing)

    await vi.waitFor(() =>
      expect(paths.map((path) => reads(server, path))).toEqual(before.map((count) => count + 1)),
    )
    expect(shared.changes).toBe(1)
  })

  it('reads all lists again when the connection is back, and none when it opens first', async () => {
    const { tags, favorites, shared } = await device()
    expect(tags.changes).toBe(0)
    expect(shared.changes).toBe(0)

    hub.current.serverClose(1006)

    await vi.waitFor(
      () => {
        expect(tags.items.map((tag) => tag.name)).toEqual(['Work'])
        expect(favorites.ids).toEqual(['B'])
        expect(shared.changes).toBe(1)
      },
      { timeout: 3000 },
    )
  })

  it('reads what is shared when that changed in a workspace the person no longer sees', async () => {
    const { told, shared, tags } = await device()

    told(EVERY_WORKSPACE, ChangedList.Sharing)

    await vi.waitFor(() => expect(shared.changes).toBe(1))
    expect(tags.changes).toBe(0)
  })

  it('takes a tree that is out of sight for a change of sharing', async () => {
    const { server, shared } = await device()
    const before = reads(server, '/api/workspaces')

    hub.current.deliver(treeFrame('another', 0))

    await vi.waitFor(() => expect(reads(server, '/api/workspaces')).toBe(before + 1))
    expect(shared.changes).toBe(1)
  })
})
