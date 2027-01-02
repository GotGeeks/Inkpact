import { createPinia, setActivePinia } from 'pinia'
import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { SharedPage } from '../tree/types'
import { useNotificationsStore } from './notifications'
import { useSharedStore } from './shared'

const item = (over: Partial<SharedPage> = {}): SharedPage => ({
  shareId: 's1',
  pageId: 'Agenda',
  title: 'Agenda',
  workspaceId: 'w2',
  workspaceName: 'Club',
  role: 'viewer',
  sharedBy: 'Mira',
  sharedAt: '2026-12-01T10:00:00Z',
  ...over,
})

beforeEach(() => setActivePinia(createPinia()))
afterEach(() => vi.unstubAllGlobals())

describe('shared store', () => {
  it('reads what is shared with the person', async () => {
    fakeTree({ pages: outline(['A']), shared: [item()] })
    const shared = useSharedStore()

    expect(await shared.load()).toBe(true)

    expect(shared.items.map((i) => i.pageId)).toEqual(['Agenda'])
    expect(shared.loaded).toBe(true)
    expect(shared.forPage('Agenda')?.shareId).toBe('s1')
    expect(shared.forPage('Other')).toBeUndefined()
  })

  it('keeps what it had when it cannot read, and says nothing', async () => {
    const server = fakeTree({ pages: outline(['A']), shared: [item()] })
    const shared = useSharedStore()
    await shared.load()
    server.fetch.mockRejectedValue(new TypeError('offline'))

    expect(await shared.load()).toBe(false)

    expect(shared.items).toHaveLength(1)
    expect(useNotificationsStore().notices).toEqual([])
  })

  it('leaves a share with its own id, and the page goes from the list at once', async () => {
    const server = fakeTree({
      pages: outline(['A']),
      shared: [item(), item({ shareId: 's2', pageId: 'Plans' })],
    })
    const shared = useSharedStore()
    await shared.load()

    expect(await shared.leave(shared.items[0]!)).toBe(true)

    expect(server.writes().map((w) => `${w.method} ${w.path}`)).toEqual([
      'DELETE /api/pages/Agenda/shares/s1',
    ])
    await flushPromises()
    expect(shared.items.map((i) => i.pageId)).toEqual(['Plans'])
  })

  it('counts a share that is gone already as left', async () => {
    fakeTree({ pages: outline(['A']), shared: [] })
    const shared = useSharedStore()
    shared.items = [item()]

    expect(await shared.leave(item())).toBe(true)

    expect(useNotificationsStore().notices).toEqual([])
  })

  it('tells the person when leaving fails, and keeps the page listed', async () => {
    const server = fakeTree({ pages: outline(['A']), shared: [item()] })
    const shared = useSharedStore()
    await shared.load()
    server.failNext(500, 'server_error')

    expect(await shared.leave(shared.items[0]!)).toBe(false)

    expect(shared.items).toHaveLength(1)
    expect(useNotificationsStore().notices.map((n) => n.type)).toEqual(['error'])
  })

  it('forgets everything on reset', async () => {
    fakeTree({ pages: outline(['A']), shared: [item()] })
    const shared = useSharedStore()
    await shared.load()

    shared.reset()

    expect(shared.items).toEqual([])
    expect(shared.loaded).toBe(false)
  })
  it('follows what is shared or taken away when the server says so', async () => {
    const server = fakeTree({ pages: outline(['A']), shared: [] })
    const shared = useSharedStore()
    await shared.load()

    server.setShared([item()])
    shared.changed()
    await vi.waitFor(() => expect(shared.items.map((i) => i.pageId)).toEqual(['Agenda']))

    server.setShared([])
    shared.changed()
    await vi.waitFor(() => expect(shared.items).toEqual([]))
    expect(shared.changes).toBe(2)
  })

  it('reads again when the tree of a shared page changed, for its title, and not for another tree', async () => {
    const server = fakeTree({ pages: outline(['A']), shared: [item()] })
    const shared = useSharedStore()
    await shared.load()
    const reads = server.fetch.mock.calls.length
    server.setShared([item({ title: 'Plans' })])

    shared.treeChanged('w1')
    await flushPromises()
    expect(server.fetch.mock.calls).toHaveLength(reads)

    shared.treeChanged('w2')
    await vi.waitFor(() => expect(shared.items[0]!.title).toBe('Plans'))
  })
})
