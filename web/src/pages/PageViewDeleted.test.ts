import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import * as Y from 'yjs'
import { applyFirstParagraph, FIELD } from '../editor/firstParagraph'
import type { CachedPage, OfflineRepository } from '../offline/types'
import { useCurrentPageStore } from '../stores/currentPage'
import { useNotificationsStore } from '../stores/notifications'
import { useSyncStore } from '../stores/sync'
import { useTreeStore } from '../stores/tree'
import { errorFrame, FakeSyncHub } from '../testing/fakeSyncHub'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'

const WORK = '0a1b2c3d-0000-4000-8000-000000000001'

/** What this device has saved: the pages, and for each its content and whether it holds what the server does not have. */
const device = vi.hoisted(() => ({
  pages: new Map<string, unknown>(),
  snapshots: new Map<string, { update: Uint8Array; unconfirmed: 0 | 1 }>(),
  removed: [] as string[],
  removeFails: false,
  saveFails: false,
}))
const repository: OfflineRepository = {
  findPage: async (_, pageId) => (device.pages.get(pageId) as CachedPage | undefined) ?? null,
  readSnapshots: async (key) => {
    const saved = device.snapshots.get(key.pageId)
    return saved ? [{ ...key, writerId: 'w', ...saved }] : []
  },
  saveSnapshot: async (metadata, _writer, update, unconfirmed) => {
    if (device.saveFails) throw new Error('no room')
    device.pages.set(metadata.pageId, { ...metadata })
    device.snapshots.set(metadata.pageId, { update, unconfirmed: unconfirmed ? 1 : 0 })
  },
  saveRecovery: async () => undefined,
  listRecoveries: async () => [],
  deleteRecovery: async () => undefined,
  cleanup: async () => 0,
  forgetConfirmed: async () => 0,
  removePage: async (key) => {
    if (device.removeFails) throw new Error('no room')
    device.removed.push(key.pageId)
    device.pages.delete(key.pageId)
    device.snapshots.delete(key.pageId)
  },
}
vi.mock('../offline/indexedDb', () => ({ openOfflineDatabase: async () => repository }))

let hub: FakeSyncHub
let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  device.pages.clear()
  device.snapshots.clear()
  device.removed = []
  device.removeFails = false
  device.saveFails = false
  hub = new FakeSyncHub()
  vi.stubGlobal('WebSocket', function () {
    return hub.createSocket()
  })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  useSyncStore().destroy()
  document.body.innerHTML = ''
  Reflect.deleteProperty(document, 'execCommand')
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const page = () => ({ ...outline(['Work'])[0]!, id: WORK })
const main = () => wrapper!.get('main').text()
const deleted = () => wrapper!.find('[data-testid="page-deleted"]')
const editor = () => wrapper!.find('[data-testid="editor"] .ProseMirror')
const button = (name: string) => wrapper!.findAll('button').find((item) => item.text() === name)

/** The content of a page with one paragraph, as a device saves it. */
function content(text: string): Uint8Array {
  const doc = new Y.Doc()
  applyFirstParagraph(doc)
  const paragraph = doc.getXmlFragment(FIELD).get(0) as Y.XmlElement
  ;(paragraph.get(0) as Y.XmlText).insert(0, text)
  const update = Y.encodeStateAsUpdate(doc)
  doc.destroy()
  return update
}

/** The page is saved on this device from an earlier visit. */
function savedBefore(text: string, unconfirmed: 0 | 1) {
  device.pages.set(WORK, {
    userId: 'u1',
    workspaceId: 'w1',
    pageId: WORK,
    title: 'Work, as saved',
    inTrash: false,
    ownTrash: false,
    canEdit: true,
    ready: true,
    lastOpened: 1,
  } satisfies CachedPage)
  device.snapshots.set(WORK, { update: content(text), unconfirmed })
}

async function open(options: Parameters<typeof fakeTree>[0] = {}) {
  const server = fakeTree({ pages: [page()], ...options })
  const mounted = await mountAt(RouterView, `/p/${WORK}`, 'en', { attach: true })
  wrapper = mounted.wrapper
  await useTreeStore().init()
  await flushPromises()
  return { server, router: mounted.router }
}

async function openInStep(options: Parameters<typeof fakeTree>[0] = {}) {
  const opened = await open(options)
  await vi.waitFor(() => expect(editor().exists()).toBe(true))
  await vi.waitFor(() => expect(useSyncStore().pages[WORK]?.state).toBe('synced'))
  return opened
}

/** The connection is gone, and the person types on. */
async function typeWithoutConnection(text: string) {
  hub.current.serverClose(1006)
  const sync = useSyncStore()
  const handle = sync.open(WORK)
  const paragraph = handle.doc.getXmlFragment(FIELD).get(0) as Y.XmlElement
  ;(paragraph.get(0) as Y.XmlText).insert(0, text)
  expect(sync.pages[WORK]!.unsent).toBe(true)
  await flushPromises()
}

/** Someone deletes the page for good: the server has no such page any more, and says so on the socket. */
function deleteForGood(server: ReturnType<typeof fakeTree>) {
  server.setPages([])
  hub.missing.add(WORK)
}

describe('a page that is deleted for good while it is open', () => {
  it('says that it was deleted, and keeps nothing on the screen when everything was saved', async () => {
    const { server } = await openInStep()

    deleteForGood(server)
    hub.current.deliver(errorFrame(WORK, 'page_not_found'))

    await vi.waitFor(() => expect(deleted().exists()).toBe(true))
    expect(main()).toContain('This page was deleted')
    expect(main()).toContain('“Work” was deleted for good')
    expect(main()).not.toContain('had not reached the server')
    expect(main()).not.toContain('could not be found')
    expect(editor().exists()).toBe(false)
    expect(button('Copy the whole page')).toBeUndefined()
    expect(useCurrentPageStore().deleted).toBe(true)
  })

  it('does not say first that it was not found, and does not ask for the page again', async () => {
    const { server } = await openInStep()
    const said: string[] = []
    const observer = new MutationObserver(() => said.push(main()))
    observer.observe(document.body, { childList: true, subtree: true, characterData: true })

    deleteForGood(server)
    hub.current.deliver(errorFrame(WORK, 'page_not_found'))
    await vi.waitFor(() => expect(deleted().exists()).toBe(true))
    observer.disconnect()
    expect(said.filter((text) => text.includes('could not be found'))).toEqual([])

    const reads = () =>
      server.fetch.mock.calls.filter(([input]) => String(input) === `/api/pages/${WORK}`).length
    const before = reads()
    useTreeStore().treeVersion++
    await flushPromises()
    expect(reads()).toBe(before)
  })

  it('shows what did not reach the server, to read and to copy, but not to change', async () => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    deleteForGood(server)

    await vi.waitFor(() => expect(deleted().exists()).toBe(true), { timeout: 3000 })
    await vi.waitFor(() => expect(editor().text()).toContain('typed on the train'))

    await vi.waitFor(() => expect(main()).toContain('They are still on this device'))
    expect(editor().attributes('contenteditable')).toBe('false')
    // Nothing of it goes to the server.
    expect(hub.missing.has(WORK)).toBe(true)
  })

  it('copies the whole page, and says so', async () => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    deleteForGood(server)
    await vi.waitFor(() => expect(button('Copy the whole page')).toBeDefined(), { timeout: 3000 })
    await vi.waitFor(() => expect(editor().exists()).toBe(true))
    let selected = ''
    const execCommand = vi.fn(() => {
      selected = window.getSelection()!.toString()
      return true
    })
    Object.defineProperty(document, 'execCommand', { value: execCommand, configurable: true })

    await button('Copy the whole page')!.trigger('click')
    await flushPromises()

    expect(execCommand).toHaveBeenCalledWith('copy')
    expect(selected).toContain('typed on the train')
    expect(wrapper!.get('[data-testid="deleted-copied"]').text()).toContain('Copied.')
  })

  it.each([
    ['refuses', () => false],
    [
      'throws',
      () => {
        throw new Error('not allowed')
      },
    ],
  ])('says to copy by hand when the browser %s', async (_, answer) => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    deleteForGood(server)
    await vi.waitFor(() => expect(button('Copy the whole page')).toBeDefined(), { timeout: 3000 })
    await vi.waitFor(() => expect(editor().exists()).toBe(true))
    Object.defineProperty(document, 'execCommand', { value: answer, configurable: true })

    await button('Copy the whole page')!.trigger('click')
    await flushPromises()

    expect(wrapper!.get('[data-testid="deleted-copied"]').text()).toContain('copy it yourself')
    expect(window.getSelection()!.toString()).toContain('typed on the train')
  })

  it('removes it from this device only after asking', async () => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    deleteForGood(server)
    await vi.waitFor(() => expect(button('Remove it from this device')).toBeDefined(), {
      timeout: 3000,
    })

    await button('Remove it from this device')!.trigger('click')
    await button('Keep it for now')!.trigger('click')
    expect(device.removed).toEqual([])
    expect(editor().text()).toContain('typed on the train')

    await button('Remove it from this device')!.trigger('click')
    await button('Remove')!.trigger('click')
    await vi.waitFor(() => expect(device.removed).toEqual([WORK]))
    await flushPromises()

    expect(editor().exists()).toBe(false)
    expect(main()).toContain('This page was deleted')
    expect(main()).not.toContain('had not reached the server')
    expect(useSyncStore().pages[WORK]).toBeUndefined()
    expect(useSyncStore().unsafeToLeave).toBe(false)
  })

  it('says so when it could not be removed', async () => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    deleteForGood(server)
    await vi.waitFor(() => expect(button('Remove it from this device')).toBeDefined(), {
      timeout: 3000,
    })
    device.removeFails = true
    vi.spyOn(console, 'error').mockImplementation(() => {})

    await button('Remove it from this device')!.trigger('click')
    await button('Remove')!.trigger('click')

    await vi.waitFor(() =>
      expect(useNotificationsStore().notices).toContainEqual(
        expect.objectContaining({ type: 'error', code: 'discard_failed' }),
      ),
    )
  })
})

describe('a page that was deleted for good, when something else goes wrong', () => {
  it('works it out again when the connection failed once more', async () => {
    const { server } = await openInStep()
    await typeWithoutConnection('typed on the train')
    const real = server.fetch.getMockImplementation()!
    let fails = true
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      fails && String(input) === '/api/workspaces'
        ? Promise.reject(new TypeError('offline'))
        : real(input, init),
    )
    server.setPages([])
    useSyncStore().pages = {
      ...useSyncStore().pages,
      [WORK]: { ...useSyncStore().pages[WORK]!, state: 'missing' },
    }
    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))

    fails = false
    await vi.waitFor(() => expect(deleted().exists()).toBe(true), { timeout: 5000 })
    await vi.waitFor(() => expect(editor().text()).toContain('typed on the train'))
  }, 10_000)

  it('offers to try again when the browser could not open what it saved, and does not call it not found', async () => {
    savedBefore('typed last week', 1)
    device.saveFails = true
    vi.spyOn(console, 'error').mockImplementation(() => {})
    await open({ pages: [] })
    await vi.waitFor(() => expect(main()).toContain('The browser could not save this page locally'))
    expect(main()).not.toContain('could not be found')

    device.saveFails = false
    await wrapper!.get('main section[role="alert"] button').trigger('click')

    await vi.waitFor(() => expect(deleted().exists()).toBe(true))
    await vi.waitFor(() => expect(editor().text()).toContain('typed last week'))
  })

  it('keeps it in this tab when another tab removed the same change', async () => {
    savedBefore('typed last week', 1)
    await open({ pages: [] })
    await vi.waitFor(() => expect(editor().exists()).toBe(true))
    const sync = useSyncStore()
    await vi.waitFor(() => expect(sync.pages[WORK]).toBeDefined())
    const discard = vi.spyOn(sync, 'discardUnsaved')
    device.snapshots.clear()
    // What the sync store does with a change that the server had refused.
    ;(sync.open(WORK) as { state: string }).state = 'full'

    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'inkpact.discardedChange',
        newValue: JSON.stringify({ pageId: WORK, userId: 'u1', at: 1 }),
      }),
    )
    await vi.waitFor(() => expect(device.snapshots.get(WORK)?.unconfirmed).toBe(1))

    expect(discard).not.toHaveBeenCalled()
    expect(editor().text()).toContain('typed last week')
  })
})

describe('a page that was deleted for good before it is opened', () => {
  it('still shows the changes this device had of it', async () => {
    savedBefore('typed last week', 1)
    await open({ pages: [] })

    await vi.waitFor(() => expect(deleted().exists()).toBe(true))
    expect(main()).toContain('“Work, as saved” was deleted for good')
    await vi.waitFor(() => expect(editor().text()).toContain('typed last week'))
    expect(editor().attributes('contenteditable')).toBe('false')
  })

  it('says that it was deleted when this device had it, without its content', async () => {
    savedBefore('all of it was saved', 0)
    await open({ pages: [] })

    await vi.waitFor(() => expect(deleted().exists()).toBe(true))
    expect(main()).not.toContain('all of it was saved')
    expect(button('Remove it from this device')).toBeUndefined()
  })

  it('is only not found when this device never had it', async () => {
    await open({ pages: [] })

    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))
    expect(deleted().exists()).toBe(false)
  })

  it('opens another page after it as usual', async () => {
    savedBefore('typed last week', 1)
    const other = { ...outline(['Other'])[0]!, id: '0a1b2c3d-0000-4000-8000-000000000002' }
    const { router } = await open({ pages: [other] })
    await vi.waitFor(() => expect(deleted().exists()).toBe(true))

    await router.push(`/p/${other.id}`)

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    expect(deleted().exists()).toBe(false)
    expect(useCurrentPageStore().deleted).toBe(false)
  })
})

describe('a page that the person can no longer see', () => {
  it('is not called deleted when they are no longer in the workspace', async () => {
    const { server } = await openInStep()
    // Another workspace is all they have now.
    const real = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === '/api/workspaces' ? Response.json([]) : real(input, init),
    )
    deleteForGood(server)
    hub.current.deliver(errorFrame(WORK, 'page_not_found'))

    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))
    expect(deleted().exists()).toBe(false)
  })

  it('is not called deleted when they only had it through a share: the server does not say which it is', async () => {
    const summary = {
      id: 'w2',
      name: 'Robin',
      role: null,
      createdAt: '2026-01-01T00:00:00Z',
      shared: true,
    }
    savedBefore('typed last week', 1)
    device.pages.set(WORK, { ...(device.pages.get(WORK) as CachedPage), workspaceId: 'w2' })
    await open({ pages: [], otherWorkspaces: [{ summary }] })

    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))
    expect(deleted().exists()).toBe(false)
    expect(main()).not.toContain('typed last week')
  })

  it('is not called deleted while the server still has it', async () => {
    await openInStep()
    hub.missing.add(WORK)
    hub.current.deliver(errorFrame(WORK, 'page_not_found'))

    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))
    expect(deleted().exists()).toBe(false)
  })

  it('is not called deleted when the workspaces could not be read', async () => {
    const { server } = await openInStep()
    const real = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === '/api/workspaces'
        ? Promise.reject(new TypeError('offline'))
        : real(input, init),
    )
    deleteForGood(server)
    hub.current.deliver(errorFrame(WORK, 'page_not_found'))

    await vi.waitFor(() => expect(main()).toContain('This page could not be found'))
    expect(deleted().exists()).toBe(false)
  })
})

describe('a page that has become a folder (run 2.10c)', () => {
  const folder = () => ({ ...page(), kind: 'folder' as const })
  const copies = (server: ReturnType<typeof fakeTree>) =>
    server.writes().filter((write) => write.path === '/api/workspaces/w1/pages')

  it('keeps what this device had not sent as a page beside it, and then lets go of the old copy', async () => {
    savedBefore('Typed on the train', 1)
    const { server, router } = await open({ pages: [folder()] })

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    await vi.waitFor(() => expect(copies(server)).toHaveLength(1))

    const { body } = copies(server)[0]!
    expect(body).toMatchObject({ parentId: null, afterId: WORK })
    const doc = new Y.Doc()
    Y.applyUpdate(
      doc,
      Uint8Array.from(atob(String(body.content)), (c) => c.charCodeAt(0)),
    )
    expect(doc.getXmlFragment(FIELD).toString()).toContain('Typed on the train')
    await vi.waitFor(() => expect(device.removed).toEqual([WORK]))
  })

  it('makes no copy when the server had everything', async () => {
    savedBefore('All saved', 0)
    const { server, router } = await open({ pages: [folder()] })

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    await vi.waitFor(() => expect(device.removed).toEqual([WORK]))
    expect(copies(server)).toEqual([])
  })

  it('leaves a page that is open when it happens, with what was typed without a connection', async () => {
    const { server, router } = await openInStep()
    await typeWithoutConnection('Typed offline ')

    server.setPages([folder()])
    await useTreeStore().load()

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    await vi.waitFor(() => expect(copies(server)).toHaveLength(1))
    expect(copies(server)[0]!.body).toMatchObject({ afterId: WORK })
  })
})
