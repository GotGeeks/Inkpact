import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import * as Y from 'yjs'
import type { CachedPage, OfflineRepository } from '../offline/types'
import { useSyncStore } from '../stores/sync'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'

const saved: CachedPage = {
  userId: 'u1',
  workspaceId: 'w1',
  pageId: 'Work',
  title: 'Work, as saved',
  inTrash: false,
  ownTrash: false,
  canEdit: true,
  ready: true,
  lastOpened: 1,
}
const repository: OfflineRepository = {
  findPage: async (_, pageId) => (pageId === saved.pageId ? saved : null),
  readSnapshots: async (key) =>
    key.pageId === saved.pageId
      ? [{ ...key, writerId: 'w', update: Y.encodeStateAsUpdate(new Y.Doc()), unconfirmed: 0 }]
      : [],
  saveSnapshot: async () => undefined,
  saveRecovery: async () => undefined,
  listRecoveries: async () => [],
  deleteRecovery: async () => undefined,
  cleanup: async () => 0,
  forgetConfirmed: async () => 0,
  removePage: async () => undefined,
}
vi.mock('../offline/indexedDb', () => ({ openOfflineDatabase: async () => repository }))

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

/** The app open on a page, with a proxy in front that answers for the server once `gone` is set to a status. */
async function openBehindProxy() {
  const server = fakeTree({ pages: outline(['Notes', 'Work', 'Never opened']) })
  const proxy = { gone: 0 }
  vi.stubGlobal('fetch', (...args: Parameters<typeof fetch>) =>
    proxy.gone
      ? Promise.resolve(new Response('<html>Bad gateway</html>', { status: proxy.gone }))
      : (server.fetch(...args) as Promise<Response>),
  )
  const mounted = await mountAt(RouterView, '/p/Notes')
  wrapper = mounted.wrapper
  await vi.waitFor(() => expect(wrapper!.find('[data-testid="editor"]').exists()).toBe(true))
  return { proxy, router: mounted.router }
}

describe('PageView behind a proxy whose server is not there', () => {
  it.each([404, 502, 503])('opens the saved copy when the proxy answers %i', async (status) => {
    const { proxy, router } = await openBehindProxy()

    proxy.gone = status
    await router.push('/p/Work')

    await vi.waitFor(() => expect(wrapper!.get('main h1').text()).toBe('Work, as saved'))
    expect(wrapper!.find('[data-testid="editor"]').exists()).toBe(true)
  })

  it('says a page that was not saved is not available, instead of not found', async () => {
    const { proxy, router } = await openBehindProxy()

    proxy.gone = 404
    await router.push('/p/Never opened')

    await vi.waitFor(() => expect(wrapper!.get('main').text()).toContain('Not available offline'))
    expect(wrapper!.get('main').text()).not.toContain('could not be found')
  })

  it('reads the page itself once the server is back, so it can be edited again', async () => {
    const { proxy, router } = await openBehindProxy()
    proxy.gone = 502
    await router.push('/p/Work')
    await vi.waitFor(() => expect(wrapper!.get('main h1').text()).toBe('Work, as saved'))
    expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(false)

    proxy.gone = 0
    const sync = useSyncStore()
    sync.pages = { ...sync.pages, Work: { ...sync.pages.Work!, state: 'synced' } }
    await flushPromises()

    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
    const title = wrapper!.get('[data-testid="page-title"]').element as HTMLTextAreaElement
    expect(title.value).toBe('Work')
    expect(title.readOnly).toBe(false)
  })
})
