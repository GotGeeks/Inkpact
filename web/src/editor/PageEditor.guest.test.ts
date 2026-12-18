import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia, type Pinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { reactive } from 'vue'
import * as Y from 'yjs'
import { createAppI18n } from '../i18n'
import { linkBase } from '../sharing/guest'
import { createGuestSync, type GuestEditorContext, type GuestSync } from '../sharing/guestSync'
import { FakeSyncHub, type FakeSocket } from '../testing/fakeSyncHub'
import { jsonResponse } from '../testing/helpers'
import { applyFirstParagraph, FIELD } from './firstParagraph'
import PageEditor from './PageEditor.vue'

/** The editor for someone who opened a share link (run 2.4): the link's socket, addresses and pages, nothing of a member's. */

const LINK = '5b7e2c1a-0000-4000-8000-0000000000aa'
const PAGE = '0a1b2c3d-0000-4000-8000-000000000001'
const CHILD = '0a1b2c3d-0000-4000-8000-000000000002'
const OUTSIDE = '0a1b2c3d-0000-4000-8000-000000000003'
const FILE = '01a17c5f-59ca-7a6b-ab64-550260ea03b6'

let hub: FakeSyncHub
let pinia: Pinia
let sockets: { url: string; protocols: unknown; socket: FakeSocket }[]
let sync: GuestSync | null = null
let wrapper: VueWrapper | null = null
let fetchMock: ReturnType<typeof vi.fn>

beforeEach(() => {
  hub = new FakeSyncHub()
  sockets = []
  vi.stubGlobal('WebSocket', function (url: string, protocols?: unknown) {
    const socket = hub.createSocket() as FakeSocket
    sockets.push({ url, protocols, socket })
    return socket
  })
  // A guest keeps nothing on the device: nothing may as much as open a database.
  vi.stubGlobal('indexedDB', { open: vi.fn(() => Promise.reject(new Error('no IndexedDB'))) })
  fetchMock = vi.fn(async () => jsonResponse(404, { code: 'not_found' }))
  vi.stubGlobal('fetch', fetchMock)
  pinia = createPinia()
  setActivePinia(pinia)
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  sync?.destroy()
  sync = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

/** What the server holds: the first paragraph with `text`, and whatever else `more` adds. */
function page(text: string, more?: (fragment: Y.XmlFragment) => void): Uint8Array {
  const doc = new Y.Doc()
  applyFirstParagraph(doc)
  const fragment = doc.getXmlFragment(FIELD)
  ;((fragment.get(0) as Y.XmlElement).get(0) as Y.XmlText).insert(0, text)
  more?.(fragment)
  return Y.encodeStateAsUpdate(doc)
}

/** A paragraph with a link to a page, as another client would write it. */
function withPageLink(pageId: string, label: string) {
  return (fragment: Y.XmlFragment) => {
    const paragraph = new Y.XmlElement('paragraph')
    const text = new Y.XmlText()
    paragraph.insert(0, [text])
    fragment.push([paragraph])
    text.insert(0, label, { link: { href: `/p/${pageId}` } })
  }
}

async function mountGuest(readOnly = false) {
  const opened: [string, boolean][] = []
  sync = createGuestSync(LINK, { onEnded: vi.fn(), onConnectFailing: vi.fn() })
  const guest: GuestEditorContext = reactive({
    sync,
    base: linkBase(LINK),
    pageIds: [PAGE, CHILD],
    openPage: (id: string, newTab: boolean) => opened.push([id, newTab]),
  })
  wrapper = mount(PageEditor, {
    props: { pageId: PAGE, readOnly, guest },
    attachTo: document.body,
    global: { plugins: [pinia, createAppI18n('en')] },
  })
  await flushPromises()
  return { opened, guest }
}

const root = () => document.querySelector<HTMLElement>('.ProseMirror')!

describe('PageEditor for a guest', () => {
  it('reads the page through the link’s socket, with no account’s subprotocol', async () => {
    hub.store(PAGE, page('Shopping list'))
    await mountGuest()

    expect(sockets).toHaveLength(1)
    expect(sockets[0]!.url).toBe(`ws://${window.location.host}/api/links/${LINK}/sync`)
    expect(sockets[0]!.protocols).toBeUndefined()
    expect(root().textContent).toBe('Shopping list')
  })

  it('keeps nothing on the device: no member’s sync, no database', async () => {
    hub.store(PAGE, page('Shopping list'))
    await mountGuest()

    expect(pinia.state.value.sync).toBeUndefined()
    expect(pinia.state.value.offline).toBeUndefined()
    expect(
      (globalThis.indexedDB as unknown as { open: ReturnType<typeof vi.fn> }).open,
    ).not.toHaveBeenCalled()
  })

  it('lets an edit link type only while the socket is open', async () => {
    hub.store(PAGE, page('Shopping list'))
    hub.accepting = false
    await mountGuest()
    expect(root().getAttribute('contenteditable')).toBe('false')

    hub.open(sockets[0]!.socket)
    await flushPromises()
    expect(root().getAttribute('contenteditable')).toBe('true')

    hub.current.serverClose(1006)
    await flushPromises()
    expect(root().getAttribute('contenteditable')).toBe('false')
  })

  it('never lets a view link type', async () => {
    hub.store(PAGE, page('Shopping list'))
    await mountGuest(true)
    expect(root().getAttribute('contenteditable')).toBe('false')
  })

  it('shows files from the link’s addresses and asks no new ids for them', async () => {
    hub.store(
      PAGE,
      page('Photo', (fragment) => {
        const image = new Y.XmlElement('image')
        image.setAttribute('attachmentId', FILE)
        fragment.push([image])
      }),
    )
    await mountGuest()

    expect(root().querySelector('img[data-attachment-id]')!.getAttribute('src')).toBe(
      `/api/links/${LINK}/attachments/${FILE}`,
    )
    expect(fetchMock.mock.calls.map(([path]) => String(path))).not.toContainEqual(
      expect.stringContaining('/adopt'),
    )
  })

  it('opens a link to a page of the link in the guest view, and marks any other as not available', async () => {
    hub.store(PAGE, page('Notes', withPageLink(CHILD, 'Dairy')))
    // A view link: a click opens a link, as on any page that cannot be edited.
    const { opened } = await mountGuest(true)
    root().querySelector<HTMLElement>(`a[href="/p/${CHILD}"]`)!.click()
    expect(opened).toEqual([[CHILD, false]])
    expect(root().querySelector('[data-broken-link]')).toBeNull()
  })

  it('marks a link to a page outside the link, and opens nothing for it', async () => {
    hub.store(PAGE, page('Notes', withPageLink(OUTSIDE, 'Private')))
    const { opened } = await mountGuest(true)
    expect(root().querySelector('[data-broken-link="unavailable"]')?.textContent).toContain(
      'Private',
    )
    root().querySelector<HTMLElement>(`a[href="/p/${OUTSIDE}"]`)!.click()
    expect(opened).toEqual([])
  })

  it('looks at its links again when the link’s pages change', async () => {
    hub.store(PAGE, page('Notes', withPageLink(OUTSIDE, 'Moved in')))
    const { guest } = await mountGuest(true)
    expect(root().querySelector('[data-broken-link]')).not.toBeNull()

    guest.pageIds = [PAGE, CHILD, OUTSIDE]
    await flushPromises()
    expect(root().querySelector('[data-broken-link]')).toBeNull()
  })
})
