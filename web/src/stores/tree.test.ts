import { createPinia, setActivePinia } from 'pinia'
import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { fakeTree, outline, workspace } from '../testing/treeFixtures'
import { ApiError } from '../api'
import { jsonResponse } from '../testing/helpers'
import { useNotificationsStore } from './notifications'
import { useTreeStore } from './tree'

const pages = outline(['A', '  A1', '    A1a', 'B'])

beforeEach(() => {
  setActivePinia(createPinia())
  localStorage.clear()
})
afterEach(() => vi.unstubAllGlobals())

async function started(options: Parameters<typeof fakeTree>[0] = { pages }) {
  const server = fakeTree(options)
  const tree = useTreeStore()
  await tree.init()
  return { server, tree, notices: useNotificationsStore() }
}

describe('tree store: reading', () => {
  it('finds the workspace and reads its tree and its trash', async () => {
    const { tree } = await started({ pages, trash: outline(['Gone']) })

    expect(tree.workspace).toMatchObject({ id: workspace.id, name: 'Private' })
    expect(tree.pages.map((p) => p.id)).toEqual(['A', 'A1', 'A1a', 'B'])
    expect(tree.trash.map((p) => p.id)).toEqual(['Gone'])
    expect(tree.treeVersion).toBe(1)
    expect(tree.loaded).toBe(true)
  })

  it('does the work once, however often it is asked', async () => {
    const { server, tree } = await started()
    const calls = server.fetch.mock.calls.length

    await tree.init()

    expect(server.fetch.mock.calls.length).toBe(calls)
  })

  it('copes with a person who has no workspace', async () => {
    const server = fakeTree()
    server.fetch.mockImplementationOnce(
      async () =>
        new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } }),
    )
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspace).toBeNull()
    expect(tree.pages).toEqual([])
  })

  it.each([
    ['owner', true],
    ['editor', true],
    ['viewer', false],
  ] as const)('a %s can edit: %s', async (role, canEdit) => {
    const { tree } = await started({ pages, role })

    expect(tree.canEdit).toBe(canEdit)
  })

  it('looks pages up by id', async () => {
    const { tree } = await started()

    expect(tree.byId.get('A1')?.title).toBe('A1')
    expect(tree.byId.get('ghost')).toBeUndefined()
  })

  it('reads one page, and says nothing is there for a page that is not found', async () => {
    const { tree } = await started({ pages, trash: outline(['Gone']) })

    expect((await tree.fetchPage('A'))?.inTrash).toBe(false)
    expect((await tree.fetchPage('Gone'))?.inTrash).toBe(true)
    expect(await tree.fetchPage('ghost')).toBeNull()
  })

  it('ignores an older tree read that finishes after a newer one', async () => {
    const { server, tree } = await started()
    const original = server.fetch.getMockImplementation()!
    let releaseOld!: () => void
    const oldRead = new Promise<void>((resolve) => (releaseOld = resolve))
    let pageReads = 0
    server.fetch.mockImplementation(async (input, init) => {
      if (String(input) === `/api/workspaces/${workspace.id}/pages`) {
        pageReads++
        if (pageReads === 1) {
          await oldRead
          return jsonResponse(200, { treeVersion: 2, pages: outline(['Old']) })
        }
        return jsonResponse(200, { treeVersion: 3, pages: outline(['New']) })
      }
      return original(input, init)
    })

    const older = tree.load()
    await vi.waitFor(() => expect(pageReads).toBe(1))
    await expect(tree.load()).resolves.toBe(true)
    releaseOld()

    await expect(older).resolves.toBe(false)
    expect(tree.pages.map((page) => page.id)).toEqual(['New'])
    expect(tree.treeVersion).toBe(3)
  })

  it('refreshes with what others changed, and says nothing when it cannot', async () => {
    const { server, tree, notices } = await started()

    server.setPages(outline(['A', 'New from someone else']))
    await expect(tree.refresh()).resolves.toBe(true)
    expect(tree.pages.map((page) => page.id)).toEqual(['A', 'New from someone else'])

    server.fetch.mockRejectedValue(new TypeError('Failed to fetch'))
    await expect(tree.refresh()).resolves.toBe(false)
    expect(tree.pages).toHaveLength(2)
    expect(notices.notices).toEqual([])
  })

  it('does not refresh over a change that starts while the tree is read, nor during one or another read', async () => {
    const { server, tree } = await started()
    const original = server.fetch.getMockImplementation()!
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    const paths: string[] = []
    server.fetch.mockImplementation(async (input, init) => {
      const read = `${init?.method} ${String(input)}`
      paths.push(read)
      const answer = await original(input, init)
      if (read.endsWith('/pages') || read.endsWith('/todo')) await held
      return answer
    })

    const refresh = tree.refresh()
    await expect(tree.refresh()).resolves.toBe(false)
    const change = tree.setTodo('A', { isTodo: true })
    await expect(tree.refresh()).resolves.toBe(false)
    expect(paths.filter((path) => path.endsWith('/pages'))).toHaveLength(1)
    release()

    // The answer from before the change does not take the tick away; the change reads the tree itself.
    await expect(refresh).resolves.toBe(false)
    await change
    expect(paths.filter((path) => path.endsWith('/pages'))).toHaveLength(2)
  })

  it('refreshes when the tab comes back into view, until it is reset', async () => {
    const { server, tree } = await started()
    tree.watchFocus()
    server.setPages(outline(['A', 'Renamed']))

    document.dispatchEvent(new Event('visibilitychange'))
    await vi.waitFor(() => expect(tree.pages).toHaveLength(2))

    tree.reset()
    const calls = server.fetch.mock.calls.length
    document.dispatchEvent(new Event('visibilitychange'))
    await flushPromises()
    expect(server.fetch.mock.calls).toHaveLength(calls)
  })

  it('forgets everything on reset', async () => {
    const { tree } = await started()

    tree.reset()

    expect(tree.pages).toEqual([])
    expect(tree.workspace).toBeNull()
    expect(tree.loaded).toBe(false)
    expect(tree.expanded.size).toBe(0)
  })
})

describe('tree store: keeping up with what the server says', () => {
  /** A server whose tree has a version, and a count of how often it is read. */
  async function versioned() {
    const { server, tree } = await started()
    const original = server.fetch.getMockImplementation()!
    const state = { version: 1, titles: ['A'], reads: 0, fail: null as Response | null }
    let held: Promise<void> | null = null
    server.fetch.mockImplementation(async (input, init) => {
      if (String(input) !== `/api/workspaces/${workspace.id}/pages` || init?.method !== 'GET')
        return original(input, init)
      state.reads++
      if (state.fail) return state.fail.clone()
      const answer = jsonResponse(200, {
        treeVersion: state.version,
        pages: outline(state.titles),
      })
      await held
      return answer
    })
    const ids = () => tree.pages.map((page) => page.id)
    const change = (...titles: string[]) => {
      state.titles = titles
      state.version++
    }
    /** Keeps the answers of the reads that start from now on, until the returned function is called. */
    const hold = () => {
      let release!: () => void
      held = new Promise<void>((resolve) => (release = resolve))
      return () => {
        held = null
        release()
      }
    }
    return { tree, state, ids, change, hold }
  }

  beforeEach(() => void vi.useFakeTimers())
  afterEach(() => {
    useTreeStore().reset()
    vi.useRealTimers()
  })
  const wait = (ms = 0) => vi.advanceTimersByTimeAsync(ms)

  it('reads the tree when the server has a newer one, and not for one it has or for another workspace', async () => {
    const { tree, state, ids, change } = await versioned()
    await wait(300)

    tree.treeChanged(workspace.id, 1)
    tree.treeChanged('another', 99)
    await wait(5000)
    expect(state.reads).toBe(0)

    change('A', 'B')
    tree.treeChanged(workspace.id, 2)
    await wait()
    expect(ids()).toEqual(['A', 'B'])
    expect(state.reads).toBe(1)
  })

  it('reads once more for a change that came while it was reading', async () => {
    const { tree, state, ids, change, hold } = await versioned()
    await wait(300)
    change('A', 'B')
    const release = hold()
    tree.treeChanged(workspace.id, 2)
    await wait()
    change('A', 'B', 'C')
    tree.treeChanged(workspace.id, 3)
    await wait()
    expect(state.reads).toBe(1)
    release()
    await wait()
    expect(ids()).toEqual(['A', 'B'])

    await wait(300)
    expect(ids()).toEqual(['A', 'B', 'C'])
    await wait(60_000)
    expect(state.reads).toBe(2)
  })

  it('takes a run of changes together, and ends with the last', async () => {
    const { tree, state, ids, change } = await versioned()
    await wait(300)
    for (let i = 0; i < 100; i++) {
      change('A', `Import ${i}`)
      tree.treeChanged(workspace.id, state.version)
      await wait(10)
    }
    await wait(300)

    expect(ids()).toEqual(['A', 'Import 99'])
    expect(state.reads).toBeLessThanOrEqual(5)
  })

  it('leaves a change made here alone, and catches up when that is done', async () => {
    const { tree, state, change, hold } = await versioned()
    await wait(300)
    const release = hold()
    const ticking = tree.setTodo('A', { isTodo: true })
    await wait()
    // The change is made, and its own read of the tree started before this one.
    expect(state.reads).toBe(1)
    change('A', 'B')
    tree.treeChanged(workspace.id, 2)
    release()
    await ticking
    await wait(300)

    expect(state.reads).toBe(2)
    expect(tree.pages.map((page) => page.id)).toEqual(['A', 'B'])
  })

  it('keeps trying while the server cannot be reached', async () => {
    const { tree, state, ids, change } = await versioned()
    await wait(300)
    change('A', 'B')
    state.fail = jsonResponse(503, { code: 'unavailable' })
    tree.treeChanged(workspace.id, 2)
    await wait(10_000)
    expect(ids()).not.toEqual(['A', 'B'])
    // Less and less often: after 1, 2 and 4 seconds.
    expect(state.reads).toBe(4)

    state.fail = null
    tree.readAgain()
    await wait()
    expect(ids()).toEqual(['A', 'B'])
  })

  it('gives up on a tree that is no longer the person’s to see', async () => {
    const { tree, state } = await versioned()
    await wait(300)
    state.fail = jsonResponse(404, { code: 'not_found' })

    tree.treeChanged(workspace.id, 0)
    await wait(60_000)

    expect(state.reads).toBe(1)
  })

  it('does not wait for a version that the server no longer has', async () => {
    const { tree, state } = await versioned()
    await wait(300)

    tree.treeChanged(workspace.id, 50)
    await wait(60_000)

    expect(state.reads).toBe(1)
  })

  it('reads nothing any more once it is reset', async () => {
    const { tree, state, change } = await versioned()
    change('A', 'B')
    // Too soon after the last read: it waits.
    tree.treeChanged(workspace.id, 2)
    tree.reset()
    await wait(60_000)

    expect(state.reads).toBe(0)
  })
})

describe('tree store: which branches are open', () => {
  it('remembers them for the workspace, and starts from what was remembered', async () => {
    const first = await started()
    first.tree.setExpanded('A', true)
    first.tree.setExpanded('A1', true)
    first.tree.setExpanded('A1', false)
    setActivePinia(createPinia())

    const second = await started()

    expect([...second.tree.expanded]).toEqual(['A'])
  })

  it('opens every branch above a page', async () => {
    const { tree } = await started()

    tree.reveal('A1a')

    expect([...tree.expanded].sort()).toEqual(['A', 'A1'])
  })

  it('leaves what is open alone when the page is already on screen', async () => {
    const { tree } = await started()
    tree.setExpanded('A', true)
    const before = tree.expanded

    tree.reveal('A1')

    expect(tree.expanded).toBe(before)
  })

  it('starts closed when what was remembered is not usable', async () => {
    localStorage.setItem(`inkpact.tree.expanded.${workspace.id}`, '{"not":"a list"}')
    const { tree } = await started()
    expect(tree.expanded.size).toBe(0)

    setActivePinia(createPinia())
    localStorage.setItem(`inkpact.tree.expanded.${workspace.id}`, 'not json at all')
    expect((await started()).tree.expanded.size).toBe(0)
  })

  it('still works when storage is blocked', async () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    const { tree } = await started()

    expect(() => tree.setExpanded('A', true)).not.toThrow()
    expect(tree.expanded.has('A')).toBe(true)
    vi.restoreAllMocks()
  })
})

describe('tree store: changing', () => {
  it('creates a page, naming the neighbours and never a key, and opens the parent', async () => {
    const { server, tree } = await started()

    const change = await tree.create('New', { parentId: 'A', afterId: 'A1' })

    expect(change?.page.title).toBe('New')
    expect(server.writes()).toEqual([
      {
        method: 'POST',
        path: '/api/workspaces/w1/pages',
        body: { title: 'New', parentId: 'A', afterId: 'A1', beforeId: null },
      },
    ])
    expect(tree.expanded.has('A')).toBe(true)
  })

  it('returns a page it made also when reading the tree afterwards fails, so the caller does not make it again', async () => {
    const { server, tree } = await started()
    const answer = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') throw new TypeError('Failed to fetch')
      return answer(input, init)
    })

    const change = await tree.create('New')

    expect(change?.page.title).toBe('New')
    expect(server.writes()).toHaveLength(1)
  })

  it('creates at the top level, last, when nothing is said', async () => {
    const { server, tree } = await started()

    await tree.create('Top')

    expect(server.writes()[0]!.body).toEqual({
      title: 'Top',
      parentId: null,
      afterId: null,
      beforeId: null,
    })
    expect(tree.expanded.size).toBe(0)
  })

  it('renames with the version it last saw', async () => {
    const { server, tree } = await started()

    await tree.rename('A1', 'Renamed')

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/A1', body: { title: 'Renamed', expectedVersion: 1 } },
    ])
  })

  it('sets an icon and takes it away, with the version it last saw', async () => {
    const { server, tree } = await started()

    await tree.setIcon('A1', '📅')
    expect(tree.byId.get('A1')?.icon).toBe('📅')
    await tree.setIcon('A1', null)
    expect(tree.byId.get('A1')?.icon).toBeUndefined()

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/A1/icon', body: { icon: '📅', expectedVersion: 1 } },
      { method: 'PATCH', path: '/api/pages/A1/icon', body: { icon: null, expectedVersion: 2 } },
    ])
  })

  it('moves with a position and the version, and opens the new parent', async () => {
    const { server, tree } = await started()

    await tree.move('B', { parentId: 'A1', beforeId: 'A1a' })

    expect(server.writes()).toEqual([
      {
        method: 'POST',
        path: '/api/pages/B/move',
        body: { parentId: 'A1', afterId: null, beforeId: 'A1a', expectedVersion: 1 },
      },
    ])
    expect(tree.expanded.has('A1')).toBe(true)
  })

  it('reads the tree again after every change, so the screen shows what the server decided', async () => {
    const { server, tree } = await started()
    server.setPages(outline(['B', 'A']))

    await tree.move('B', { parentId: null, beforeId: 'A' })

    expect(tree.pages.map((p) => p.id)).toEqual(['B', 'A'])
  })

  it('tells the person a page went to the trash, with the title', async () => {
    const { server, tree, notices } = await started()

    await tree.trashPage('A1')

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/A1/trash', body: { expectedVersion: 1 } },
    ])
    expect(notices.notices).toMatchObject([{ type: 'trashed', pageId: 'A1', title: 'A1' }])
  })

  it('tells the person a page was restored, and where', async () => {
    const { tree, notices } = await started({ pages, trash: outline(['Gone']) })

    await tree.restore('Gone')

    expect(notices.notices).toMatchObject([
      { type: 'restored', pageId: 'Gone', title: 'Gone', toTopLevel: false },
    ])
  })

  it('says so when a restored page had to go to the top level', async () => {
    const { tree, notices } = await started({ pages, trash: outline(['Gone']), restoredTo: 'root' })

    await tree.restore('Gone')

    expect(notices.notices).toMatchObject([{ type: 'restored', toTopLevel: true }])
  })

  it('reports a refusal as a notice with its code, reads the tree again, and returns nothing', async () => {
    const { server, tree, notices } = await started()
    server.failNext(409, 'move_cycle')
    server.setPages(outline(['B']))

    const result = await tree.move('A', { parentId: 'A1' })

    expect(result).toBeNull()
    expect(notices.notices).toMatchObject([{ type: 'error', code: 'move_cycle' }])
    expect(tree.pages.map((p) => p.id)).toEqual(['B']) // what the server has now
    expect(notices.notices.some((n) => n.type === 'trashed')).toBe(false)
  })

  it('does not claim a trash happened when it failed', async () => {
    const { server, tree, notices } = await started()
    server.failNext(409, 'page_in_trash')

    await tree.trashPage('A')

    expect(notices.notices.map((n) => n.type)).toEqual(['error'])
  })

  it('keeps the wait of a rate limit with the error', async () => {
    const { server, tree, notices } = await started()
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
        init?.method === 'PATCH'
          ? new Response('{"code":"too_many_requests"}', {
              status: 429,
              headers: { 'Content-Type': 'application/json', 'Retry-After': '30' },
            })
          : server.fetch(input, init),
      ),
    )

    await tree.rename('A', 'x')

    expect(notices.notices).toMatchObject([
      { type: 'error', code: 'too_many_requests', retryAfterSeconds: 30 },
    ])
  })

  it('reports a network failure too, without throwing', async () => {
    const { tree, notices } = await started()
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))

    await expect(tree.rename('A', 'x')).resolves.toBeNull()

    expect(notices.notices).toMatchObject([{ type: 'error', code: 'network_error' }])
  })

  it('does nothing without a workspace', async () => {
    const tree = useTreeStore()
    const server = fakeTree()

    expect(await tree.create('x')).toBeNull()
    expect(server.writes()).toEqual([])
  })
})

describe('tree store: several workspaces (run 2.1)', () => {
  const club = {
    summary: { id: 'w2', name: 'Club', role: 'editor', createdAt: '2026-03-01T00:00:00Z' },
    pages: outline(['Agenda']),
  } as const
  const older = {
    summary: { id: 'w0', name: 'Archive', role: 'owner', createdAt: '2025-06-01T00:00:00Z' },
  } as const
  const signedIn = async () => {
    const { useAuthStore } = await import('./auth')
    await useAuthStore().load()
  }

  it('lists them by name and opens the oldest one the person owns when nothing was chosen', async () => {
    fakeTree({ pages, otherWorkspaces: [{ ...club, summary: { ...club.summary } }, older] })
    await signedIn()
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspaces.map((w) => w.name)).toEqual(['Archive', 'Club', 'Private'])
    expect(tree.workspace?.id).toBe('w0')
  })

  it('opens the first in the list when the person owns none', async () => {
    fakeTree({ pages, role: 'viewer', otherWorkspaces: [club] })
    await signedIn()
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspace?.id).toBe('w2')
    expect(tree.pages.map((p) => p.id)).toEqual(['Agenda'])
  })

  it('opens the one chosen last on this device, per account', async () => {
    fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    localStorage.setItem('inkpact.workspace.u1', 'w2')
    localStorage.setItem('inkpact.workspace.someone-else', workspace.id)
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspace?.id).toBe('w2')
    expect(tree.pages.map((p) => p.id)).toEqual(['Agenda'])
    expect(tree.canEdit).toBe(true)
  })

  it('falls back to the own workspace when the remembered one is no longer in the list', async () => {
    fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    localStorage.setItem('inkpact.workspace.u1', 'gone')
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('still opens one when the storage cannot be read or written', async () => {
    fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    const tree = useTreeStore()

    try {
      await tree.init()
      expect(tree.workspace?.id).toBe(workspace.id)
      expect(await tree.select('w2')).toBe(true)
      expect(tree.workspace?.id).toBe('w2')
    } finally {
      vi.restoreAllMocks()
    }
  })

  it('switches: the other tree and trash, its open branches, and the choice remembered', async () => {
    fakeTree({ pages, trash: outline(['Gone']), otherWorkspaces: [club] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    tree.setExpanded('A', true)
    localStorage.setItem('inkpact.tree.expanded.w2', JSON.stringify(['Agenda']))

    expect(await tree.select('w2')).toBe(true)

    expect(tree.workspace).toMatchObject({ id: 'w2', role: 'editor' })
    expect(tree.pages.map((p) => p.id)).toEqual(['Agenda'])
    expect(tree.trash).toEqual([])
    expect([...tree.expanded]).toEqual(['Agenda'])
    expect(localStorage.getItem('inkpact.workspace.u1')).toBe('w2')

    await tree.select(workspace.id)
    expect([...tree.expanded]).toEqual(['A'])
    expect(tree.trash.map((p) => p.id)).toEqual(['Gone'])
  })

  it('reads the list again for a workspace it does not know, and opens nothing the person is not in', async () => {
    const server = fakeTree({ pages })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    const reads = () =>
      server.fetch.mock.calls.filter(([path]) => path === '/api/workspaces').length
    const before = reads()

    expect(await tree.select('somebody-elses')).toBe(false)

    expect(reads()).toBe(before + 1)
    expect(tree.workspace?.id).toBe(workspace.id)
    expect(tree.pages.map((p) => p.id)).toEqual(['A', 'A1', 'A1a', 'B'])
  })

  it('stays in the workspace it switched to when its tree cannot be read, and says so', async () => {
    const server = fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    const notices = useNotificationsStore()
    const passThrough = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === '/api/workspaces/w2/pages'
        ? jsonResponse(500, { code: 'server_error' })
        : passThrough(input, init),
    )

    expect(await tree.select('w2')).toBe(true)

    expect(tree.workspace?.id).toBe('w2')
    expect(tree.pages).toEqual([])
    expect(notices.notices.at(-1)).toMatchObject({ type: 'error', code: 'server_error' })
  })

  it('makes a workspace and lists it, and it opens like any other', async () => {
    const server = fakeTree({ pages })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()

    const created = await tree.createWorkspace('Household')

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/workspaces', body: { name: 'Household' } },
    ])
    expect(tree.workspaces.map((w) => w.name)).toEqual(['Household', 'Private'])
    expect(tree.workspace?.id).toBe(workspace.id)

    expect(await tree.select(created.id)).toBe(true)
    expect(tree.workspace).toEqual(created)
    expect(tree.pages).toEqual([])
    expect(localStorage.getItem('inkpact.workspace.u1')).toBe(created.id)
  })

  it('passes a refused workspace on to the form, and stays where it was', async () => {
    const server = fakeTree({ pages })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    server.failNext(409, 'too_many_workspaces')

    await expect(tree.createWorkspace('One more')).rejects.toMatchObject({
      code: 'too_many_workspaces',
    })

    expect(tree.workspaces).toHaveLength(1)
    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('renames the open workspace, in the list too', async () => {
    const server = fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()

    await tree.renameWorkspace('Home')

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: `/api/workspaces/${workspace.id}`, body: { name: 'Home' } },
    ])
    expect(tree.workspace?.name).toBe('Home')
    expect(tree.workspaces.map((w) => w.name)).toEqual(['Club', 'Home'])
  })

  it('takes a fresh list with the open workspace’s new role', async () => {
    fakeTree({ pages, otherWorkspaces: [club] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()

    tree.updateWorkspaces([{ ...workspace, role: 'viewer' }])

    expect(tree.workspaces).toHaveLength(1)
    expect(tree.canEdit).toBe(false)
  })

  it('opens the person’s own workspace when the open one is no longer listed', async () => {
    fakeTree({ pages, role: 'editor', otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(workspace.id)

    tree.updateWorkspaces([older.summary])
    await flushPromises()

    expect(tree.workspaces.map((w) => w.id)).toEqual(['w0'])
    expect(tree.workspace?.id).toBe('w0')
    expect(useNotificationsStore().notices).toEqual([
      expect.objectContaining({ type: 'workspaceGone', name: workspace.name }),
    ])
  })

  it('says nothing when a workspace goes that is not open', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(older.summary.id)

    tree.updateWorkspaces([older.summary])
    await flushPromises()

    expect(tree.workspace?.id).toBe('w0')
    expect(useNotificationsStore().notices).toEqual([])
  })

  it('says nothing of a workspace the person gives up here, also when the list is read before the answer is back', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(workspace.id)

    await tree.giveUpWorkspace(workspace.id, async () => {
      // The page that was open heard that it is gone, and asked for the list.
      tree.updateWorkspaces([older.summary])
    })

    expect(tree.workspace?.id).toBe('w0')
    expect(useNotificationsStore().notices).toEqual([])
  })

  it('has left a workspace that was given up, also when the list cannot be read then', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(workspace.id)
    const answer = fetch

    await tree.giveUpWorkspace(workspace.id, async () => {
      vi.stubGlobal('fetch', (path: string, init?: RequestInit) =>
        path === '/api/workspaces'
          ? Promise.reject(new TypeError('Failed to fetch'))
          : answer(path, init),
      )
    })

    expect(tree.workspace?.id).toBe('w0')
    expect(tree.workspaces.map((item) => item.id)).toEqual(['w0'])
    expect(useNotificationsStore().notices).toEqual([])
  })

  it('says it after all when giving up was refused and the workspace goes later', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(workspace.id)

    await expect(
      tree.giveUpWorkspace(workspace.id, () =>
        Promise.reject(new ApiError(409, 'import_in_progress')),
      ),
    ).rejects.toMatchObject({ code: 'import_in_progress' })
    expect(tree.workspace?.id).toBe(workspace.id)

    tree.updateWorkspaces([older.summary])
    expect(useNotificationsStore().notices).toHaveLength(1)
  })

  it('stays in the open workspace when a list read before a change here does not have it, or none is listed', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    await tree.select(workspace.id)
    const readAt = tree.listVersion()
    await tree.createWorkspace('Household')

    tree.updateWorkspaces([older.summary], readAt)
    tree.updateWorkspaces([])
    await flushPromises()

    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('keeps the ids the server listed, changed only by a list from the server with other workspaces', async () => {
    fakeTree({ pages, otherWorkspaces: [older] })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    const first = tree.listedIds
    expect(first).toEqual(['w0', 'w1'])

    await tree.createWorkspace('Household')
    await tree.select(workspace.id)
    await tree.renameWorkspace('Home')
    tree.updateWorkspaces([{ ...workspace, role: 'editor' }, older.summary])
    expect(tree.listedIds).toBe(first)

    tree.updateWorkspaces([older.summary])
    expect(tree.listedIds).toEqual(['w0'])
    tree.reset()
    expect(tree.listedIds).toBeNull()
  })

  it('opens nothing, and does not throw, when the list cannot be read for an unknown workspace', async () => {
    const server = fakeTree({ pages })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    server.fetch.mockImplementationOnce(async () => jsonResponse(503, { code: 'unavailable' }))

    expect(await tree.select('somewhere')).toBe(false)

    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('takes only the role from a list read before a workspace was made or renamed here', async () => {
    fakeTree({ pages })
    await signedIn()
    const tree = useTreeStore()
    await tree.init()
    const readAt = tree.listVersion()
    const before = [{ ...workspace, role: 'editor' as const }]

    await tree.createWorkspace('Household')
    await tree.renameWorkspace('Home')
    tree.updateWorkspaces(before, readAt)

    expect(tree.workspaces.map((w) => w.name)).toEqual(['Home', 'Household'])
    expect(tree.workspace).toMatchObject({ name: 'Home', role: 'editor' })
  })

  it('opens the oldest owned workspace by time, also when one time has a fraction and the other not', async () => {
    fakeTree({
      pages,
      otherWorkspaces: [
        {
          summary: {
            id: 'later',
            name: 'Later',
            role: 'owner',
            createdAt: '2026-01-01T00:00:00.5+00:00',
          },
        },
      ],
    })
    await signedIn()
    const tree = useTreeStore()

    await tree.init()

    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('forgets the list on reset', async () => {
    fakeTree({ pages, otherWorkspaces: [club] })
    const tree = useTreeStore()
    await tree.init()

    tree.reset()

    expect(tree.workspaces).toEqual([])
    expect(tree.workspace).toBeNull()
  })
})

describe('tree store: shares (run 2.3)', () => {
  const club = {
    summary: {
      id: 'w2',
      name: 'Club',
      role: null,
      shared: true,
      createdAt: '2026-03-01T00:00:00Z',
    } as const,
    pages: outline(['Agenda', '  Minutes']),
    shares: [{ pageId: 'Agenda', role: 'editor' as const }],
  }

  it('reads the shares with the tree, and takes the page role from them', async () => {
    const { tree } = await started({
      pages,
      role: 'viewer',
      shares: [{ pageId: 'A1', role: 'editor' }],
    })

    expect(tree.shares).toEqual([{ pageId: 'A1', role: 'editor' }])
    expect([tree.roleOf('A'), tree.roleOf('A1'), tree.roleOf('A1a'), tree.roleOf('B')]).toEqual([
      'viewer',
      'editor',
      'editor',
      'viewer',
    ])
    expect(tree.canEdit).toBe(false)
    expect(tree.canEditPage('A1a')).toBe(true)
    expect(tree.canEditPage('B')).toBe(false)
  })

  it('may change a place under a page they edit, and the top level only with the workspace role', async () => {
    const { tree } = await started({
      pages,
      role: 'viewer',
      shares: [{ pageId: 'A1', role: 'editor' }],
    })

    expect(tree.canChangePlace('A1')).toBe(true)
    expect(tree.canChangePlace('A')).toBe(false)
    expect(tree.canChangePlace(null)).toBe(false)
    setActivePinia(createPinia())
    const owner = await started({ pages })
    expect(owner.tree.canChangePlace(null)).toBe(true)
  })

  it('lists a workspace with shares only after their own, with no role, and opens it with its shares', async () => {
    const { tree } = await started({ pages, otherWorkspaces: [club] })

    expect(tree.workspaces.map((item) => [item.id, item.role, item.shared])).toEqual([
      ['w1', 'owner', undefined],
      ['w2', null, true],
    ])
    await tree.select('w2')

    expect(tree.canEdit).toBe(false)
    expect(tree.pages.map((p) => p.id)).toEqual(['Agenda', 'Minutes'])
    expect(tree.roleOf('Minutes')).toBe('editor')
    expect(tree.canChangePlace('Minutes')).toBe(true)
    expect(tree.canChangePlace(null)).toBe(false)
  })

  it('opens the person’s own workspace first, not one that is only shared', async () => {
    const { tree } = await started({
      pages,
      otherWorkspaces: [{ ...club, summary: { ...club.summary, name: 'Aaa' } }],
    })

    expect(tree.workspace?.id).toBe('w1')
    expect(tree.workspaces.map((item) => item.name)).toEqual(['Private', 'Aaa'])
  })

  it('forgets the shares of the workspace it leaves', async () => {
    const { tree } = await started({
      pages,
      shares: [{ pageId: 'A', role: 'editor' }],
      otherWorkspaces: [{ ...club, shares: [] }],
    })
    expect(tree.shares).toHaveLength(1)

    await tree.select('w2')

    expect(tree.shares).toEqual([])
  })

  it('keeps the role the server last gave for an open page', async () => {
    const { tree } = await started()

    tree.noteOpenRole('A', 'viewer')
    tree.noteOpenRole('A', 'editor')

    expect(tree.openRoles).toEqual({ A: 'editor' })
  })
})

describe('tree store: to-dos (run 2.5)', () => {
  const todos = outline(['A', '  A1', 'B']).map((page) =>
    page.id === 'A1' ? { ...page, isTodo: true } : page,
  )
  const ticked = todos.map((page) =>
    page.id === 'A1' ? { ...page, completedAt: '2026-12-18T10:00:00.000Z' } : page,
  )

  it('shows a tick at once, sends only the fields that change, and keeps what the tree then reads', async () => {
    const { server, tree } = await started({ pages: todos })
    server.setPages(ticked)

    const done = tree.setTodo('A1', { completed: true })
    expect(tree.byId.get('A1')?.completedAt).toBeDefined()
    await done

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: '/api/pages/A1/todo', body: { completed: true } },
    ])
    expect(tree.byId.get('A1')?.completedAt).toBe('2026-12-18T10:00:00.000Z')
  })

  it('takes back a tick the server refused, when the tree cannot be read again either', async () => {
    const { server, tree, notices } = await started({ pages: todos })
    const answer = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') throw new TypeError('Failed to fetch')
      return answer(input, init)
    })
    server.failNext(409, 'page_not_todo')

    const result = await tree.setTodo('A1', { completed: true })

    expect(result).toBeNull()
    expect(tree.byId.get('A1')).toEqual(todos[1])
    expect(notices.notices.map((n) => n.type)).toEqual(['error'])
  })

  it('takes back a tick when the server cannot be reached', async () => {
    const { tree } = await started({ pages: todos })
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))

    await tree.setTodo('A1', { completed: true, dueAt: '2027-03-01T09:30:00.000Z' })

    expect(tree.byId.get('A1')).toEqual(todos[1])
  })

  it("keeps the server's answer when the tree cannot be read after the change, and only its to-do fields", async () => {
    // Someone with shares sees the notebook at the top: the answer's page has its real parent, which the tree keeps out.
    const shown = todos.map((page) => (page.id === 'A1' ? { ...page, parentId: null } : page))
    const { server, tree } = await started({ pages: shown })
    const answer = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') throw new TypeError('Failed to fetch')
      const response = await answer(input, init)
      const change = (await response.json()) as { page: Record<string, unknown> }
      return jsonResponse(200, {
        ...change,
        page: { ...change.page, parentId: 'A', completedAt: '2026-12-18T09:00:00.000Z' },
      })
    })

    await tree.setTodo('A1', { completed: true })

    expect(tree.byId.get('A1')).toMatchObject({
      parentId: null,
      isTodo: true,
      completedAt: '2026-12-18T09:00:00.000Z',
    })
  })

  it('sends a tick and an untick in the order they were made, and reads the tree once, after the last', async () => {
    const { server, tree } = await started({ pages: todos })
    const answer = server.fetch.getMockImplementation()!
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    const sent: string[] = []
    let reads = 0
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === 'PATCH') {
        sent.push(String(init.body))
        if (sent.length === 1) await held
      } else if (String(input).endsWith('/pages')) reads++
      return answer(input, init)
    })

    const tick = tree.setTodo('A1', { completed: true })
    const untick = tree.setTodo('A1', { completed: false })
    await flushPromises()
    // The untick waits for the tick's answer, and the screen shows the last wish meanwhile.
    expect(sent).toEqual(['{"completed":true}'])
    expect(tree.byId.get('A1')?.completedAt).toBeUndefined()

    release()
    await Promise.all([tick, untick])

    expect(sent).toEqual(['{"completed":true}', '{"completed":false}'])
    expect(reads).toBe(1)
  })

  it('goes back to the page before the first of several changes when none reached the server', async () => {
    const { tree } = await started({ pages: todos })
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))

    await Promise.all([
      tree.setTodo('A1', { completed: true }),
      tree.setTodo('A1', { dueAt: '2027-03-01T09:30:00.000Z' }),
    ])

    expect(tree.byId.get('A1')).toEqual(todos[1])
  })

  it('makes a page a to-do and a normal page again', async () => {
    const { server, tree } = await started({ pages: todos })

    await tree.setTodo('B', { isTodo: true })
    await tree.setTodo('A1', { isTodo: false })

    expect(server.writes().map((write) => [write.path, write.body])).toEqual([
      ['/api/pages/B/todo', { isTodo: true }],
      ['/api/pages/A1/todo', { isTodo: false }],
    ])
  })
})

describe('tree store: the bell (run 2.6)', () => {
  const DUE = '2027-03-01T09:30:00.000Z'
  const todos = outline(['A', '  A1', 'B']).map((page) =>
    page.id === 'A1' ? { ...page, isTodo: true, dueAt: DUE } : page,
  )
  const reads = (server: { fetch: { mock: { calls: unknown[][] } } }) =>
    server.fetch.mock.calls.filter(([input]) => String(input).endsWith('/pages')).length

  it('shows the bell on at once, turns it on with a PUT, and reads the tree once after', async () => {
    const { server, tree } = await started({ pages: todos })
    const before = reads(server)

    const turned = tree.setReminder('A1', true)
    expect(tree.byId.get('A1')?.reminder).toBe(true)

    expect(await turned).toBe(true)
    expect(server.writes()).toEqual([{ method: 'PUT', path: '/api/pages/A1/reminder', body: {} }])
    expect(reads(server)).toBe(before + 1)
  })

  it('cannot have its change undone by a read of the tree started before the server took it', async () => {
    const on = todos.map((page) => (page.id === 'A1' ? { ...page, reminder: true } : page))
    const { server, tree } = await started({ pages: on })
    const answer = server.fetch.getMockImplementation()!
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    let first = true
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const response = await answer(input, init)
      if (first && String(input).endsWith('/pages')) {
        // Read while the bell was still on, and answered after it went off (the read after a to-do change, say).
        first = false
        await held
      }
      if (init?.method === 'DELETE') server.setPages(todos)
      return response
    })

    const earlier = tree.load()
    await flushPromises()
    await tree.setReminder('A1', false)
    release()
    await earlier

    expect(tree.byId.get('A1')).not.toHaveProperty('reminder')
  })

  it("goes back to the server's bell, not one a to-do change on its way only guessed", async () => {
    const noDue = todos.map((page) => (page.id === 'A1' ? { ...page, dueAt: undefined } : page))
    const { server, tree } = await started({ pages: noDue })
    // Neither change is taken, and the tree cannot be read after them.
    server.fetch.mockImplementation(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') throw new TypeError('Failed to fetch')
      return jsonResponse(409, { code: 'page_in_trash' })
    })

    // A first due date shows the bell on before the server answers; the bell then goes off and is refused.
    const due = tree.setTodo('A1', { dueAt: DUE })
    const bell = tree.setReminder('A1', false)
    await Promise.all([due, bell])

    expect(tree.byId.get('A1')).not.toHaveProperty('reminder')
  })

  it('turns it off with a DELETE', async () => {
    const on = todos.map((page) => (page.id === 'A1' ? { ...page, reminder: true } : page))
    const { server, tree } = await started({ pages: on })
    server.setPages(todos)

    expect(await tree.setReminder('A1', false)).toBe(true)

    expect(server.writes()).toEqual([
      { method: 'DELETE', path: '/api/pages/A1/reminder', body: {} },
    ])
    expect(tree.byId.get('A1')).not.toHaveProperty('reminder')
  })

  it('takes back a bell the server refused, with the notice, and reads the tree again', async () => {
    const { server, tree, notices } = await started({ pages: todos })
    const before = reads(server)
    server.failNext(409, 'reminder_no_due')

    expect(await tree.setReminder('A1', true)).toBe(false)

    expect(tree.byId.get('A1')).toEqual(todos[1])
    expect(notices.notices).toMatchObject([{ type: 'error', code: 'reminder_no_due' }])
    expect(reads(server)).toBe(before + 1)
  })

  it('takes it back when the server cannot be reached', async () => {
    const { tree } = await started({ pages: todos })
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))

    await tree.setReminder('A1', true)

    expect(tree.byId.get('A1')).toEqual(todos[1])
  })

  it('sends on and off in the order they were made, and ends with what the server took', async () => {
    const { server, tree } = await started({ pages: todos })
    const answer = server.fetch.getMockImplementation()!
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    const sent: string[] = []
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).endsWith('/reminder')) {
        sent.push(init?.method ?? 'GET')
        if (sent.length === 1) await held
      }
      return answer(input, init)
    })

    const on = tree.setReminder('A1', true)
    const off = tree.setReminder('A1', false)
    await flushPromises()
    // The second waits for the first's answer, and the screen shows the last wish meanwhile.
    expect(sent).toEqual(['PUT'])
    expect(tree.byId.get('A1')).not.toHaveProperty('reminder')

    release()
    await Promise.all([on, off])

    expect(sent).toEqual(['PUT', 'DELETE'])
    expect(tree.byId.get('A1')).not.toHaveProperty('reminder')
  })

  it('keeps the first of two changes when the second is refused', async () => {
    const { server, tree } = await started({ pages: todos })
    const answer = server.fetch.getMockImplementation()!
    // The tree read after the refusal fails too, so the page shows what the store kept.
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') throw new TypeError('Failed to fetch')
      if (init?.method === 'DELETE') return jsonResponse(409, { code: 'page_in_trash' })
      return answer(input, init)
    })

    await Promise.all([tree.setReminder('A1', true), tree.setReminder('A1', false)])

    expect(tree.byId.get('A1')?.reminder).toBe(true)
  })

  it('reads the bell from the answer to a due date, which turns it on for the one who sets it', async () => {
    const noDue = todos.map((page) => (page.id === 'A1' ? { ...page, dueAt: undefined } : page))
    const { server, tree } = await started({ pages: noDue })
    const answer = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET' && String(input).endsWith('/pages'))
        throw new TypeError('Failed to fetch')
      return answer(input, init)
    })

    const change = tree.setTodo('A1', { dueAt: DUE })
    expect(tree.byId.get('A1')?.reminder).toBe(true)
    await change

    expect(tree.byId.get('A1')).toMatchObject({ dueAt: DUE, reminder: true })
  })
})
