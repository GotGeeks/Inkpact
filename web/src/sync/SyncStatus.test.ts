import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as Y from 'yjs'
import { createAppI18n } from '../i18n'
import { OfflineDocument } from '../offline/offlineDocument'
import type { CachedPage, OfflineRepository } from '../offline/types'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'
import { FakeSyncHub, type FakeSocket } from '../testing/fakeSyncHub'
import SyncStatus from './SyncStatus.vue'

const pageId = '0a1b2c3d-0000-4000-8000-000000000001'

let hub: FakeSyncHub
let wrapper: VueWrapper | null = null

beforeEach(() => {
  hub = new FakeSyncHub()
  vi.stubGlobal('WebSocket', function () {
    return hub.createSocket()
  })
  setActivePinia(createPinia())
  // What this device keeps of the page is written; whether that is the whole page is what `ready` says.
  useOfflineStore().statusFor = () => ({ pending: false, error: null })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  useSyncStore().destroy()
  vi.unstubAllGlobals()
})

/** What this device kept of the page, all of which the server has. */
function snapshotWith(text: string) {
  const doc = new Y.Doc()
  doc.getText('text').insert(0, text)
  return { writerId: 'old', update: Y.encodeStateAsUpdate(doc), unconfirmed: 0 }
}

/** What the page's own state adds is below; this is about a socket that is there before the page. */
it('does not say live of a page that was not asked for yet, though the socket is open', async () => {
  const sync = useSyncStore()
  sync.start()
  await flushPromises()
  expect(sync.display).toBe('live')
  wrapper = mount(SyncStatus, { props: { pageId }, global: { plugins: [createAppI18n('en')] } })
  const state = () => wrapper!.get('[data-testid="sync-status"]').attributes('data-state')
  expect(state()).toBe('connecting')

  sync.open(pageId)
  await flushPromises()
  expect(state()).toBe('live')
})

async function show(ready: boolean, text = '') {
  const metadata: CachedPage = {
    userId: 'user',
    workspaceId: 'workspace',
    pageId,
    title: 'Page',
    inTrash: false,
    ownTrash: false,
    canEdit: true,
    ready,
    lastOpened: 1,
  }
  const repository = {
    readSnapshots: async () => (text ? [snapshotWith(text)] : []),
    saveSnapshot: async () => {},
  } as unknown as OfflineRepository
  const document = await OfflineDocument.open(
    repository,
    { ...metadata, ready: false },
    false,
    () => {},
  )
  document.metadata.ready = ready
  useSyncStore().open(pageId, { document })
  wrapper = mount(SyncStatus, { props: { pageId }, global: { plugins: [createAppI18n('en')] } })
  await flushPromises()
  return wrapper.get('[data-testid="sync-status"]')
}

describe('SyncStatus, of a page with a copy on this device', () => {
  it('says offline that the page is saved here', async () => {
    hub.refusing = true
    const status = await show(true)

    expect(status.text()).toBe('Offline · saved on this device')
    expect(status.attributes('data-local')).toBe('saved')
  })

  it('does not say that of a page that never came from the server', async () => {
    hub.refusing = true
    const status = await show(false)

    expect(status.text()).toBe('Offline · not loaded')
    expect(status.attributes('data-local')).toBe('unavailable')
  })

  it('does not say that a page is not loaded when its text is here', async () => {
    hub.refusing = true
    const status = await show(false, 'Milk')

    expect(status.text()).toBe('Offline · saved on this device')
    expect(status.attributes('data-local')).toBe('saved')
  })

  it('does not say that while it waits for the page the first time either, and does once it is there', async () => {
    hub.accepting = false
    const sockets = vi.spyOn(hub, 'createSocket')
    const status = await show(false)
    expect(status.text()).toBe('Connecting…')

    hub.open(sockets.mock.results.at(-1)!.value as FakeSocket)
    await flushPromises()
    expect(status.text().replace(/\s+/g, ' ')).toBe('Live · saved on this device')
    expect(status.attributes('data-local')).toBe('saved')

    // The page is on this device now, also when the connection goes.
    hub.refusing = true
    hub.current.serverClose(1006)
    await flushPromises()
    expect(status.text()).toBe('Offline · saved on this device')
  })
})
