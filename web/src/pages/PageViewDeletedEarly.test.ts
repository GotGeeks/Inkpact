import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import * as Y from 'yjs'
import { applyFirstParagraph } from '../editor/firstParagraph'
import type { CachedPage, OfflineRepository } from '../offline/types'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'
import { useTreeStore } from '../stores/tree'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'

const saved: CachedPage = {
  userId: 'u1',
  workspaceId: 'w1',
  pageId: 'Work',
  title: 'Work',
  inTrash: false,
  ownTrash: false,
  canEdit: true,
  ready: true,
  lastOpened: 1,
}
const removed = vi.hoisted(() => [] as string[])

const repository: OfflineRepository = {
  findPage: async () => (removed.length ? null : saved),
  readSnapshots: async (key) => {
    const doc = new Y.Doc()
    applyFirstParagraph(doc)
    return [{ ...key, writerId: 'w', update: Y.encodeStateAsUpdate(doc), unconfirmed: 1 }]
  },
  saveSnapshot: async () => undefined,
  saveRecovery: async () => undefined,
  listRecoveries: async () => [],
  deleteRecovery: async () => undefined,
  cleanup: async () => 0,
  forgetConfirmed: async () => 0,
  removePage: async (key) => void removed.push(key.pageId),
}
vi.mock('../offline/indexedDb', () => ({ openOfflineDatabase: async () => repository }))
// A slow connection: the editor's part of the app is still on its way.
vi.mock('../editor/PageEditor.vue', () => new Promise(() => {}))

let wrapper: VueWrapper | null = null
beforeEach(() => void removed.splice(0))
afterEach(() => {
  wrapper?.unmount()
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

it('removes what is left of a deleted page also before the editor has loaded', async () => {
  fakeTree({ pages: [] })
  wrapper = (await mountAt(RouterView, '/p/Work')).wrapper
  await useTreeStore().init()
  await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-deleted"]').exists()).toBe(true))
  const press = (name: string) =>
    wrapper!
      .findAll('[data-testid="page-deleted"] button')
      .find((button) => button.text() === name)!
      .trigger('click')
  expect(useSyncStore().pages.Work).toBeUndefined()

  await press('Remove it from this device')
  await press('Remove')
  await flushPromises()

  expect(removed).toEqual(['Work'])
  expect(useOfflineStore().statuses.size).toBe(0)
})

it('does not offer to copy what is not on the screen yet, and says that this device has it', async () => {
  fakeTree({ pages: [] })
  wrapper = (await mountAt(RouterView, '/p/Work')).wrapper
  await useTreeStore().init()
  await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-deleted"]').exists()).toBe(true))

  const copy = wrapper.findAll('button').find((button) => button.text() === 'Copy the whole page')!
  expect(copy.attributes('disabled')).toBeDefined()
  expect(wrapper.get('[data-testid="page-deleted"]').text()).toContain('still on this device')
})

it('knows of changes from an earlier visit when the page goes before the editor has loaded', async () => {
  const server = fakeTree({ pages: outline(['Work']) })
  wrapper = (await mountAt(RouterView, '/p/Work')).wrapper
  const tree = useTreeStore()
  await tree.init()
  await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
  expect(useSyncStore().pages.Work).toBeUndefined()

  server.setPages([])
  // The tree changed, so the page is read again.
  tree.pages = []
  tree.treeVersion++

  await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-deleted"]').exists()).toBe(true))
  expect(wrapper.get('[data-testid="page-deleted"]').text()).toContain('still on this device')
})
